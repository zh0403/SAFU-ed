# Serverless Events Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

> **Updated 1 Jan 2027:** Tasks 1-7 were finished in Python, then rewritten in C# when the team changed language. Their file names and commands below are out of date; see `serverless/README.md`. Task 8 still applies, using that README's deploy commands and the single `safu-serverless` stack. `dev-tables.yaml` is gone.

**Goal:** Build and deploy M2's five serverless functions: posting surplus, routing events, notifying organisations, expiring food and managing email alerts.

**Architecture:** Five Python Lambdas share one code folder and a small `shared` package. `events.yaml` deploys them with their topics, queue, DLQ, alarm and schedule. Teammates' tables, bucket and WebSocket endpoint are parameters, so this stack can be tested before theirs exist.

**Tech Stack:** Python 3.12, boto3 (supplied by the Lambda runtime), AWS SAM, pytest, moto, uv, cfn-lint.

**Spec:** `docs/superpowers/specs/2026-12-24-serverless-events-design.md`; API contract: `docs/openapi.yaml`

## Global Constraints

- Region `us-east-1`. Every function uses `arn:aws:iam::${AWS::AccountId}:role/LabRole`. Create no IAM roles or policies.
- No SES, X-Ray or EventBridge Scheduler. No credentials in Git.
- Timestamps are UTC, `YYYY-MM-DDTHH:MM:SSZ`.
- `pickupQrToken` never appears in an event, push or email.
- Tags are trimmed, lowercased and de-duplicated, both when posting and in alert preferences.
- Store absent nullable fields by **omitting** them. DynamoDB rejects a `NULL` value in a GSI key such as `claimedByOrgId`.
- Lambda handlers are `handler(event, context)`. Run tests from `serverless/` with:
  `uv run --no-project --python 3.12 --with-requirements requirements-dev.txt pytest`
  (called `TEST` below; append the path shown).

## Review Focus

1. Title with emoji, line breaks or over 100 characters: the email still sends, because the subject is fixed (Task 4).
2. Deadline with an offset such as `+08:00`: stored as the equivalent UTC time; one with no timezone gets 400 (Task 2).
3. Alert settings changed after the user unsubscribed from the email link: they are subscribed again, with no error (Task 6).
4. Post with no tags: it saves, and unfiltered subscribers still get the email (Tasks 2 and 4).
5. More overdue items or connections than one DynamoDB page: all are processed (Tasks 4 and 5).

## Files

```text
serverless/
  requirements-dev.txt, pytest.ini
  lambdas/shared/{__init__,aws,api,surplus}.py
  lambdas/{post_surplus,stream_router,notify_organisations,expire_surplus,alert_preferences}.py
  tests/conftest.py and one test_<module>.py per module
  infra/events.yaml        M2's deployable stack
  infra/dev-tables.yaml    stand-in tables for testing alone; never used for the final deployment
```

---

### Task 1: Shared helpers and test setup

**Files:** Create `serverless/requirements-dev.txt`, `serverless/pytest.ini`, `serverless/lambdas/shared/*.py`, `serverless/tests/conftest.py`, `serverless/tests/test_shared.py`

**Interfaces (produces):**
- `shared.aws`: `client(service: str, **kwargs)`; `table(env_var: str)` returns the DynamoDB Table named by that environment variable. Create both on each call, so tests can patch them.
- `shared.api`: `ApiError(status: int, code: str, message: str)`; `response(status: int, body: dict) -> dict`; `error_response(err: ApiError) -> dict`; `require_role(event: dict, *roles: str) -> dict` returns the claims; `parse_body(event: dict) -> dict`
- `shared.surplus`: `utc_now() -> str`; `to_utc(value: str) -> str`, raising `ValueError`; `normalise_tags(tags: list[str]) -> list[str]`, order preserved; `to_api_item(item: dict) -> dict`

- [ ] **Step 1: Add the setup files**

`requirements-dev.txt`: `boto3`, `pytest`, `moto[dynamodb,sns]>=5`. `pytest.ini`: `pythonpath = lambdas`, `testpaths = tests`.

