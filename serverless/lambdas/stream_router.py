"""Turns changes in the Surplus table into events on the surplus-events topic."""

import json
import logging
import os

from boto3.dynamodb.types import TypeDeserializer

from shared import aws
from shared.surplus import to_api_item

logger = logging.getLogger()
logger.setLevel(logging.INFO)


def handler(event, context):
    sns = aws.client("sns")
    for record in event["Records"]:
        try:
            message = build_event(record)
            if message:
                sns.publish(
                    TopicArn=os.environ["EVENTS_TOPIC_ARN"], Message=json.dumps(message)
                )
                logger.info("Published %s %s", message["eventType"], message["eventId"])
        except Exception:
            logger.exception("Could not route stream record %s", record.get("eventID"))
            # Lambda retries from this record onwards, which keeps changes in order.
            failed = record["dynamodb"]["SequenceNumber"]
            return {"batchItemFailures": [{"itemIdentifier": failed}]}
    return {"batchItemFailures": []}


def build_event(record):
    """Return the event for a new item or a status change, otherwise None."""
    new = read_image(record, "NewImage")
    old = read_image(record, "OldImage")
    if record["eventName"] == "INSERT":
        event_type = "SURPLUS_CREATED"
    elif record["eventName"] == "MODIFY" and new["status"] != old["status"]:
        event_type = "SURPLUS_STATUS_CHANGED"
    else:
        return None

    surplus = to_api_item(new)
    # The QR token proves who may collect the food, so it must not be broadcast.
    del surplus["pickupQrToken"]
    return {
        "eventId": record["eventID"],
        "eventType": event_type,
        "occurredAt": new["updatedAt"],
        "surplus": surplus,
    }


def read_image(record, name):
    """Convert DynamoDB's typed format, such as {"S": "text"}, to plain values."""
    image = record["dynamodb"].get(name, {})
    return {key: TypeDeserializer().deserialize(value) for key, value in image.items()}
