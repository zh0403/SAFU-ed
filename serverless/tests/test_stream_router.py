import json

import pytest
from boto3.dynamodb.types import TypeSerializer
from botocore.exceptions import ClientError

import stream_router
from shared import aws

ITEM = {
    "surplusId": "s1",
    "title": "Chicken rice",
    "portions": 20,
    "tags": ["halal"],
    "status": "AVAILABLE",
    "updatedAt": "2027-01-02T05:30:00Z",
}


def image(item):
    return {key: TypeSerializer().serialize(value) for key, value in item.items()}


def record(name, new=None, old=None, event_id="e1", sequence="1"):
    change = {"SequenceNumber": sequence}
    if new:
        change["NewImage"] = image(new)
    if old:
        change["OldImage"] = image(old)
    return {"eventID": event_id, "eventName": name, "dynamodb": change}


class FakeSns:
    def __init__(self, fail_on_call=None):
        self.fail_on_call = fail_on_call
        self.calls = []

    def publish(self, **request):
        self.calls.append(request)
        if len(self.calls) == self.fail_on_call:
            raise ClientError({"Error": {"Code": "InternalError"}}, "Publish")


@pytest.fixture
def sns(monkeypatch):
    fake = FakeSns()
    monkeypatch.setattr(aws, "client", lambda service: fake)
    return fake


def test_insert():
    event = stream_router.build_event(record("INSERT", new=ITEM))
    assert event["eventId"] == "e1"
    assert event["eventType"] == "SURPLUS_CREATED"
    assert event["occurredAt"] == ITEM["updatedAt"]
    assert event["surplus"]["portions"] == 20


def test_status_change():
    claimed = {**ITEM, "status": "CLAIMED"}
    event = stream_router.build_event(record("MODIFY", new=claimed, old=ITEM))
    assert event["eventType"] == "SURPLUS_STATUS_CHANGED"
    assert event["surplus"]["status"] == "CLAIMED"


def test_ignores_other_changes(sns):
    edited = record("MODIFY", new={**ITEM, "portions": 5}, old=ITEM)
    removed = record("REMOVE", old=ITEM)
    assert stream_router.build_event(edited) is None
    assert stream_router.build_event(removed) is None
    assert stream_router.handler({"Records": [edited, removed]}, None) == {"batchItemFailures": []}
    assert sns.calls == []


def test_qr_token_removed(sns):
    claimed = {**ITEM, "status": "CLAIMED", "pickupQrToken": "secret-token"}
    change = record("MODIFY", new=claimed, old=ITEM)
    assert "pickupQrToken" not in stream_router.build_event(change)["surplus"]
    stream_router.handler({"Records": [change]}, None)
    assert sns.calls[0]["TopicArn"].endswith(":surplus-events")
    assert json.loads(sns.calls[0]["Message"])["surplus"]["surplusId"] == "s1"
    assert "secret-token" not in sns.calls[0]["Message"]


def test_publish_failure_stops_batch(sns):
    sns.fail_on_call = 2
    records = [record("INSERT", new=ITEM, sequence=str(n)) for n in (1, 2, 3)]
    result = stream_router.handler({"Records": records}, None)
    assert result == {"batchItemFailures": [{"itemIdentifier": "2"}]}
    assert len(sns.calls) == 2
