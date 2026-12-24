"""Runs every minute to expire surplus that nobody claimed before its deadline."""

import logging

from boto3.dynamodb.conditions import Key
from botocore.exceptions import ClientError

from shared import aws
from shared.surplus import utc_now

logger = logging.getLogger()
logger.setLevel(logging.INFO)


def handler(event, context):
    table = aws.table("SURPLUS_TABLE")
    now = utc_now()
    # Collect the IDs first, because expiring items changes the index being read.
    overdue = list(overdue_ids(table, now))
    expired = sum(expire_item(table, surplus_id, now) for surplus_id in overdue)
    logger.info("Expired %d of %d overdue items", expired, len(overdue))
    return {"expired": expired}


def overdue_ids(table, now):
    """Yield the ID of every AVAILABLE item whose deadline has passed."""
    query = {
        "IndexName": "status-pickupDeadline-index",
        "KeyConditionExpression": Key("status").eq("AVAILABLE") & Key("pickupDeadline").lte(now),
    }
    page = table.query(**query)
    while True:
        for item in page["Items"]:
            yield item["surplusId"]
        if "LastEvaluatedKey" not in page:
            return
        page = table.query(**query, ExclusiveStartKey=page["LastEvaluatedKey"])


def expire_item(table, surplus_id, now):
    """Expire one item. Returns False if it was claimed or edited in the meantime."""
    try:
        table.update_item(
            Key={"surplusId": surplus_id},
            UpdateExpression="SET #status = :expired, updatedAt = :now",
            # Checked by DynamoDB as part of the write, so a claim cannot be overwritten.
            ConditionExpression="#status = :available AND pickupDeadline <= :now",
            ExpressionAttributeNames={"#status": "status"},
            ExpressionAttributeValues={
                ":expired": "EXPIRED",
                ":available": "AVAILABLE",
                ":now": now,
            },
        )
        return True
    except ClientError as err:
        if err.response["Error"]["Code"] == "ConditionalCheckFailedException":
            return False
        raise