`conftest.py` provides:
- An autouse fixture setting `AWS_DEFAULT_REGION=us-east-1`, dummy AWS keys, and `SURPLUS_TABLE`, `CONNECTIONS_TABLE`, `ALERT_PREFERENCES_TABLE`, `EVENTS_TOPIC_ARN`, `ALERTS_TOPIC_ARN`, `PHOTO_BUCKET`, `WS_ENDPOINT`.
- A `tables` fixture that creates the three tables inside `mock_aws`, with the spec's keys and the GSI `status-pickupDeadline-index`.
- `api_event(body, role="CanteenStaff")`, with claims at `requestContext.authorizer.claims`: `sub="user-1"`, `email="user@example.com"`, `custom:orgId="school-1"`, `custom:orgName="Test School"`, `cognito:groups=role`.

- [ ] **Step 2: Write the failing tests**

```python
def test_to_utc_converts_offset():
    assert to_utc("2027-01-02T13:30:00+08:00") == "2027-01-02T05:30:00Z"

def test_to_utc_rejects_missing_timezone():
    with pytest.raises(ValueError):
        to_utc("2027-01-02T13:30:00")

def test_normalise_tags():
    assert normalise_tags([" Halal ", "halal", "", "Rice"]) == ["halal", "rice"]

def test_to_api_item_fills_nulls_and_converts_numbers():
    item = to_api_item({"surplusId": "s1", "portions": Decimal("5")})
    assert item["portions"] == 5 and type(item["portions"]) is int
    assert item["claimedByOrgId"] is None and item["pickupQrToken"] is None

def test_require_role(api_event):
    assert require_role(api_event({}, role="Volunteer,CanteenStaff"), "CanteenStaff")["sub"] == "user-1"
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
    assert error["code"] == "FORBIDDEN" and error["message"] == "No access" and error["timestamp"].endswith("Z")
```

- [ ] **Step 3: Run `TEST tests/test_shared.py`.** Expected: FAIL, `No module named 'shared'`.
- [ ] **Step 4: Implement the interfaces above.** `to_api_item` fills every `nullable: true` field of `SurplusItem` with `None`.
- [ ] **Step 5: Run the same command.** Expected: all PASS.
- [ ] **Step 6: Commit** `serverless/` as `feat(serverless): add shared lambda helpers`.

---

### Task 2: PostSurplus

**Files:** Create `serverless/lambdas/post_surplus.py`, `serverless/tests/test_post_surplus.py`

**Interfaces:** Consumes all of `shared`. Produces `handler`; `detect_labels(photo_key: str | None) -> list[str]`; `validate(body: dict) -> dict`

- [ ] **Step 1: Write the failing tests.** `VALID` has title `Chicken rice`, foodType `Cooked meal`, portions `20`, tags `["Halal"]`, pickupPoint `Canteen A` and a deadline two hours from now.

| Test | Arrange | Assert |
|---|---|---|
| `test_creates_available_item` | `VALID` | 201; status `AVAILABLE`; `schoolId == "school-1"`; `schoolName == "Test School"`; `createdBy == "user-1"`; tags `["halal"]`; `createdAt == updatedAt`; item is in the table |
| `test_absent_fields_are_omitted_from_table` | `VALID` | `"claimedByOrgId" not in stored`; the response has it as `None` |
| `test_no_tags_is_valid` | no `tags` key | 201; tags `[]` |
| `test_offset_deadline_stored_as_utc` | same deadline at `+08:00` | stored value ends in `Z` and is the same instant |
| `test_wrong_role` | role `CharityNGO` | 403 `FORBIDDEN`; table empty |
| `test_invalid_input` (parametrised) | blank title; portions `0`, `True`, `"5"`; tags `"halal"`; past deadline; deadline with no timezone; each required field missing | 400 `VALIDATION_ERROR`; table empty |
| `test_labels_saved` | Rekognition stub returns `Rice`, `Food`; `photoKey` set | `aiLabels == ["Rice", "Food"]` |
| `test_rekognition_failure_still_saves` | stub raises `ClientError` | 201; `aiLabels == []` |

- [ ] **Step 2: Run `TEST tests/test_post_surplus.py`.** Expected: FAIL, no module `post_surplus`.
- [ ] **Step 3: Implement.** `surplusId` is a UUID4 string. Call `detect_labels(Image={"S3Object": {"Bucket": PHOTO_BUCKET, "Name": photo_key}}, MaxLabels=10, MinConfidence=70)`. Skip Rekognition when there is no `photoKey`. Catch `ApiError` in the handler only.
- [ ] **Step 4: Run the same command.** Expected: all PASS.
- [ ] **Step 5: Commit** as `feat(serverless): add PostSurplus lambda`.

