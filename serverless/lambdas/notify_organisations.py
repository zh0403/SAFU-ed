"""Sends queued surplus events to connected browsers and email subscribers."""

import json
import logging
import os
from time import monotonic

from botocore.config import Config
from botocore.exceptions import BotoCoreError, ClientError

from shared import aws

logger = logging.getLogger()
logger.setLevel(logging.INFO)

# Limits on browser pushes, so slow connections leave time to send the email
# before the Lambda's 30 second timeout.
PUSH_SECONDS = 15
PUSH_CONFIG = Config(connect_timeout=2, read_timeout=2, retries={"total_max_attempts": 1})


def handler(event, context):
    failures = []
    for record in event["Records"]:
        try:
            message = json.loads(record["body"])
            # Push first: it never fails the message, so a retry caused by a
            # failed email cannot send the same email twice.
            push(message)
            if message["surplus"]["status"] == "AVAILABLE":
                send_email(message)
        except Exception:
            logger.exception("Could not process message %s", record["messageId"])
            failures.append({"itemIdentifier": record["messageId"]})
    # SQS retries only these messages, then moves them to the DLQ.
    return {"batchItemFailures": failures}


def push(event):
    """Send the event to every open WebSocket connection."""
    endpoint = os.environ["WS_ENDPOINT"]
    if not endpoint:
        logger.info("No WebSocket endpoint configured, skipping push")
        return
    websocket = aws.client("apigatewaymanagementapi", endpoint_url=endpoint, config=PUSH_CONFIG)
    table = aws.table("CONNECTIONS_TABLE")
    data = json.dumps(event).encode()
    started = monotonic()
    for connection_id in open_connections(table):
        if monotonic() - started > PUSH_SECONDS:
            logger.warning("Push time limit reached, skipping the remaining connections")
            return
        try:
            websocket.post_to_connection(ConnectionId=connection_id, Data=data)
        except (BotoCoreError, ClientError) as err:
            if isinstance(err, ClientError) and err.response["Error"]["Code"] == "GoneException":
                # The browser disconnected without telling us.
                table.delete_item(Key={"connectionId": connection_id})
            else:
                logger.warning("Push to %s failed: %s", connection_id, err)


def open_connections(table):
    """Yield every connection ID. DynamoDB returns large tables one page at a time."""
    page = table.scan()
    while True:
        for row in page["Items"]:
            yield row["connectionId"]
        if "LastEvaluatedKey" not in page:
            return
        page = table.scan(ExclusiveStartKey=page["LastEvaluatedKey"])


def send_email(event):
    """Publish an alert. SNS emails the subscribers whose tag filter matches."""
    surplus = event["surplus"]
    attributes = {}
    if surplus["tags"]:
        attributes["tags"] = {
            "DataType": "String.Array",
            "StringValue": json.dumps(surplus["tags"]),
        }
    aws.client("sns").publish(
        TopicArn=os.environ["ALERTS_TOPIC_ARN"],
        # Fixed text, because SNS rejects subjects with emoji or line breaks.
        Subject="New surplus food available",
        Message=(
            f"{surplus['title']}\n\n"
            f"Portions: {surplus['portions']}\n"
            f"School: {surplus['schoolName']}\n"
            f"Pickup point: {surplus['pickupPoint']}\n"
            f"Collect before: {surplus['pickupDeadline']} (UTC)\n"
        ),
        MessageAttributes=attributes,
    )
