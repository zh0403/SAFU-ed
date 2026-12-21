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
4. **Zero-Contribution Prevention & AI Policy:**
   - Every member **must** have verifiable Git commits in **both** Monolith and Serverless codebases.
   - **Yellow-Tier AI Policy:** Keep code modular, clean, and explainable for the 5-minute individual Q&A (Task #3).

---

## 2. Team Ownership Matrix (Slide 13 Baseline)

| Member | Role | Monolith | Serverless | Key Secondary Ownership |
| :--- | :--- | :---: | :---: | :--- |
| **M1: Kee Wen Fei** | Monolith & Deployment Lead | **35%** (VPC, ALB, ASG, EC2) | 15% | **40% AWS Deployment** (CloudFormation) |
| **M2: Teh Jun Heng** | Serverless & Cost Lead | 15% | **35%** (Lambdas, Streams, SNS/SQS) | **40% Monitoring & Cost Analysis** |
| **M3: Chen Jun Voon** | Use Case & Monolith Data Lead | **35%** (RDS MySQL, Row Locks, Dispatch) | 15% | 40% Use Case Diagram |
| **M4: Khoo Zong Hao** | Serverless & Testing Lead | 15% (Shared SPA, Auth, Logging) | **35%** (API GW, Cognito, WebSocket) | **40% Testing & Evaluation** (k6) |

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

## 4. Reverse-Engineered Master Work List (Target: 8 Jan 2027)

### Stage 1: Contract Lock & Learner Lab Smoke Test *(Immediate — Days 1–2)*
- [x] Audit Task #2 and Task #3 rubric requirements from the assignment guideline (report structure, video length, naming conventions, required metrics).
- [x] Run AWS Learner Lab (`us-east-1` / `LabRole`) smoke test to verify permissions for: `rekognition:DetectLabels`, Cognito User Pools, API Gateway WebSockets, DynamoDB Streams, and EventBridge Rules. *(All 5 passed on 21 Dec 2026 — zero Task #1 deviations needed.)*
- [ ] Freeze tech stack (Python) and publish a single **Shared OpenAPI Contract** (endpoints, JSON payloads, HTTP `409 Conflict` format, JWT role claims) so the shared SPA works identically against both stacks.

### Stage 2: Core Implementation — Monolith Stack *(Days 3–7)*
- [ ] **M1 & M3:** Build monolithic backend (JWT auth + 4 role checks, surplus CRUD, S3 presigned upload + Rekognition, RDS row-lock claiming, dispatch/QR, 1-min expiry cron with DB lock, SNS alerts).
- [ ] **M4 (15%):** Integrate shared SPA frontend with Monolith endpoints, align JWT auth client, and add CloudWatch structured logging / `/health` endpoint.
- [ ] **M2 (15%):** Wire SNS tag-filtered notification helper and CloudWatch custom metrics.

### Stage 3: Core Implementation — Serverless Stack *(Days 3–8)*
- [ ] **M4 (35%):** Provision Cognito User Pool (4 role groups), API Gateway REST (Cognito authorizer) + WebSocket API (`WsConnect`/`WsDisconnect` + `Connections` table with TTL), and S3 static SPA with environment toggle (Monolith vs. Serverless URL).
- [ ] **M2 (35%):** Build `PostSurplus` (+ Rekognition), `StreamRouter`, SNS $\rightarrow$ SQS (+ DLQ) $\rightarrow$ `NotifyOrganisations` (WebSocket push + SNS email), and `ExpireSurplus` (1-min EventBridge rule).
- [ ] **M3 & M1 (15% each):** Implement `ClaimSurplus` (DynamoDB conditional write `status = AVAILABLE AND pickupDeadline > now` + reserved concurrency), `ListSurplus`, `AcceptDispatch`/`UpdateDelivery`, and CloudFormation/SAM IaC templates.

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