import json

import pytest
from botocore.exceptions import ClientError

import notify_organisations
from shared import aws

ITEM = {
    "surplusId": "s1",
    "schoolName": "Test School",
    "title": "Chicken rice",
    "portions": 20,
    "tags": ["halal"],
    "pickupPoint": "Canteen A",
    "pickupDeadline": "2027-01-02T07:30:00Z",
    "status": "AVAILABLE",
}


def make_event(**changes):
    return {"eventId": "e1", "eventType": "SURPLUS_CREATED", "surplus": {**ITEM, **changes}}


def sqs(*bodies):
    records = [{"messageId": f"m{n}", "body": body} for n, body in enumerate(bodies, start=1)]
    return {"Records": records}


def aws_error(code, operation="Operation"):
    return ClientError({"Error": {"Code": code}}, operation)


class FakeAws:
    """Stands in for both the WebSocket and SNS clients and records what was sent."""

    def __init__(self):
        self.pushed = []
        self.emails = []
        self.push_errors = {}
        self.email_error = None
        self.push_client_options = None

    def client(self, service, **kwargs):
        if service == "apigatewaymanagementapi":
            self.push_client_options = kwargs
        return self

    def post_to_connection(self, ConnectionId, Data):
        if ConnectionId in self.push_errors:
            raise self.push_errors[ConnectionId]
        self.pushed.append((ConnectionId, json.loads(Data)))

    def publish(self, **request):
        if self.email_error:
            raise self.email_error
        self.emails.append(request)


@pytest.fixture
def fake(monkeypatch):
    fake = FakeAws()
    monkeypatch.setattr(aws, "client", fake.client)
    return fake


@pytest.fixture
def connections(tables):
    table = tables.Table("Connections")
    table.put_item(Item={"connectionId": "c1"})
    table.put_item(Item={"connectionId": "c2"})
    return table


def connection_ids(table):
    return {row["connectionId"] for row in table.scan()["Items"]}


def test_pushes_to_every_connection(connections, fake):
    event = make_event()
    result = notify_organisations.handler(sqs(json.dumps(event)), None)
    assert result == {"batchItemFailures": []}
    assert sorted(fake.pushed, key=lambda sent: sent[0]) == [("c1", event), ("c2", event)]
    assert fake.push_client_options["endpoint_url"] == "https://ws.example.com/prod"


def test_reads_all_connection_pages(fake, monkeypatch):
    class PagedTable:
        def scan(self, **kwargs):
            if "ExclusiveStartKey" not in kwargs:
                key = {"connectionId": "c1"}
                return {"Items": [key], "LastEvaluatedKey": key}
            assert kwargs["ExclusiveStartKey"] == {"connectionId": "c1"}
            return {"Items": [{"connectionId": "c2"}]}

    monkeypatch.setattr(aws, "table", lambda env_var: PagedTable())
    notify_organisations.push(make_event())
    assert [connection for connection, _ in fake.pushed] == ["c1", "c2"]


def test_gone_connection_deleted(connections, fake):
    fake.push_errors["c1"] = aws_error("GoneException")
    result = notify_organisations.handler(sqs(json.dumps(make_event())), None)
    assert result == {"batchItemFailures": []}
    assert connection_ids(connections) == {"c2"}
    assert [connection for connection, _ in fake.pushed] == ["c2"]


def test_other_push_error_is_not_retried(connections, fake):
    fake.push_errors["c1"] = aws_error("LimitExceededException")
    result = notify_organisations.handler(sqs(json.dumps(make_event())), None)
    assert result == {"batchItemFailures": []}
    assert connection_ids(connections) == {"c1", "c2"}
    assert [connection for connection, _ in fake.pushed] == ["c2"]


def test_no_endpoint_skips_push(connections, fake, monkeypatch):
    monkeypatch.setenv("WS_ENDPOINT", "")
    notify_organisations.handler(sqs(json.dumps(make_event())), None)
    assert fake.pushed == []
    assert len(fake.emails) == 1


def test_email_only_when_available(connections, fake):
    bodies = json.dumps(make_event()), json.dumps(make_event(status="CLAIMED"))
    notify_organisations.handler(sqs(*bodies), None)
    assert len(fake.emails) == 1
    assert fake.emails[0]["TopicArn"].endswith(":surplus-alerts")


def test_email_tags_attribute(fake):
    notify_organisations.send_email(make_event(tags=["halal"]))
    notify_organisations.send_email(make_event(tags=[]))
    tagged, untagged = fake.emails
    assert tagged["MessageAttributes"]["tags"] == {
        "DataType": "String.Array",
        "StringValue": '["halal"]',
    }
    assert "tags" not in untagged["MessageAttributes"]


def test_unusual_title(fake):
    title = "🍛\n" + "x" * 148
    notify_organisations.send_email(make_event(title=title))
    assert fake.emails[0]["Subject"] == "New surplus food available"
    assert title in fake.emails[0]["Message"]


def test_bad_message_fails_alone(connections, fake):
    result = notify_organisations.handler(sqs(json.dumps(make_event()), "not-json"), None)
    assert result == {"batchItemFailures": [{"itemIdentifier": "m2"}]}
    assert len(fake.emails) == 1


def test_email_failure_is_retried(connections, fake):
    fake.email_error = aws_error("InternalError")
    result = notify_organisations.handler(sqs(json.dumps(make_event())), None)
    assert result == {"batchItemFailures": [{"itemIdentifier": "m1"}]}


def test_slow_connections_do_not_block_email(connections, fake, monkeypatch):
    clock = iter([0, 0, 100])  # start, before c1, before c2
    monkeypatch.setattr(notify_organisations, "monotonic", lambda: next(clock), raising=False)
    result = notify_organisations.handler(sqs(json.dumps(make_event())), None)
    assert result == {"batchItemFailures": []}
    assert len(fake.pushed) == 1
    assert len(fake.emails) == 1