---

### Task 3: StreamRouter

**Files:** Create `serverless/lambdas/stream_router.py`, `serverless/tests/test_stream_router.py`

**Interfaces:** Consumes `aws.client`, `to_api_item`. Produces `handler`, returning `{"batchItemFailures": [...]}`; `build_event(record: dict) -> dict | None`, which returns the spec's event format

- [ ] **Step 1: Write the failing tests**

| Test | Arrange | Assert |
|---|---|---|
| `test_insert` | INSERT, `eventID="e1"` | `eventId == "e1"`; type `SURPLUS_CREATED`; `occurredAt` equals the item's `updatedAt` |
| `test_status_change` | `AVAILABLE` to `CLAIMED` | type `SURPLUS_STATUS_CHANGED` |
| `test_ignores_other_changes` | portions edited; REMOVE record | `None` for both |
| `test_qr_token_removed` | new image has `pickupQrToken` | key absent from `surplus`; token value absent from the published message |
| `test_publish_failure_stops_batch` | three records; publishing the second raises `ClientError` | failures are `[{"itemIdentifier": <second SequenceNumber>}]`; third not published |

- [ ] **Step 2: Run `TEST tests/test_stream_router.py`.** Expected: FAIL, no module.
- [ ] **Step 3: Implement.** Decode images with `boto3.dynamodb.types.TypeDeserializer`. Publish JSON to `EVENTS_TOPIC_ARN`. Stop at the first failure so item order is kept.
- [ ] **Step 4: Run the same command.** Expected: all PASS.
- [ ] **Step 5: Commit** as `feat(serverless): add StreamRouter lambda`.

---

### Task 4: NotifyOrganisations

**Files:** Create `serverless/lambdas/notify_organisations.py`, `serverless/tests/test_notify_organisations.py`

**Interfaces:** Consumes the event format from Task 3 as the raw SQS body. Produces `handler`, returning `{"batchItemFailures": [...]}`; `push(event: dict) -> None`; `send_email(event: dict) -> None`

- [ ] **Step 1: Write the failing tests**

| Test | Arrange | Assert |
|---|---|---|
| `test_pushes_to_every_connection` | two connections | each receives the event JSON |
| `test_reads_all_connection_pages` | scan stub returns two pages | connections on both pages are pushed |
| `test_gone_connection_deleted` | first push raises `GoneException` | that row deleted; second still pushed; no batch failure |
| `test_other_push_error_is_not_retried` | push raises a throttling `ClientError` | row kept; no batch failure |
| `test_no_endpoint_skips_push` | `WS_ENDPOINT=""` | no push; email still sent |
| `test_email_only_when_available` | `AVAILABLE`, then `CLAIMED` | one email publish in total |
| `test_email_tags_attribute` | tags `["halal"]`, then `[]` | `{"DataType": "String.Array", "StringValue": '["halal"]'}`; then no `tags` attribute |
| `test_unusual_title` | title of 150 characters with an emoji and a line break | `Subject == "New surplus food available"`; title is in the message |
| `test_bad_message_fails_alone` | bodies: valid, `not-json` | failures contain only the second `messageId` |
| `test_email_failure_is_retried` | publish raises `ClientError` | that `messageId` is in the failures |

- [ ] **Step 2: Run `TEST tests/test_notify_organisations.py`.** Expected: FAIL, no module.
- [ ] **Step 3: Implement.** Push first, then email. Use `apigatewaymanagementapi` with `endpoint_url=WS_ENDPOINT`. The email lists title, portions, school, pickup point and deadline (marked UTC), and goes to `ALERTS_TOPIC_ARN`.
- [ ] **Step 4: Run the same command.** Expected: all PASS.
- [ ] **Step 5: Commit** as `feat(serverless): add NotifyOrganisations lambda`.

---

### Task 5: ExpireSurplus

**Files:** Create `serverless/lambdas/expire_surplus.py`, `serverless/tests/test_expire_surplus.py`

**Interfaces:** Consumes `aws.table`, `utc_now`. Produces `handler`, returning `{"expired": int}`; `expire_item(table, surplus_id: str, now: str) -> bool`

- [ ] **Step 1: Write the failing tests**

