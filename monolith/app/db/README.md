# Monolith database

MySQL 8.4, schema owned by Chen Jun Voon (M3). The SQL is in `migrations/`.

## Run it locally

From `monolith/app`:

```bash
export DB_HOST=127.0.0.1 DB_PORT=3307 DB_NAME=safued DB_USER=root
export DB_PASSWORD=...      # your local Docker password
export DEMO_PASSWORD=...    # at least 8 characters, for the demo logins

dotnet run --project src/SafuEd.Api -- seed   # update the tables, add the demo accounts, then stop
dotnet run --project src/SafuEd.Api           # update the tables, then start the API
dotnet test                                   # uses a separate safued_test database, rebuilt each run
```

The app runs any new migration each time it starts. To change the schema, add a new file
such as `002_add_something.sql`. Never edit a migration that has already run. The `DB_NAME`
database must exist before the app starts.

To try the API before `/auth/login` exists, make a test token for a demo account. It lasts
8 hours and works only in Development:

```bash
export JWT_SECRET=...       # any text of at least 32 characters
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/SafuEd.Api -- dev-token CharityNGO
```

Demo accounts: `canteen@example.com`, `charity@example.com`,
`volunteer@example.com` and `admin@example.com`.

## Rules for every table

- IDs are UUID text, made in C# with `Guid.NewGuid().ToString()`.
- Times are UTC `DATETIME(6)`. Connect with `Db.OpenAsync()`, which sets the session to UTC.
- `created_at` and `updated_at` fill themselves in. MySQL changes `updated_at`
  whenever an update changes the row.

## `organisations`

Schools, charities and volunteer groups.

| Column | Type | Meaning | API / JWT name |
|---|---|---|---|
| `org_id` | VARCHAR(36), primary key | Organisation ID | `orgId`, `custom:orgId` |
| `org_name` | VARCHAR(255), unique | Name, ignoring upper/lower case when compared | `orgName`, `custom:orgName` |
| `approved` | BOOLEAN, default false | Set by a SchoolAdmin | `approved` |
| `created_at`, `updated_at` | DATETIME(6) | Automatic | |

## `users`

| Column | Type | Meaning | API / JWT name |
|---|---|---|---|
| `user_id` | VARCHAR(36), primary key | User ID | `userId`, `sub` |
| `email` | VARCHAR(255), unique | Login, ignoring upper/lower case when compared | `email` |
| `password_hash` | VARCHAR(255) | Made by ASP.NET Core `PasswordHasher<T>`; never return it | |
| `name` | VARCHAR(255) | Display name | `name` |
| `role` | ENUM | `CanteenStaff`, `CharityNGO`, `Volunteer` or `SchoolAdmin` | `role`, `cognito:groups` |
| `org_id` | VARCHAR(36), links to `organisations` | The user's organisation | `orgId`, `custom:orgId` |
| `created_at`, `updated_at` | DATETIME(6) | Automatic | |

### Notes for WF's `/auth` endpoints

- **Register:** insert the organisation first, then the user. `password_hash` uses ASP.NET
  Core's `PasswordHasher<T>` (`Microsoft.AspNetCore.Identity`, already included), so hash with
  `new PasswordHasher<object>().HashPassword(new object(), password)`.
- **Login:** it must check with the same hasher, or the demo accounts cannot sign in:
  `new PasswordHasher<object>().VerifyHashedPassword(new object(), hash, password)`.
  Any result except `PasswordVerificationResult.Failed` is a correct password.
- **Same organisation name:** `org_name` is unique, so a second person from that
  organisation must reuse its `org_id`. Anyone who types an approved charity's name
  would then join it, so please decide how to check this.
- **New organisations** start with `approved = FALSE`. Do not set it at registration.

### Notes for WF's deployment

- **.NET 10 on EC2:** publish self-contained, so EC2 does not need .NET installed:
  `dotnet publish src/SafuEd.Api -c Release -r linux-x64 --self-contained`.
- **`JWT_SECRET`** must be at least 32 characters, because HS256 needs a 256-bit key.
- **CORS:** the SPA is served from S3, a different address from the API, so `Program.cs`
  must allow it. The temporary version does not.
- **401 and 403 responses** must use the contract's `ErrorResponse`. `Shell/AuthSetup.cs`
  shows how with `ApiException`.
