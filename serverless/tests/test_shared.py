import json
from decimal import Decimal

import pytest

from shared.api import ApiError, error_response, parse_body, require_role
from shared.surplus import normalise_tags, to_api_item, to_utc


def test_to_utc_converts_offset():
    assert to_utc("2027-01-02T13:30:00+08:00") == "2027-01-02T05:30:00Z"


def test_to_utc_rejects_missing_timezone():
    with pytest.raises(ValueError):
        to_utc("2027-01-02T13:30:00")


def test_to_utc_pads_early_years():
    # Linux does not pad years in strftime, and "27-01-02" would sort after "2026".
    assert to_utc("0027-01-02T05:30:00Z") == "0027-01-02T05:30:00Z"


def test_normalise_tags():
    assert normalise_tags([" Halal ", "halal", "", "Rice"]) == ["halal", "rice"]


def test_to_api_item_fills_nulls_and_converts_numbers():
    item = to_api_item({"surplusId": "s1", "portions": Decimal("5")})
    assert item["portions"] == 5 and type(item["portions"]) is int
    assert item["claimedByOrgId"] is None and item["pickupQrToken"] is None


def test_require_role(api_event):
    event = api_event({}, role="Volunteer,CanteenStaff")
    assert require_role(event, "CanteenStaff")["sub"] == "user-1"
    with pytest.raises(ApiError) as err:
        require_role(api_event({}, role="Volunteer"), "CanteenStaff")
    assert (err.value.status, err.value.code) == (403, "FORBIDDEN")


def test_missing_claims_is_401():
    with pytest.raises(ApiError) as err:
        require_role({}, "CanteenStaff")
    assert (err.value.status, err.value.code) == (401, "UNAUTHORIZED")


@pytest.mark.parametrize("body", [None, "not json", "[]"])
def test_parse_body_rejects_non_objects(body):
    with pytest.raises(ApiError) as err:
        parse_body({"body": body})
    assert (err.value.status, err.value.code) == (400, "VALIDATION_ERROR")


def test_error_response_matches_contract():
    res = error_response(ApiError(403, "FORBIDDEN", "No access"))
    error = json.loads(res["body"])["error"]
    assert res["statusCode"] == 403
    assert res["headers"]["Access-Control-Allow-Origin"] == "*"
    assert error["code"] == "FORBIDDEN" and error["message"] == "No access"
    assert error["timestamp"].endswith("Z")
