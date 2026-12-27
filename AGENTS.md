# AGENTS.md - Application Service Guidelines

## Architecture - Clean Api / Core / Infrastructure

```
src/App.Api              Web API (Program.cs, Endpoints, DevAuthMiddleware, /health)
src/App.Core             Domain (Application, StatusHistory, ApplicationStatus, DTOs)
src/App.Infrastructure   Data (AppDbContext, Migrations) + LocalCvStorageService
tests/App.Tests          xUnit integration & unit tests
AppService.sln           mise run build/test
```

Dependency: `Api -> Infrastructure -> Core -> SharedKernel` (`PackageReference JobPlatform.SharedKernel 0.5.0` via the GitHub Packages feed in `nuget.config`).

## SRS Mapping (APP-01)
- `POST /api/applications` - Candidate applies with CV upload (multipart/form-data: job_id, cover_letter, cv_file). Prevents duplicate application per (job_id, applicant_id) -> 409 Conflict. A CV refused for its type, size or content -> 400 with `errorCode` `INVALID_CV_FILE`.
- `GET /api/applications/me` - Candidate views their application history (paginated, filterable by status).
- `GET /api/applications/status-flow` - System-wide status flow state machine metadata and transition map.
- `GET /api/applications/{id}` - View application details, complete status transition audit history, and next allowed transitions.
- `GET /api/applications/{id}/history` - Candidate/Recruiter views chronological status transition audit trail.
- `GET /api/applications/{id}/allowed-transitions` - Query valid next status transitions for a specific application.
- `GET /api/applications/job/{jobId}` - Recruiter views applications submitted for their job.
- `PUT /api/applications/{id}/status` - Recruiter updates application status following the status flow state machine (`pending -> reviewed -> shortlisted -> accepted`, with `rejected` at any non-terminal stage, terminal states: `accepted`, `rejected`, `cancelled`), optionally updating recruiter notes, and appends to status_history.
- `cancelled` is set only by the system: `JobEventsConsumer` reads job-svc's `job-events` (group `KAFKA_GROUP_APP_JOBS`, default `app-svc-jobs`) and, on `job.deleted` for a job deleted for good (not an admin takedown, which can be restored), cancels its pending, reviewed and shortlisted applications, calls off their upcoming interviews and emails the candidate through `application.status_changed`. Deletions older than 24 hours cancel without email.
- `GET /api/applications/cv/{fileName}` - Secure file download/streaming for CV files. Always `Cache-Control: private, no-store`: the URL ends in a file extension that Cloudflare caches by default.
- `GET /health` - Service healthcheck returning `{"status":"ok","service":"application"}`.
- `GET /health/ready` - database (503 when unreachable) and, when `KAFKA_BOOTSTRAP_SERVERS` is set, Kafka (degraded).

## Database (app_db)
- Database schema: `applications`, `status_history`, `outbox_events`, `scoring_jobs`, `email_templates`, `interviews`
- Schema migration is a separate deploy step: `dotnet App.Api.dll migrate` (`Bootstrap/MigrateCommand.cs`, compose service `app-migrate`). The web host never migrates on startup.
- Unique index: `IX_applications_job_applicant_unique` on `(JobId, ApplicantId)`
- Job snapshot: applying copies job-svc's `title`, `companyName` and `location` (internal job lookup) into `applications."JobTitle"`, `"CompanyName"`, `"JobLocation"` (migration `AddApplicationJobSnapshot`). Returned as `jobTitle`, `companyName`, `location` on `GET /api/applications/me` and `GET /api/applications/{id}`, so the candidate's list names the job without a lookup per row and after the job is taken down. Not updated when the recruiter edits the job. Rows from before the migration: run `dotnet App.Api.dll backfill-job-snapshots` once after `migrate`, with the web host's environment (`Bootstrap/BackfillJobSnapshotsCommand.cs`; re-runnable, exit 1 if job-svc could not answer for some jobs). Jobs hard-deleted from job-svc stay null.
- Port: `5004` (gateway upstream `http://localhost:5004`)
- Env vars: `APP_INTERNAL_TOKEN_FOR_JOB`, `APP_INTERNAL_TOKEN_FOR_AUTH`, `JOB_INTERNAL_TOKEN_FOR_APP` (per-caller internal tokens), `DATABASE_URL_APP`, `APP_PORT`, `APP_CV_STORAGE_PATH`, `AI_SERVICE_URL` and `AI_SCORING_SERVICE_TOKEN` (automatic CV scoring; the worker stays disabled until both are set; Production refuses a token shorter than 32 characters)

## CV storage
- CVs are files on a local disk: `LocalCvStorageService` writes under `APP_CV_STORAGE_PATH` (compose mounts the named volume `cv_data` at `/data/cv`), and the scoring worker reads them back from the same place.
- So app-svc must run as **one replica**. A second replica gets its own empty volume (or would need a shared one), and CV downloads and scoring fail with 404 for files the other replica stored.
- Losing the volume (disk or host failure) loses every CV: there is no backup yet. Scaling out needs object storage behind `IFileStorageService` first (the `R2_*` variables in infra are not read by any service).

