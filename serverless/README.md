# Serverless stack

C# Lambda functions on .NET 10, deployed with AWS SAM. Everything is in one template, `infra/template.yaml`, so the shared live stack is updated with one deployment.

## Adding a function
1. Add a class to `lambdas/SafuEd.Lambdas/`. Use `Shared/Api.cs` for roles, request bodies and errors, and `Shared/SurplusItem.cs` to read and save surplus.
2. Add it to `infra/template.yaml` with the handler `SafuEd.Lambdas::SafuEd.Lambdas.<ClassName>::Handle` and the `LabRole` line.
3. Update `updatedAt` on every change to a surplus item. Claim only while `pickupDeadline` is later than now.

## Testing
Needs Docker and a .NET SDK, version 10 or newer. Run from `serverless/`:

```bash
docker run -d --rm --name safu-dynamodb-test -p 8000:8000 amazon/dynamodb-local
dotnet run --project tests/SafuEd.Lambdas.Tests
```

The tests delete every table in that local database. They never connect to AWS.

## Deploying
Start Learner Lab and refresh `~/.aws/credentials` first. Run from `serverless/`:

```bash
sam build -t infra/template.yaml
sam deploy --stack-name safu-serverless --resolve-s3 --region us-east-1
```

Add `--parameter-overrides PhotoBucketName=... WsEndpoint=https://...` once those exist.

## Table indexes

| Index on `safu-surplus` | Partition key | Sort key |
|---|---|---|
| `StatusIndex` | `status` | `pickupDeadline` |
| `SchoolIndex` | `schoolId` | `createdAt` |
| `ClaimedByIndex` | `claimedByOrgId` | `claimedAt` |

## Event format
Browsers receive this JSON over the WebSocket. Ignore an `eventId` you have already seen, because duplicates are possible.

```json
{
  "eventId": "...",
  "eventType": "SURPLUS_CREATED or SURPLUS_STATUS_CHANGED",
  "occurredAt": "2027-01-02T05:30:00Z",
  "surplus": { "surplusId": "...", "status": "AVAILABLE" }
}
```

`surplus` is the contract's `SurplusItem` without `pickupQrToken`.