| Test | Arrange | Assert |
|---|---|---|
| `test_expires_only_overdue_available` | overdue `AVAILABLE`, future `AVAILABLE`, overdue `CLAIMED` | `{"expired": 1}`; the other two unchanged; `updatedAt` changed on the first |
| `test_deadline_equal_to_now_expires` | deadline equals patched `utc_now` | `{"expired": 1}` |
| `test_claim_wins_race` | item is already `CLAIMED`; call `expire_item` | `False`; still `CLAIMED` |
| `test_extended_deadline_wins_race` | `AVAILABLE` with a future deadline; call `expire_item` | `False`; still `AVAILABLE` |
| `test_processes_all_pages` | query stub returns two pages | items on both pages expire |

- [ ] **Step 2: Run `TEST tests/test_expire_surplus.py`.** Expected: FAIL, no module.
- [ ] **Step 3: Implement.** Query `status-pickupDeadline-index` for `AVAILABLE` and `pickupDeadline <= now`. Update on the condition `status = AVAILABLE AND pickupDeadline <= now`. Only `ConditionalCheckFailedException` returns `False`; other errors propagate.
- [ ] **Step 4: Run the same command.** Expected: all PASS.
- [ ] **Step 5: Commit** as `feat(serverless): add ExpireSurplus lambda`.

---

### Task 6: AlertPreferences

**Files:** Create `serverless/lambdas/alert_preferences.py`, `serverless/tests/test_alert_preferences.py`

**Interfaces:** Consumes all of `shared`. Produces `handler`. Table row: `userId`, `email`, `tags`, `subscriptionArn`

- [ ] **Step 1: Write the failing tests** using an SNS stub

| Test | Arrange | Assert |
|---|---|---|
| `test_first_subscription` | tags `["Halal"]`, enabled | `subscribe` with `ReturnSubscriptionArn=True` and `FilterPolicy == '{"tags": ["halal"]}'`; row saved; body is `{"subscribed": true, "email": ..., "tags": ["halal"]}` |
| `test_no_tags_means_all_alerts` | tags `[]`, new user | `subscribe` has no `FilterPolicy` |
| `test_change_tags` | existing row, same email | `set_subscription_attributes` on the stored ARN; no `subscribe` |
| `test_clear_tags` | existing row, tags `[]` | `FilterPolicy` set to `"{}"` |
| `test_change_email` | existing row, new email | old ARN unsubscribed; new email subscribed |
| `test_stale_subscription_is_recreated` | setting attributes raises `NotFoundException` | `subscribe` called; new ARN saved |
| `test_disable` | existing row, `enabled` false | unsubscribed; row deleted; `subscribed` false |
| `test_disable_unconfirmed` | `unsubscribe` raises `InvalidParameterException` | 200; row deleted |
| `test_disable_without_subscription` | no row | 200; no SNS call |
| `test_roles` | each of the four roles | 200 for `CharityNGO`, `SchoolAdmin`; 403 for the others |
| `test_invalid_input` | email `nope`; tags `"halal"`; enabled `"yes"` | 400 `VALIDATION_ERROR`; no SNS call |

- [ ] **Step 2: Run `TEST tests/test_alert_preferences.py`.** Expected: FAIL, no module.
- [ ] **Step 3: Implement.** Match SNS errors on `err.response["Error"]["Code"]`, accepting names with and without the `Exception` suffix.
- [ ] **Step 4: Run `TEST`** (whole suite). Expected: all PASS.
- [ ] **Step 5: Commit** as `feat(serverless): add AlertPreferences lambda`.

---

### Task 7: SAM templates

**Files:** Create `serverless/infra/events.yaml`, `serverless/infra/dev-tables.yaml`

**Interfaces (produces):**
- `events.yaml` parameters: `SurplusTableName`, `SurplusStreamArn`, `ConnectionsTableName`, `PhotoBucketName`, `WsEndpoint` (default `""`)
- `events.yaml` outputs: `PostSurplusFunctionArn`, `AlertPreferencesFunctionArn` (M4 connects these to API Gateway and adds the invoke permissions), `NotifyQueueUrl`, `NotifyDlqUrl`
- `dev-tables.yaml` outputs: `SurplusTableName`, `SurplusStreamArn`, `ConnectionsTableName`

