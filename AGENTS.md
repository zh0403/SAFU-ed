# AGENTS.md — SAFU-ed (Food Hero Network System)

> **Module:** CT071-3-3-DDAC (Designing and Developing Applications on the Cloud)  
> **Group:** Group 19 | **Topic:** Topic 3 — Stopping School Lunch Waste  
> **Final Deadline:** **8 January 2027**  
> **Canonical Proposal:** `G19_Task_1_Proposal.pdf` (always treat this file as the latest architectural contract)  
> **Knowledge Base:** Gemini Notebook `CT071-3-3 DDAC` (contains Task 1–3 guidelines, assignment brief, AI Declaration Form, and Chapters 0–13 lecture slides)

---

## 1. Hard Constraints & Agent Rules

1. **AWS Academy Learner Lab Only:**
   - Region: `us-east-1` (N. Virginia).
   - IAM: Must use the pre-provisioned **`LabRole`** for all EC2 instance profiles and Lambda execution roles. Do **not** write IaC that creates custom IAM roles or policies.
   - Secrets: **Never** commit AWS credentials (`appsettings.json`, `.env`, session tokens) to Git.
2. **Strict Architectural Alignment (Do Not Hallucinate Removed Services):**
   - **Frontend:** S3 Static Website hosting (public read-only SPA). *(No CloudFront/WAF/Route 53).*
   - **Email Alerts:** Amazon SNS email alerts. *(No Amazon SES).*
   - **Deadline Expiry:** 1-minute scheduled EventBridge Rule (Serverless) and 1-minute in-app cron with DB lock (Monolith). *(No EventBridge Scheduler).*
   - **Observability:** Amazon CloudWatch (Logs, Metrics, Alarms) + AWS CloudTrail. *(No AWS X-Ray).*
   - **Database (Monolith):** Single-AZ RDS MySQL (`db.t3.micro`) with automated backups to stay within lab budget.
   - **Roles:** 4 user groups (`Canteen Staff`, `Charity/NGO`, `Volunteer`, `School Admin`).
3. **Feature Parity Mandate:**
   - Both Monolith and Serverless stacks must expose the **same core API contract** and functional lifecycle: `AVAILABLE` $\rightarrow$ `CLAIMED` (atomic lock, HTTP 409 for losers) $\rightarrow$ `ASSIGNED` $\rightarrow$ `PICKED_UP` $\rightarrow$ `DELIVERED` (plus `EXPIRED` at deadline).
