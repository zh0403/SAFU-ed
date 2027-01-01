# Serverless events design (M2)

**Owner:** Teh Jun Heng (M2) | **Status:** approved 24 Dec 2026 | **Branch:** `serverless-events`

Based on `AGENTS.md` and `docs/openapi.yaml`. The proposal PDF was not available
when this was written; check this document against it, especially the second SNS topic.

**Updated 1 Jan 2027:** the team moved from Python to C#, so the functions are now .NET 10.
M2 owns the `Surplus` table, and both serverless members share `serverless/infra/template.yaml`.

## Intent

Tell charities and volunteers about surplus food within 5 seconds of it being
posted, and stop offering food whose pickup deadline has passed.

**Goals**
- The same API behaviour as the monolith, as defined in `docs/openapi.yaml`.
- A failed notification never blocks a post or a claim, and is never silently lost.
- Small functions that the owner can explain in the Q&A.

**Non-goals:** claiming, listing and dispatch (M4); Cognito, REST and WebSocket
API setup, and the SPA (M4); dashboards and cost analysis
(later M2 work).

**Constraints:** `us-east-1`; the existing `LabRole` for every Lambda; no custom IAM
roles; no SES, X-Ray or EventBridge Scheduler; no credentials in Git.

## Flow

```text
PostSurplus -> Surplus table -> DynamoDB Stream -> StreamRouter
  -> SNS surplus-events -> SQS notify-queue -> NotifyOrganisations
                              |                  |-> WebSocket @connections
                              |                  '-> SNS surplus-alerts -> email
                              '-> DLQ after 3 failed receives -> CloudWatch alarm

EventBridge rule (1 minute) -> ExpireSurplus -> Surplus table (-> same stream)
```

## Approaches

| Decision | Chosen | Alternative and trade-off |
|---|---|---|
| Email publishing | Separate `surplus-alerts` topic | Reusing `surplus-events` saves a topic, but the notifier would trigger itself in a loop |
| Infrastructure | SAM template | Raw CloudFormation needs no SAM CLI, but is longer and harder to explain |

## Components

**`PostSurplus`** (`POST /surplus`)
- Allows `CanteenStaff` only (403 otherwise) and validates `CreateSurplusRequest`.
  The deadline must be in the future.
- Calls Rekognition `DetectLabels` when `photoKey` is present. On failure it logs the
  error and saves with empty `aiLabels`.
- Saves the item as `AVAILABLE` and returns 201 with `SurplusItem`.

**`StreamRouter`**
- Reads new and old images. Publishes on creation or status change; ignores other edits.
- Removes `pickupQrToken` before publishing.

**`NotifyOrganisations`**
- Pushes every event to connected users. A `GoneException` deletes that connection;
  other push errors are logged and do not fail the message.
- Emails only when an item becomes `AVAILABLE`, with its food tags as an SNS message
  attribute. A failed email publish fails the message, so SQS retries it.
- Reports partial batch failures, so one bad message does not retry the whole batch.

**`ExpireSurplus`**
- Queries `AVAILABLE` items past their deadline and sets them to `EXPIRED`, on the
  condition that they are still `AVAILABLE` and overdue. Losing that race to a claim is
  a normal outcome, not an error.

**`AlertPreferences`** (`PUT /users/me/alert-preferences`)
- Allows `CharityNGO` and `SchoolAdmin`. Manages the user's `surplus-alerts` email
  subscription and its tag filter. No tags means all alerts.
- Stores the subscription ARN per user so that later changes can find it.
- SNS sends nothing until the recipient confirms by email.

## Event format (shared with M4)

SNS and WebSocket messages use the same JSON:

```json
{
  "eventId": "unique per stream record",
  "eventType": "SURPLUS_CREATED | SURPLUS_STATUS_CHANGED",
  "occurredAt": "2027-01-02T05:30:00Z",
  "surplus": { "surplusId": "...", "status": "AVAILABLE", "...": "SurplusItem without pickupQrToken" }
}
```

Delivery is at least once, so duplicates are possible. The SPA should ignore an
`eventId` it has already seen. A rare duplicate email is accepted.

## Tables

| Table | Proposed keys | Agree with |
|---|---|---|
| `safu-surplus` | PK `surplusId`; `StatusIndex` (`status` + `pickupDeadline`), `SchoolIndex` (`schoolId` + `createdAt`), `ClaimedByIndex` (`claimedByOrgId` + `claimedAt`); stream with new and old images | M4 |
| `safu-connections` | PK `connectionId`; `expiresAt` as TTL | M4 |
| `AlertPreferences` | PK `userId` | M2 only |

All timestamps are UTC in the form
`YYYY-MM-DDTHH:MM:SSZ`, because the expiry query compares them as strings.

## Testing

- Unit tests run without AWS, using DynamoDB Local, and cover: role and validation errors, Rekognition failure,
  ignored edits, QR token removal, dead connections, partial batch failure, and the
  expire-versus-claim race.
- On AWS: a post reaches a browser and a confirmed inbox; a forced failure reaches the
  DLQ after 3 tries and raises the alarm; an overdue item expires at the next run.

## Assistant's calls to check

These were filled in while writing, beyond the design approved in chat:
- Only items becoming `AVAILABLE` send email; every event is pushed to all connected users.
- `AlertPreferences` gets its own small table.
- Push errors other than dead connections are logged, not retried, to avoid repeat emails.

## Left to the builder

File layout, helper names, Lambda memory and timeouts, batch sizes, and log fields.
