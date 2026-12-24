"""Rules for surplus items that several Lambdas share."""

from datetime import datetime, timezone
from decimal import Decimal

TIME_FORMAT = "%Y-%m-%dT%H:%M:%SZ"

# Fields the API contract marks as nullable. They are left out of DynamoDB when
# empty, because DynamoDB rejects a null value in an index key.
NULLABLE_FIELDS = (
    "photoKey",
    "photoUrl",
    "claimedByOrgId",
    "claimedByUserId",
    "claimedAt",
    "pickupQrToken",
    "volunteerId",
    "assignedAt",
    "pickedUpAt",
    "deliveredAt",
)


def utc_now():
    return datetime.now(timezone.utc).strftime(TIME_FORMAT)


def to_utc(value):
    """Convert an ISO 8601 time to UTC. Raises ValueError if it has no timezone."""
    parsed = datetime.fromisoformat(value)
    if parsed.tzinfo is None:
        raise ValueError("time must include a timezone")
    try:
        utc = parsed.astimezone(timezone.utc)
    except OverflowError as err:
        raise ValueError("time is out of range") from err
    # isoformat always writes a four-digit year; strftime does not on Linux.
    return utc.isoformat(timespec="seconds").replace("+00:00", "Z")


def normalise_tags(tags):
    """Trim and lowercase tags, dropping blanks and duplicates but keeping order."""
    cleaned = (tag.strip().lower() for tag in tags)
    return list(dict.fromkeys(tag for tag in cleaned if tag))


def to_api_item(item):
    """Convert a stored item to the contract's SurplusItem shape."""
    result = dict.fromkeys(NULLABLE_FIELDS)
    for key, value in item.items():
        result[key] = int(value) if isinstance(value, Decimal) else value
    return result