- **Photos:** replace `Shell/PhotoService.cs`, but keep the `IPhotoService` interface and
  register it in `Program.cs`. `GetPhotoUrl` runs for every batch in a list, so it must be
  fast. Making a presigned URL is, because it does not call AWS.
- **`Program.cs`** must call `builder.Services.AddSafuEd()`, then
  `await app.MigrateDatabaseAsync()` before `app.Run()`.

### Email alerts: confirm before recording the video

- **Every subscriber must click the link in AWS's confirmation email.** Until then, SNS
  sends them no alerts. The email comes from AWS, so check the spam folder too.
- **Use real inboxes.** The demo logins end in `@example.com`, which cannot receive email.
  Sign in as the demo charity or admin and save a real address in the alert preferences
  (`PUT /users/me/alert-preferences`). It does not have to match the login email. Then
  open that inbox and confirm.
- Changing only the tags keeps the confirmation. Changing the address needs a new one.
- If the SNS topic is deleted and created again, save the preferences and confirm again.
- The serverless stack has its own topic, so its subscribers must confirm separately.

For the deployment, EC2 needs `SNS_TOPIC_ARN`, and `LabRole` must be allowed to publish,
subscribe, unsubscribe and set subscription attributes. EC2 must also be able to reach SNS:
from a private subnet, that needs a NAT gateway or a VPC endpoint. If it cannot, requests
still work, but each new post waits about 2 seconds and its alert is lost.

## `surplus`

One row per food batch, from posting to delivery.

| Column | Type | Meaning | API name |
|---|---|---|---|
| `surplus_id` | VARCHAR(36), primary key | Batch ID | `surplusId` |
| `school_id` | VARCHAR(36), links to `organisations` | School that posted it; `schoolName` is looked up from here | `schoolId`, `schoolName` |
| `created_by` | VARCHAR(36), links to `users` | Canteen staff user | `createdBy` |
| `title` | VARCHAR(255) | Short name | `title` |
| `food_type` | VARCHAR(255) | Kind of food | `foodType` |
| `portions` | INT, at least 1 | Number of meals | `portions` |
| `tags` | JSON list | Food tags, used to filter alerts | `tags` |
| `ai_labels` | JSON list | Labels from Rekognition | `aiLabels` |
| `pickup_point` | VARCHAR(255) | Where to collect | `pickupPoint` |
| `photo_key` | VARCHAR(512), optional | S3 key; `photoUrl` is made from it | `photoKey` |
| `status` | ENUM, default `AVAILABLE` | Lifecycle step | `status` |
| `pickup_deadline` | DATETIME(6) | Last moment to claim | `pickupDeadline` |
| `request_delivery` | BOOLEAN, default true | False means the charity collects the food itself | `requestDelivery` (claim request only) |
| `claimed_by_org_id` | VARCHAR(36), optional, links to `organisations` | Charity that claimed it | `claimedByOrgId` |
| `claimed_by_user_id` | VARCHAR(36), optional, links to `users` | Person who claimed it | `claimedByUserId` |
| `claimed_at` | DATETIME(6), optional | Time of claim | `claimedAt` |
| `pickup_qr_token` | VARCHAR(64), optional | Secret shown as the pickup QR code | `pickupQrToken` |
| `volunteer_id` | VARCHAR(36), optional, links to `users` | Volunteer who accepted | `volunteerId` |
| `assigned_at` | DATETIME(6), optional | Time of acceptance | `assignedAt` |
| `picked_up_at` | DATETIME(6), optional | Time of pickup | `pickedUpAt` |
| `delivered_at` | DATETIME(6), optional | Time of delivery | `deliveredAt` |
| `created_at`, `updated_at` | DATETIME(6) | Automatic | `createdAt`, `updatedAt` |

The index `idx_status_deadline (status, pickup_deadline)` keeps the 1-minute expiry job fast.

## `alert_preferences`

One row per user who has set up email alerts.

| Column | Type | Meaning | API name |
|---|---|---|---|
| `user_id` | VARCHAR(36), primary key, links to `users` | Who the alerts belong to | |
| `email` | VARCHAR(255) | Address that gets the alerts | `email` |
| `tags` | JSON list | Food tags to alert on; empty means all | `tags` |
| `enabled` | BOOLEAN | Whether alerts are on | `enabled`, `subscribed` |
| `subscription_arn` | VARCHAR(512), optional | SNS subscription, kept so it can be changed or removed | |
| `created_at`, `updated_at` | DATETIME(6) | Automatic | |

