# SAFU-ed (Food Hero Network System)

**Module:** CT071-3-3-DDAC — Designing & Developing Applications on the Cloud (Group 19)
**Submission Deadline:** Friday, 8 January 2027 (Week 13)

## Key Documents
- **Agent & Architecture Playbook:** `AGENTS.md`
- **Shared API Contract (Monolith & Serverless Parity):** `docs/openapi.yaml`

## Sub-Team Ownership & Branches
| Member | Sub-Team | Branch | Assigned Folder(s) |
| :--- | :--- | :--- | :--- |
| **M1: Kee Wen Fei** | Monolith Infra & App Shell | `monolith-infra` | `monolith/infra/`, `monolith/app/` |
| **M3: Chen Jun Voon** | Monolith Data & Business Logic | `monolith-data` | `monolith/app/` |
| **M2: Teh Jun Heng** | Serverless Event Pipeline & Cost | `serverless-events` | `serverless/infra/`, `serverless/lambdas/` |
| **M4: Khoo Zong Hao** | Serverless API/Auth, SPA & Testing | `serverless-api-spa` | `serverless/`, `frontend/`, `tests/k6/` |

## Locked AWS & Naming Standards (Must Match Across Team)
- **Region:** `us-east-1` (AWS Academy Learner Lab)
- **IAM Role:** Always reference `!Sub "arn:aws:iam::${AWS::AccountId}:role/LabRole"` (never create custom IAM roles in CloudFormation/SAM)
- **Backend Language:** C# (ASP.NET Core for the Monolith, .NET 10 for the Serverless Lambdas)
- **DynamoDB Tables:**
  - `SURPLUS_TABLE=safu-surplus` (PK: `surplusId`; GSIs: `StatusIndex`, `SchoolIndex`, `ClaimedByIndex`)
  - `CONNECTIONS_TABLE=safu-connections` (PK: `connectionId`; TTL: `expiresAt`)
- **4 Canonical Roles:** `CanteenStaff`, `CharityNGO`, `Volunteer`, `SchoolAdmin`
- **Environment Templates:** Copy `.env.example` to `.env` locally in `monolith/`, `serverless/`, or `frontend/`. **Never commit `.env`, `.pem`, `.key`, or AWS credentials.**