## Automatic CV scoring
- Applying creates one `scoring_jobs` row (Pending) in the same SaveChanges as the application. Nothing else triggers scoring.
- `ResumeScoringWorkerService` claims due rows with `FOR UPDATE SKIP LOCKED` under a 10-minute lease, reads the CV through `IFileStorageService`, and calls ai-svc `POST /api/ai/score-resume` (`cv_file`, `job_id`) with `Authorization: Bearer <AI_SCORING_SERVICE_TOKEN>`, a per-caller token that ai-svc accepts on that route only. The token is read from configuration; no JWT is minted. ai-svc fetches the job description itself.
- Counted failures back off (30 s, doubling, capped at 15 min); after 8 the row is Failed and logged at Error with its id. Rate limit or busy responses are not counted.
- Recruiters see `score` and `scoreStatus` (pending, done, failed) on the job list and the detail. Applicants never see either. Applications created before scoring have no row: `scoreStatus` is null.
- The whole ai-svc response (band, component breakdown, matched/missing skills, suggestions) is stored in `scoring_jobs."ScoreDetail"` and returned by `GET /api/applications/{id}` as `scoreDetail` for recruiters/admins. It is the report the deleted trial-scoring screen used to show; the web renders it on the application page and drops the improvement advice. A row scored before this column existed has no detail; the score still shows.

## Engagement: templates, email and interviews

- `email_templates` (per recruiter: name, subject, body; private to the author) and `interviews`
  (application/job/company snapshot, candidate and recruiter identity, UTC start, duration, mode,
  location, notes, status, stable calendar UID) are owned by app-svc. Migration:
  `AddInterviewsAndEmailTemplates`.
- `interviews."Sequence"` is the RFC 5545 SEQUENCE: 0 on the invite, +1 for each new time and for the
  cancellation, on the same UID. `PUT /api/interviews/{id}` with the same time and `sendUpdate` re-sends
  the invite without raising it (the recruiter's "Gửi lại"; notif-svc de-duplicates per interview and SEQUENCE, so this only recovers a send that did not reach it); a new time is mailed as "Thay đổi lịch phỏng vấn".
  `InviteSentAtUtc` / `InviteFailedAtUtc` record the latest invite or update; the DTO exposes `inviteSentAt`
  and `inviteFailed`. Rows from before migration `AddInterviewInviteState` have neither.
- Applications now snapshot `ApplicantName` / `ApplicantEmail` from the verified token at submission.
  The gateway forwards `X-User-Email` / `X-User-Name` (percent-encoded) to dev-auth services; production
  reads the JWT `email` and `full_name` claims. Older rows are backfilled by the demo seed.
- `GET/POST /api/email-templates`, `PUT/DELETE /api/email-templates/{id}` — recruiter only, own rows.
- `POST /api/applications/{id}/email` — subject/body (`{{candidate_name}}`, `{{job_title}}`,
  `{{recruiter_name}}` resolved server-side), delivered through notif-svc's
  `POST /api/internal/email`. A delivery failure returns 502 and sends nothing. 429 after 60 sent emails per
  company (per user without one) per hour; failed sends and retries under an `Idempotency-Key` that already
  went out are not counted (`EmailQuota`, in memory).
- `GET/POST /api/interviews`, `GET/PUT /api/interviews/{id}`, `POST /api/interviews/{id}/cancel`,
  `GET /api/interviews/{id}/ics` — recruiters schedule/reschedule/cancel for jobs their company owns;
  participants (candidate, recruiter, admin) read and download. Candidates get empty `recruiterId` /
  `recruiterEmail`, a null `inviteSentAt` and `inviteFailed=false`, and other users' `changedBy` in their
  application history is the zero GUID. The `.ics` is built in app-svc
  (`IcsBuilder`, RFC 5545, UTC, folded at 75 octets) and mailed as a `text/calendar` attachment.
  Invites are best-effort: the interview is saved first, and the response carries `inviteSent`.
- Interviews follow the application: `POST /api/interviews` answers 409 `APPLICATION_NOT_INTERVIEWABLE`
  unless the application is pending, reviewed or shortlisted, and 409 `INTERVIEW_ALREADY_SCHEDULED` when
  it would overlap another scheduled interview of the same application (`PUT` answers the same on a new
  time); several rounds can be booked ahead. A location over 300 or notes over 2000 characters are
  refused with 400, never cut. Setting an application to
  `rejected` cancels its upcoming interviews and mails the cancellation .ics; the status response carries
  `cancelled_interviews`. `InterviewDto.updatedAt` moves on every change, cancellation included.
- Configuration: `NOTIF_SERVICE_URL`, `NOTIF_INTERNAL_TOKEN` (shared with notif-svc). Missing values
  disable sending; interviews still save.
