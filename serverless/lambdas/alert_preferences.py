"""PUT /users/me/alert-preferences: manage a user's surplus email alerts."""

import json
import logging
import os

from botocore.exceptions import ClientError

from shared import aws
from shared.api import ApiError, error_response, parse_body, require_role, response
from shared.surplus import normalise_tags

logger = logging.getLogger()
logger.setLevel(logging.INFO)


def handler(event, context):
    try:
        claims = require_role(event, "CharityNGO", "SchoolAdmin")
        email, tags, enabled = validate(parse_body(event))
        if enabled:
            enable_alerts(claims["sub"], email, tags)
        else:
            disable_alerts(claims["sub"])
    except ApiError as err:
        return error_response(err)
    return response(200, {"subscribed": enabled, "email": email, "tags": tags})


def validate(body):
    email, tags, enabled = body.get("email"), body.get("tags"), body.get("enabled")
    # SNS checks the address properly, so this only catches obvious mistakes.
    if not isinstance(email, str) or "@" not in email:
        raise ApiError(400, "VALIDATION_ERROR", "email must be a valid address")
    if not isinstance(tags, list) or not all(isinstance(tag, str) for tag in tags):
        raise ApiError(400, "VALIDATION_ERROR", "tags must be a list of text values")
    if not isinstance(enabled, bool):
        raise ApiError(400, "VALIDATION_ERROR", "enabled must be true or false")
    return email.strip(), normalise_tags(tags), enabled


def enable_alerts(user_id, email, tags):
    table = aws.table("ALERT_PREFERENCES_TABLE")
    sns = aws.client("sns")
    saved = table.get_item(Key={"userId": user_id}).get("Item")

    same_email = saved is not None and saved["email"] == email
    if same_email and update_filter(sns, saved["subscriptionArn"], tags):
        arn = saved["subscriptionArn"]
    else:
        arn = subscribe(sns, email, tags)
    table.put_item(
        Item={"userId": user_id, "email": email, "tags": tags, "subscriptionArn": arn}
    )
    # Last, so that a rejected new address leaves the old subscription working.
    if saved and not same_email:
        unsubscribe(sns, saved["subscriptionArn"])


def disable_alerts(user_id):
    table = aws.table("ALERT_PREFERENCES_TABLE")
    saved = table.get_item(Key={"userId": user_id}).get("Item")
    if saved:
        # Keep the record of an unconfirmed subscription. The user could still
        # confirm it later, and we need its ARN to change or remove it then.
        if unsubscribe(aws.client("sns"), saved["subscriptionArn"]):
            table.delete_item(Key={"userId": user_id})


def filter_policy(tags):
    return json.dumps({"tags": tags} if tags else {})


def subscribe(sns, email, tags):
    """Subscribe the address. SNS then emails it a confirmation link."""
    try:
        result = sns.subscribe(
            TopicArn=os.environ["ALERTS_TOPIC_ARN"],
            Protocol="email",
            Endpoint=email,
            ReturnSubscriptionArn=True,
            Attributes={"FilterPolicy": filter_policy(tags)} if tags else {},
        )
    except ClientError as err:
        if error_name(err) == "InvalidParameter":
            raise ApiError(400, "VALIDATION_ERROR", "This email cannot be subscribed") from err
        raise
    return result["SubscriptionArn"]


def update_filter(sns, arn, tags):
    """Change the tag filter. Returns False if the subscription no longer exists."""
    try:
        sns.set_subscription_attributes(
            SubscriptionArn=arn,
            AttributeName="FilterPolicy",
            AttributeValue=filter_policy(tags),
        )
        return True
    except ClientError as err:
        # The user may have used the unsubscribe link in an email.
        if error_name(err) == "NotFound":
            return False
        raise


def unsubscribe(sns, arn):
    """Returns False if SNS refuses because the address was never confirmed."""
    try:
        sns.unsubscribe(SubscriptionArn=arn)
    except ClientError as err:
        if error_name(err) == "InvalidParameter":
            logger.info("Subscription %s is unconfirmed, so it was not removed", arn)
            return False
        if error_name(err) != "NotFound":
            raise
    return True


def error_name(err):
    """SNS reports some errors both with and without an "Exception" suffix."""
    return err.response["Error"]["Code"].removesuffix("Exception")
