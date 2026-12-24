"""Request and response helpers for Lambdas behind API Gateway."""

import json

from shared.surplus import utc_now


class ApiError(Exception):
    """An error to return to the caller in the contract's ErrorResponse format."""

    def __init__(self, status, code, message):
        super().__init__(message)
        self.status = status
        self.code = code
        self.message = message


def response(status, body):
    return {
        "statusCode": status,
        "headers": {
            "Content-Type": "application/json",
            # The SPA is served from S3, which is a different origin from the API.
            "Access-Control-Allow-Origin": "*",
        },
        "body": json.dumps(body),
    }


def error_response(err):
    error = {"code": err.code, "message": err.message, "timestamp": utc_now()}
    return response(err.status, {"error": error})


def require_role(event, *roles):
    """Return the caller's token claims, or raise if they lack all given roles."""
    authorizer = event.get("requestContext", {}).get("authorizer") or {}
    claims = authorizer.get("claims")
    if not claims:
        raise ApiError(401, "UNAUTHORIZED", "Sign in to continue")
    # API Gateway passes a user's groups as one comma-separated string.
    groups = claims.get("cognito:groups", "").split(",")
    if not set(groups) & set(roles):
        raise ApiError(403, "FORBIDDEN", "Your role cannot do this")
    return claims


def parse_body(event):
    try:
        body = json.loads(event.get("body") or "")
    except ValueError:
        body = None
    if not isinstance(body, dict):
        raise ApiError(400, "VALIDATION_ERROR", "Request body must be a JSON object")
    return body