- [ ] **Step 1: Write `dev-tables.yaml`.** On-demand `Surplus` (stream `NEW_AND_OLD_IMAGES`, GSI `status-pickupDeadline-index` projecting `ALL`) and `Connections` (TTL on `expiresAt`), keyed as in the spec.
- [ ] **Step 2: Write `events.yaml`** with these values:

| Resource | Settings |
|---|---|
| All functions | `python3.12`, `CodeUri: ../lambdas/`, 256 MB, 10 s timeout (`NotifyOrganisations` 30 s), `LabRole` |
| Topics | `surplus-events`, `surplus-alerts` |
| `notify-queue` | visibility timeout 180 s; redrive to `notify-dlq`, `maxReceiveCount: 3`; queue policy lets only `surplus-events` send |
| Topic to queue | `RawMessageDelivery: true` |
| StreamRouter source | batch 10, `TRIM_HORIZON`, `ReportBatchItemFailures`, 5 retries, on-failure destination `notify-dlq` |
| Notify source | batch 1, `ReportBatchItemFailures` |
| ExpireSurplus source | SAM `Schedule` event, `rate(1 minute)` (an EventBridge rule, not Scheduler) |
| DLQ alarm | `ApproximateNumberOfMessagesVisible`, Maximum, 60 s, 1 period, `> 0`, missing data `notBreaching` |
| `AlertPreferences` table | PK `userId`, on-demand |

The StreamRouter failure destination is an addition to the spec. It meets the goal that no notification is silently lost.

- [ ] **Step 3: Run `uvx cfn-lint serverless/infra/*.yaml`** from the repo root. Expected: no errors.
- [ ] **Step 4: Run `grep -nE "AWS::IAM|Policies:|ScheduleV2" serverless/infra/*.yaml`.** Expected: no output.
- [ ] **Step 5: Commit** as `feat(serverless): add events stack template`.

---

### Task 8: Verify on AWS and hand over

**Files:** Create `serverless/README.md`

**Needs Jun Heng:** `brew install awscli aws-sam-cli`; a running Learner Lab session with its credentials in `~/.aws/credentials`; an inbox to confirm.

- [ ] **Step 1: Deploy.** Run `aws sts get-caller-identity`, then `sam deploy` for `dev-tables.yaml` (stack `safu-dev-tables`) and `events.yaml` (stack `safu-events`), using `--resolve-s3 --region us-east-1` and the first stack's outputs as parameters. Expected: both `CREATE_COMPLETE`.
- [ ] **Step 2: Subscribe.** Invoke AlertPreferences with a test event for tag `halal`, then confirm from the inbox. Expected: 200, and SNS shows the subscription as confirmed.
- [ ] **Step 3: Post.** Invoke PostSurplus with tag `halal`, then with `vegan`. Expected: 201 twice, and one email, for `halal` only.
- [ ] **Step 4: Expire.** Post with a deadline 90 seconds ahead. Expected: `EXPIRED` within about a minute of the deadline.
- [ ] **Step 5: Fail.** Send `not-json` to `notify-queue`. Expected: it reaches `notify-dlq` after 3 receives (about 9 minutes) and the alarm enters `ALARM`. Save a screenshot, then purge the DLQ.
- [ ] **Step 5a: Unsubscribe, then change settings.** Use the email's unsubscribe link, then invoke AlertPreferences with a different tag. Expected: a new confirmation email. SNS may instead accept the change on the old subscription and send nothing; if so, fix `update_filter` before handing over.
- [ ] **Step 6: Write the README.** Cover test and deploy commands, event format, parameters and outputs, and the notes below for teammates.
- [ ] **Step 7: Commit** as `docs(serverless): add events stack guide`.
- [ ] **Step 8: Repeat Step 3 with a browser connected** once M4's WebSocket API exists, passing its endpoint as `WsEndpoint`. Expected: a push within 5 seconds.

**Notes for teammates**
- **M3 and M1:** use the GSI name `status-pickupDeadline-index`; omit null attributes; update `updatedAt` on every change; claim only while `pickupDeadline > now`.
- **M4:** ignore repeated `eventId`s; delete by `connectionId`; use the Cognito ID token, since the functions read `custom:orgId` and `email`.
- **Everyone:** the contract has a `VALIDATION_ERROR` code but no 400 response. Add one so both stacks match, and lowercase tags in the monolith too.