## `schema_migrations`

Used only by `Migrator.cs`.

| Column | Type | Meaning |
|---|---|---|
| `name` | VARCHAR(255), primary key | Migration file that has run |
| `applied_at` | DATETIME(6) | When it ran |

## Behaviour decisions

The OpenAPI contract leaves these open. They describe how the monolith will behave.
The serverless stack should do the same so that both give the same results.

1. **Expiry.** Every minute, a batch becomes `EXPIRED` only if it is still `AVAILABLE`
   and `pickup_deadline <= now`. The update checks both conditions itself, so it can
   never overwrite a claim. `CLAIMED`, `ASSIGNED` and `PICKED_UP` batches never expire
   automatically. This matches the serverless `ExpireSurplus`.
   The status can change up to a minute after the deadline, but claims stop exactly at the
   deadline. The rule is one constant, `ExpiryRule` in `Expiry/ExpiryService.cs`.
   *Open question for the group:* also expire `CLAIMED` batches that no volunteer accepted?
   If so, change both stacks, and decide about self-collected batches, which never have a
   volunteer.
2. **Late accept.** A volunteer cannot accept a delivery after the pickup deadline. The
   API returns 409 `SURPLUS_EXPIRED`, and the batch stays `CLAIMED`.
3. **Self-collection.** If a charity claims with `requestDelivery: false`, volunteers do
   not see the batch in `GET /dispatches` and cannot accept it. Canteen staff scan the
   charity's QR code, which moves the batch straight from `CLAIMED` to `PICKED_UP`.
4. **QR visibility.** `pickupQrToken` is returned only to the charity that claimed the
   batch and the volunteer assigned to it. Everyone else gets `null`. The contract lets
   volunteers submit the token themselves, so it is not strong proof of handover.
5. **Unapproved charities.** They get 403 `FORBIDDEN` when they try to claim.
6. **Weight saved.** `estimatedKgSaved` = `mealsSaved` x 0.4 kg, where `mealsSaved` is the
   portions in batches `DELIVERED` in the last `days` days. The 0.4 kg figure is our
   assumption, not a sourced one. `expiredCount` covers `EXPIRED` batches whose deadline was
   in the same period. Every school is included, whoever asks.
7. **Forecast.** `forecastNextDayPortions` = portions posted in the last `days` days,
   divided by `days` and rounded to a whole number. Every posted batch counts, whatever
   happened to it later.
8. **Cancelling a claim.** Only the claiming charity can do it (403 for others), only while
   the batch is `CLAIMED` and only before the pickup deadline (409 `SURPLUS_EXPIRED` after
   it). All claim details are cleared, and the next claim gets a new QR token.
9. **Who can update a delivery.** Only the assigned volunteer, or canteen staff of the school
   that posted the batch. Everyone else gets 403 `FORBIDDEN`.
10. **Wrong or missing QR token.** 400 `VALIDATION_ERROR`, and the batch does not change. If
    the batch is not ready for pickup at all, it is 409 `INVALID_STATE_TRANSITION` instead.
11. **Late pickup.** Once a volunteer has accepted, pickup and delivery still work after the
    deadline. Otherwise the batch would be stuck, because it never expires automatically.
12. **Cancelled batches.** Claiming or accepting one returns 409 `INVALID_STATE_TRANSITION`.
    Accepting an `EXPIRED` batch returns 409 `SURPLUS_EXPIRED`.
13. **Alerts.** An email goes out whenever a batch becomes `AVAILABLE`: when it is posted, and
    again if a claim is cancelled. Tags are trimmed and lowercased. A subscriber gets an alert
    if any of their tags match, or for every batch if they chose no tags. This matches the
    serverless stack.
14. **Revoking approval.** The charity can make no new claims, but keeps those it already has.
15. **Editing a listing.** Only staff of the school that posted it (403 for others), only
    while it is `AVAILABLE` (409 `INVALID_STATE_TRANSITION`) and only before its deadline
    (409 `SURPLUS_EXPIRED`), so an expired batch cannot be revived. An empty edit gets 400.
16. **Slow SNS.** A post waits at most about 2 seconds for its alert. After that the post still
    succeeds, and the alert may be lost. The serverless stack retries through SQS instead,
    which is a real difference between the two architectures.
17. **Lists.** `GET /surplus` is newest first, `GET /dispatches` is earliest deadline first,
    and both return every match, because the contract has no paging.
