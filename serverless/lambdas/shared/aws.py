"""AWS connections used by every Lambda."""

import os

import boto3


def client(service, **kwargs):
    return boto3.client(service, **kwargs)


def table(env_var):
    """The DynamoDB table whose name is stored in the given environment variable."""
    return boto3.resource("dynamodb").Table(os.environ[env_var])
