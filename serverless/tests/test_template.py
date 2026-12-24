from pathlib import Path

import yaml

import notify_organisations

TEMPLATE = Path(__file__).parent.parent / "infra" / "events.yaml"


class CloudFormationLoader(yaml.SafeLoader):
    """Reads CloudFormation tags such as !Ref as plain values."""


CloudFormationLoader.add_multi_constructor("!", lambda loader, suffix, node: node.value)


def test_notifier_has_time_to_finish_before_sqs_retries():
    resources = yaml.load(TEMPLATE.read_text(), CloudFormationLoader)["Resources"]
    notifier = resources["NotifyOrganisationsFunction"]["Properties"]
    queue = resources["NotifyQueue"]["Properties"]
    # One message per run, so a timeout can never resend another message's email.
    assert notifier["Events"]["Queue"]["Properties"]["BatchSize"] == 1
    assert notifier["Timeout"] >= notify_organisations.PUSH_SECONDS + 10
    assert queue["VisibilityTimeout"] >= 6 * notifier["Timeout"]