4. **Two-Subteam Ownership & AI Policy:**
   - The team is divided into **2 focused sub-teams** (Monolith Team: M1 + M3; Serverless Team: M2 + M4) so each member owns one stack cleanly without cross-stack context switching. Every member must still have verifiable Git commits in their assigned codebase and understand *both* architectures for the 5-minute individual Q&A (Task #3).
   - **Yellow-Tier AI Policy:** Keep code modular, clean, and explainable for the 5-minute individual Q&A (Task #3), and log AI prompts/verification notes for the AI Declaration Form.

---

## 2. Team Ownership Matrix (2-Subteam Execution Split)

| Member | Sub-Team & Role | Assigned Codebase & Branch | Primary Ownership |
| :--- | :--- | :--- | :--- |
| **M1: Kee Wen Fei** | **Monolith Team** — Infra & App Shell Lead | `monolith/` (`feat/monolith-infra`) | VPC, ALB, ASG, EC2, CloudFormation, ASP.NET Core app shell, JWT auth + 4 roles, `/health`, S3 presigned upload + Rekognition, CloudWatch logging |
| **M3: Chen Jun Voon** | **Monolith Team** — Data & Logic Lead | `monolith/` (`feat/monolith-data`) | RDS MySQL schema, surplus CRUD, SQL row-level claim locks (`409`), dispatch + QR, 1-min expiry cron with DB lock, SNS alerts, analytics/admin |
| **M2: Teh Jun Heng** | **Serverless Team** — Event Pipeline & Cost Lead | `serverless/` (`feat/serverless-events`) | DynamoDB `Surplus` + 3 GSIs + Streams, `PostSurplus` (+ Rekognition), `StreamRouter`, SNS $\rightarrow$ SQS (+ DLQ) $\rightarrow$ `NotifyOrganisations`, 1-min EventBridge `ExpireSurplus`, **Monitoring & Cost Analysis** |
| **M4: Khoo Zong Hao** | **Serverless Team** — API/Auth, SPA & Testing Lead | `serverless/`, `frontend/`, `tests/k6/` (`feat/serverless-api-spa`) | Cognito User Pool (4 groups), API Gateway REST + WebSocket (`WsConnect`/`WsDisconnect` + `Connections` TTL), `ListSurplus`, `ClaimSurplus` (conditional write), `AcceptDispatch`/`UpdateDelivery`, Shared S3 SPA, **k6 Testing & Evaluation** |

---

## 3. Target Architectures at a Glance

### Stack A: Server-Based Monolith
- **Network/Compute:** VPC (`10.0.0.0/16`), Public Subnets A/B, Private Subnets A/B, ALB, ASG EC2 (`t3.micro`, min 1 / max 2, scale-out CPU > 70%), SSM Session Manager (no Port 22).
- **Data/Storage/AI:** Single-AZ RDS MySQL (`db.t3.micro`, KMS encrypted), S3 private bucket (presigned URL photo upload), Amazon Rekognition (`DetectLabels`), SNS topic (tag filter policies).
- **Concurrency & Expiry:** SQL row-level lock (`UPDATE ... WHERE status = 'AVAILABLE'`) and 1-minute in-app cron with DB lock.

### Stack B: Event-Driven Serverless
- **Ingress/Auth:** S3 static website SPA, Cognito User Pool (4 role groups), API Gateway REST (Cognito authorizer, throttling), API Gateway WebSocket (`WsConnect`/`WsDisconnect` + `Connections` DynamoDB table with TTL).
- **Compute/Data/AI:** Request Lambdas (`PostSurplus` + Rekognition `DetectLabels`, `ListSurplus`, `ClaimSurplus` with reserved concurrency, `AcceptDispatch`/`UpdateDelivery`), DynamoDB `Surplus` table + 3 GSIs (on-demand, PITR).
- **Events/Expiry:** DynamoDB Streams $\rightarrow$ `StreamRouter` $\rightarrow$ SNS `surplus-events` $\rightarrow$ SQS `notify-queue` (+ SQS DLQ after 3 failures $\rightarrow$ CloudWatch Alarm) $\rightarrow$ `NotifyOrganisations` (WebSocket `@connections` + SNS email). 1-minute EventBridge Rule $\rightarrow$ `ExpireSurplus`.

---

## 4. Master Work List (Target: 8 Jan 2027)

### Stage 1: Contract Lock & Learner Lab Smoke Test *(Immediate — Days 1–2)*
- [x] Audit Task #2 and Task #3 rubric requirements from the assignment guideline (report structure, video length, naming conventions, required metrics).
- [x] Run AWS Learner Lab (`us-east-1` / `LabRole`) smoke test to verify permissions for: `rekognition:DetectLabels`, Cognito User Pools, API Gateway WebSockets, DynamoDB Streams, and EventBridge Rules. *(All 5 passed on 21 Dec 2026 — zero Task #1 deviations needed.)*
- [x] Freeze tech stack (C#: ASP.NET Core monolith, .NET 10 Lambdas) and publish a single **Shared OpenAPI Contract** (`docs/openapi.yaml`: endpoints, JSON payloads, HTTP `409 Conflict` format, JWT role claims) so the shared SPA works identically against both stacks.

### Stage 2: Core Implementation — Monolith Team *(Days 3–7 — M1 & M3)*
- [ ] **M1 (`feat/monolith-infra`):** Build CloudFormation stack (VPC, Public/Private Subnets, ALB, ASG EC2 `t3.micro`, Single-AZ RDS MySQL, S3 private bucket, SNS topic, CloudWatch Logs/Alarms using `LabRole`), ASP.NET Core app bootstrap, JWT auth + 4-role middleware, `/health`, and S3 presigned upload + Rekognition `DetectLabels`.
- [ ] **M3 (`feat/monolith-data`):** Build RDS MySQL schema + migrations, surplus CRUD, atomic SQL row-lock claiming (`409` for losers), volunteer dispatch + QR verification, 1-min expiry cron with DB lock, SNS tag-filtered notifications, and analytics/admin endpoints matching `docs/openapi.yaml`.

### Stage 3: Core Implementation — Serverless Team & Shared SPA *(Days 3–8 — M2 & M4)*
- [ ] **M2 (`feat/serverless-events`):** Provision DynamoDB `Surplus` table + 3 GSIs + Streams, build `PostSurplus` (+ Rekognition), `StreamRouter`, SNS `surplus-events` $\rightarrow$ SQS `notify-queue` (+ DLQ + CloudWatch Alarm) $\rightarrow$ `NotifyOrganisations` (WebSocket push + SNS email), and 1-min EventBridge Rule $\rightarrow$ `ExpireSurplus`.
- [ ] **M4 (`feat/serverless-api-spa`):** Provision Cognito User Pool (4 role groups), API Gateway REST (Cognito authorizer) + WebSocket API (`WsConnect`/`WsDisconnect` + `Connections` table with TTL), build `ListSurplus`, `ClaimSurplus` (DynamoDB conditional write + reserved concurrency), `AcceptDispatch`/`UpdateDelivery`, and build the Shared S3 SPA (`frontend/`) with Monolith vs. Serverless URL toggle.

### Stage 4: AWS Deployment & Parity Verification *(Days 9–11)*
- [ ] Deploy Monolith stack to `us-east-1` via CloudFormation (`LabRole`).
- [ ] Deploy Serverless stack to `us-east-1` via CloudFormation/SAM (`LabRole`).
- [ ] Execute end-to-end parity test across all 4 roles on both live AWS URLs.

### Stage 5: Benchmarking, Monitoring & Cost Analysis *(Days 12–14)*
- [ ] **M4 (40%):** Run identical **k6 load-test suite** against both deployed stacks:
  1. *Post-lunch burst test:* Concurrent `POST /surplus` + `GET /surplus` (capture p50/p95/p99 latency, error rate, Lambda cold starts vs. EC2 ASG scale-out).
  2. *Double-claim race test:* Simultaneous `POST /claim` on 1 meal batch (prove 1 HTTP 200 winner, $N-1$ HTTP 409 losers).
  3. *SLA test:* Notification latency ($< 5\text{s}$) and 1-minute expiry accuracy.
- [ ] **M2 (40%):** Capture CloudWatch Dashboards/Alarms, CloudTrail logs, and AWS Pricing Calculator / actual Learner Lab cost breakdown.

### Stage 6: Final Submission & Defense Prep *(Days 15–18 — Due 8 Jan 2027)*
- [ ] Compile **Final Report** (`G19_Task_2_Report.docx` / PDF per guideline naming) with architecture, deployment, k6 benchmarks, cost analysis, and APA 7th references.
- [ ] Record **Video Demonstration** covering both live AWS deployments, race-condition proof, expiry proof, and monitoring dashboards.
- [ ] Package **Final System ZIP** (source code + CloudFormation/SAM templates + k6 scripts, stripped of all AWS credentials).
- [ ] Complete and attach the separate **AI Declaration Form PDF**.
- [ ] Prepare 5-minute individual Q&A talking points (Task #3) covering *both* architectures.