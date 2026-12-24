import json
from datetime import datetime, timedelta, timezone

import pytest
from botocore.exceptions import ClientError

import post_surplus
from shared import aws

DEADLINE = datetime.now(timezone.utc).replace(microsecond=0) + timedelta(hours=2)
VALID = {
    "title": "Chicken rice",
    "foodType": "Cooked meal",
    "portions": 20,
    "tags": ["Halal"],
    "pickupPoint": "Canteen A",
    "pickupDeadline": DEADLINE.isoformat(),
}


def without(field):
    return {key: value for key, value in VALID.items() if key != field}


def stored_items(tables):
    return tables.Table("Surplus").scan()["Items"]


class FakeRekognition:
    def __init__(self, error=None):
        self.error = error
        self.request = None

    def detect_labels(self, **request):
        self.request = request
        if self.error:
            raise self.error
        return {"Labels": [{"Name": "Rice"}, {"Name": "Food"}]}


def test_creates_available_item(tables, api_event):
    res = post_surplus.handler(api_event(VALID), None)
    item = json.loads(res["body"])
    assert res["statusCode"] == 201
    assert item["status"] == "AVAILABLE"
    assert (item["schoolId"], item["schoolName"]) == ("school-1", "Test School")
    assert item["createdBy"] == "user-1"
    assert item["tags"] == ["halal"]
    assert item["createdAt"] == item["updatedAt"]
    assert [stored["surplusId"] for stored in stored_items(tables)] == [item["surplusId"]]


def test_absent_fields_are_omitted_from_table(tables, api_event):
    res = post_surplus.handler(api_event(VALID), None)
    assert "claimedByOrgId" not in stored_items(tables)[0]
    assert json.loads(res["body"])["claimedByOrgId"] is None


def test_no_tags_is_valid(tables, api_event):
    res = post_surplus.handler(api_event(without("tags")), None)
    assert res["statusCode"] == 201
    assert json.loads(res["body"])["tags"] == []


def test_offset_deadline_stored_as_utc(tables, api_event):
    malaysia = DEADLINE.astimezone(timezone(timedelta(hours=8))).isoformat()
    assert malaysia.endswith("+08:00")
    post_surplus.handler(api_event({**VALID, "pickupDeadline": malaysia}), None)
    assert stored_items(tables)[0]["pickupDeadline"] == DEADLINE.strftime("%Y-%m-%dT%H:%M:%SZ")


def test_wrong_role(tables, api_event):
    res = post_surplus.handler(api_event(VALID, role="CharityNGO"), None)
    assert res["statusCode"] == 403
    assert json.loads(res["body"])["error"]["code"] == "FORBIDDEN"
    assert stored_items(tables) == []


@pytest.mark.parametrize(
    "body",
    [
        {**VALID, "title": "  "},
        {**VALID, "portions": 0},
        {**VALID, "portions": True},
        {**VALID, "portions": "5"},
        {**VALID, "tags": "halal"},
        {**VALID, "tags": [1]},
        {**VALID, "photoKey": 5},
        {**VALID, "pickupDeadline": "2020-01-01T00:00:00Z"},
        {**VALID, "pickupDeadline": DEADLINE.replace(tzinfo=None).isoformat()},
        {**VALID, "pickupDeadline": 5},
        without("title"),
        without("foodType"),
        without("portions"),
        without("pickupPoint"),
        without("pickupDeadline"),
    ],
)
def test_invalid_input(tables, api_event, body):
    res = post_surplus.handler(api_event(body), None)
    assert res["statusCode"] == 400
    assert json.loads(res["body"])["error"]["code"] == "VALIDATION_ERROR"
    assert stored_items(tables) == []


def test_labels_saved(tables, api_event, monkeypatch):
    rekognition = FakeRekognition()
    monkeypatch.setattr(aws, "client", lambda service, **kwargs: rekognition)
    post_surplus.handler(api_event({**VALID, "photoKey": "photos/1.jpg"}), None)
    assert stored_items(tables)[0]["aiLabels"] == ["Rice", "Food"]
    assert rekognition.request == {
        "Image": {"S3Object": {"Bucket": "photo-bucket", "Name": "photos/1.jpg"}},
        "MaxLabels": 10,
        "MinConfidence": 70,
    }


def test_rekognition_failure_still_saves(tables, api_event, monkeypatch):
    error = ClientError({"Error": {"Code": "InvalidS3ObjectException"}}, "DetectLabels")
    monkeypatch.setattr(aws, "client", lambda service, **kwargs: FakeRekognition(error))
    res = post_surplus.handler(api_event({**VALID, "photoKey": "missing.jpg"}), None)
    assert res["statusCode"] == 201
    assert stored_items(tables)[0]["aiLabels"] == []


def test_slow_rekognition_gives_up_before_the_lambda_times_out(tables, api_event, monkeypatch):
    options = {}

    def client(service, **kwargs):
        options.update(kwargs)
        return FakeRekognition()

    monkeypatch.setattr(aws, "client", client)
    post_surplus.handler(api_event({**VALID, "photoKey": "photos/1.jpg"}), None)
    config = options["config"]
    assert config.connect_timeout + config.read_timeout <= 6
    assert config.retries == {"total_max_attempts": 1}
