import json

import boto3
import pytest
from moto import mock_aws

ENVIRONMENT = {
    "AWS_DEFAULT_REGION": "us-east-1",
    "AWS_ACCESS_KEY_ID": "testing",
    "AWS_SECRET_ACCESS_KEY": "testing",
    "AWS_SESSION_TOKEN": "testing",
    "SURPLUS_TABLE": "Surplus",
    "CONNECTIONS_TABLE": "Connections",
    "ALERT_PREFERENCES_TABLE": "AlertPreferences",
    "EVENTS_TOPIC_ARN": "arn:aws:sns:us-east-1:123456789012:surplus-events",
    "ALERTS_TOPIC_ARN": "arn:aws:sns:us-east-1:123456789012:surplus-alerts",
    "PHOTO_BUCKET": "photo-bucket",
    "WS_ENDPOINT": "https://ws.example.com/prod",
}


@pytest.fixture(autouse=True)
def environment(monkeypatch):
    for name, value in ENVIRONMENT.items():
        monkeypatch.setenv(name, value)


@pytest.fixture
def tables(environment):
    """The three DynamoDB tables, faked in memory by moto."""
    with mock_aws():
        db = boto3.resource("dynamodb")
        db.create_table(
            TableName="Surplus",
            BillingMode="PAY_PER_REQUEST",
            KeySchema=[{"AttributeName": "surplusId", "KeyType": "HASH"}],
            AttributeDefinitions=[
                {"AttributeName": "surplusId", "AttributeType": "S"},
                {"AttributeName": "status", "AttributeType": "S"},
                {"AttributeName": "pickupDeadline", "AttributeType": "S"},
            ],
            GlobalSecondaryIndexes=[
                {
                    "IndexName": "status-pickupDeadline-index",
                    "KeySchema": [
                        {"AttributeName": "status", "KeyType": "HASH"},
                        {"AttributeName": "pickupDeadline", "KeyType": "RANGE"},
                    ],
                    "Projection": {"ProjectionType": "ALL"},
                }
            ],
        )
        for name, key in (("Connections", "connectionId"), ("AlertPreferences", "userId")):
            db.create_table(
                TableName=name,
                BillingMode="PAY_PER_REQUEST",
                KeySchema=[{"AttributeName": key, "KeyType": "HASH"}],
                AttributeDefinitions=[{"AttributeName": key, "AttributeType": "S"}],
            )
        yield db


@pytest.fixture
def api_event():
    """Builds an API Gateway request from a signed-in user."""

    def build(body, role="CanteenStaff"):
        return {
            "body": json.dumps(body),
            "requestContext": {
                "authorizer": {
                    "claims": {
                        "sub": "user-1",
                        "email": "user@example.com",
                        "cognito:groups": role,
                        "custom:orgId": "school-1",
                        "custom:orgName": "Test School",
                    }
                }
            },
        }

    return build
