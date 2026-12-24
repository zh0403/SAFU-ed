import json

import pytest
from botocore.exceptions import ClientError

import alert_preferences
from shared import aws

OLD_ARN = "arn:aws:sns:us-east-1:123456789012:surplus-alerts:old"
NEW_ARN = "arn:aws:sns:us-east-1:123456789012:surplus-alerts:new"


class FakeSns:
    def __init__(self):
        self.calls = []
        self.errors = {}

    def _call(self, name, request):
        self.calls.append((name, request))
        if name in self.errors:
            raise ClientError({"Error": {"Code": self.errors[name]}}, name)

    def subscribe(self, **request):
        self._call("subscribe", request)
        return {"SubscriptionArn": NEW_ARN}

    def set_subscription_attributes(self, **request):
        self._call("set_subscription_attributes", request)

    def unsubscribe(self, **request):
        self._call("unsubscribe", request)

    def requests(self, name):
        return [request for called, request in self.calls if called == name]


@pytest.fixture
def sns(monkeypatch):
    fake = FakeSns()
    monkeypatch.setattr(aws, "client", lambda service: fake)
    return fake


@pytest.fixture
def preferences(tables):
    return tables.Table("AlertPreferences")


@pytest.fixture
def existing(preferences):
    row = {
        "userId": "user-1",
        "email": "ngo@example.com",
        "tags": ["halal"],
        "subscriptionArn": OLD_ARN,
    }
    preferences.put_item(Item=row)
    return row


@pytest.fixture
def put(api_event):
    def send(role="CharityNGO", **changes):
        body = {"email": "ngo@example.com", "tags": ["Halal"], "enabled": True, **changes}
        res = alert_preferences.handler(api_event(body, role=role), None)
        return res["statusCode"], json.loads(res["body"])

    return send


def rows(table):
    return table.scan()["Items"]


def test_first_subscription(preferences, sns, put):
    assert put() == (
        200,
        {"subscribed": True, "email": "ngo@example.com", "tags": ["halal"]},
    )
    assert sns.requests("subscribe") == [
        {
            "TopicArn": "arn:aws:sns:us-east-1:123456789012:surplus-alerts",
            "Protocol": "email",
            "Endpoint": "ngo@example.com",
            "ReturnSubscriptionArn": True,
            "Attributes": {"FilterPolicy": '{"tags": ["halal"]}'},
        }
    ]
    assert rows(preferences) == [
        {
            "userId": "user-1",
            "email": "ngo@example.com",
            "tags": ["halal"],
            "subscriptionArn": NEW_ARN,
        }
    ]


def test_no_tags_means_all_alerts(preferences, sns, put):
    put(tags=[])
    assert "FilterPolicy" not in sns.requests("subscribe")[0]["Attributes"]


def test_change_tags(preferences, existing, sns, put):
    status, _ = put(tags=["vegan"])
    assert status == 200
    assert sns.calls == [
        (
            "set_subscription_attributes",
            {
                "SubscriptionArn": OLD_ARN,
                "AttributeName": "FilterPolicy",
                "AttributeValue": '{"tags": ["vegan"]}',
            },
        )
    ]
    assert rows(preferences) == [{**existing, "tags": ["vegan"]}]


def test_clear_tags(preferences, existing, sns, put):
    put(tags=[])
    assert sns.requests("set_subscription_attributes")[0]["AttributeValue"] == "{}"


def test_change_email(preferences, existing, sns, put):
    put(email="new@example.com")
    assert sns.requests("unsubscribe") == [{"SubscriptionArn": OLD_ARN}]
    assert sns.requests("subscribe")[0]["Endpoint"] == "new@example.com"
    assert rows(preferences)[0]["subscriptionArn"] == NEW_ARN


@pytest.mark.parametrize("code", ["NotFound", "NotFoundException"])
def test_stale_subscription_is_recreated(preferences, existing, sns, put, code):
    sns.errors["set_subscription_attributes"] = code
    status, _ = put()
    assert status == 200
    assert len(sns.requests("subscribe")) == 1
    assert rows(preferences)[0]["subscriptionArn"] == NEW_ARN


def test_disable(preferences, existing, sns, put):
    status, body = put(enabled=False)
    assert (status, body["subscribed"]) == (200, False)
    assert sns.calls == [("unsubscribe", {"SubscriptionArn": OLD_ARN})]
    assert rows(preferences) == []


@pytest.mark.parametrize("code", ["InvalidParameter", "InvalidParameterException"])
def test_disable_unconfirmed_keeps_record(preferences, existing, sns, put, code):
    """SNS cannot remove an unconfirmed subscription, so we must not lose track of it."""
    sns.errors["unsubscribe"] = code
    status, body = put(enabled=False)
    assert (status, body["subscribed"]) == (200, False)
    assert rows(preferences) == [existing]


def test_enable_again_while_unconfirmed_reuses_subscription(preferences, existing, sns, put):
    sns.errors["unsubscribe"] = "InvalidParameter"
    put(enabled=False)
    status, _ = put(tags=["vegan"])
    assert status == 200
    assert sns.requests("subscribe") == []
    assert rows(preferences) == [{**existing, "tags": ["vegan"]}]


def test_disable_after_email_unsubscribe(preferences, existing, sns, put):
    sns.errors["unsubscribe"] = "NotFound"
    status, _ = put(enabled=False)
    assert status == 200
    assert rows(preferences) == []


def test_disable_without_subscription(preferences, sns, put):
    status, body = put(enabled=False)
    assert (status, body["subscribed"]) == (200, False)
    assert sns.calls == []


@pytest.mark.parametrize(
    "role, expected",
    [("CharityNGO", 200), ("SchoolAdmin", 200), ("Volunteer", 403), ("CanteenStaff", 403)],
)
def test_roles(preferences, sns, put, role, expected):
    assert put(role=role)[0] == expected


@pytest.mark.parametrize(
    "changes", [{"email": "nope"}, {"email": None}, {"tags": "halal"}, {"enabled": "yes"}]
)
def test_invalid_input(preferences, sns, put, changes):
    status, body = put(**changes)
    assert (status, body["error"]["code"]) == (400, "VALIDATION_ERROR")
    assert sns.calls == []


def test_email_rejected_by_sns_is_400_and_keeps_old_subscription(preferences, existing, sns, put):
    sns.errors["subscribe"] = "InvalidParameter"
    status, body = put(email="bad@address")
    assert (status, body["error"]["code"]) == (400, "VALIDATION_ERROR")
    assert sns.requests("unsubscribe") == []
    assert rows(preferences) == [existing]
