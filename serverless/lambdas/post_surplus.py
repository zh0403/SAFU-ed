"""POST /surplus: canteen staff post a new batch of surplus food."""

import logging
import os
import uuid

from botocore.config import Config
from botocore.exceptions import BotoCoreError, ClientError

from shared import aws
from shared.api import ApiError, error_response, parse_body, require_role, response
from shared.surplus import normalise_tags, to_api_item, to_utc, utc_now

logger = logging.getLogger()
logger.setLevel(logging.INFO)

REQUIRED_TEXT = ("title", "foodType", "pickupPoint")

# Give up on a slow photo check well before the Lambda's own 10 second timeout.
REKOGNITION_CONFIG = Config(
    connect_timeout=2, read_timeout=4, retries={"total_max_attempts": 1}
)


def handler(event, context):
    try:
        claims = require_role(event, "CanteenStaff")
        fields = validate(parse_body(event))
    except ApiError as err:
        return error_response(err)

    now = utc_now()
    item = {
        **fields,
        "surplusId": str(uuid.uuid4()),
        "schoolId": claims["custom:orgId"],
        "schoolName": claims["custom:orgName"],
        "createdBy": claims["sub"],
        "aiLabels": detect_labels(fields.get("photoKey")),
        "status": "AVAILABLE",
        "createdAt": now,
        "updatedAt": now,
    }
    aws.table("SURPLUS_TABLE").put_item(Item=item)
    logger.info("Created surplus %s", item["surplusId"])
    return response(201, to_api_item(item))


def validate(body):
    """Return the cleaned request fields, or raise a 400 ApiError."""
    fields = {}
    for name in REQUIRED_TEXT:
        value = body.get(name)
        if not isinstance(value, str) or not value.strip():
            raise invalid(f"{name} is required")
        fields[name] = value.strip()

    portions = body.get("portions")
    # type() rather than isinstance(), because Python counts True as an integer.
    if type(portions) is not int or portions < 1:
        raise invalid("portions must be a whole number of at least 1")
    fields["portions"] = portions

    tags = body.get("tags", [])
    if not isinstance(tags, list) or not all(isinstance(tag, str) for tag in tags):
        raise invalid("tags must be a list of text values")
    fields["tags"] = normalise_tags(tags)

    try:
        deadline = to_utc(body.get("pickupDeadline"))
    except (TypeError, ValueError) as err:
        raise invalid("pickupDeadline must be a date and time with a timezone") from err
    if deadline <= utc_now():
        raise invalid("pickupDeadline must be in the future")
    fields["pickupDeadline"] = deadline

    photo_key = body.get("photoKey")
    if photo_key is not None and not isinstance(photo_key, str):
        raise invalid("photoKey must be text")
    if photo_key:
        fields["photoKey"] = photo_key
    return fields


def invalid(message):
    return ApiError(400, "VALIDATION_ERROR", message)


def detect_labels(photo_key):
    """Ask Rekognition what is in the photo. A failure never blocks the post."""
    if not photo_key:
        return []
    try:
        result = aws.client("rekognition", config=REKOGNITION_CONFIG).detect_labels(
            Image={"S3Object": {"Bucket": os.environ["PHOTO_BUCKET"], "Name": photo_key}},
            MaxLabels=10,
            MinConfidence=70,
        )
    except (BotoCoreError, ClientError):
        logger.exception("Rekognition failed for %s", photo_key)
        return []
    return [label["Name"] for label in result["Labels"]]
