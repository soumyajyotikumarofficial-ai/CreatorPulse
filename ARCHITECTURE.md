# CreatorPulse architecture

## Identity and access

Angular uses a same-origin API proxy. ASP.NET Core Identity authenticates native workspaces with cookies and antiforgery checks. Application login has no social OAuth dependency. Only an independently authorized provider connection can populate a personal workspace. The demo account is read-only for social connections. Each browser API resolves the signed-in owner, including access to evidence, reports and watchlists. SQLite enforces the live account limits under concurrent writes.

## Provider reads

ASP.NET handles OAuth, channel selection and encrypted social grants. Provider-specific readers normalize content, counters, sampled comments and insights before storage. The public YouTube watchlist uses a separate restricted API key and stores public observations only. Unavailable metrics stay nullable. No content-publishing endpoint is implemented.

## Scheduled work

DailySync is a .NET BackgroundService. A minute tick checks eligibility against local time and the configured daily window. It reads SQLite locally. Only due accounts call social providers. AccountSync records attempts in SynchronizationHistory, checks in-process concurrency and claims a persisted SQLite lease. Independent processing lets other accounts continue after a failure. A successful transaction stores provider facts, snapshots and a pending BriefingJobs record. Workflow requests claim that job independently. The claim expires after 15 minutes if the process stops. Transient failures have delays of 5, 10 and 20 minutes. New data starts a new report job. Completed reports are reused until superseded.

## Analysis boundary

EvidenceStore scopes input to an authorized connected account. The local Python service checks an internal header and validates structured results. LangGraph prepares the available measurements, reviews comments, watchlist titles, local subject terms, creator notes and prior recommendation titles, then assembles experiments and evidence. The Windows launcher warms the graph before it reports ready. Gemini receives a constant creative prompt and no creator data. The API provides only validated, selected analysis fields to Angular.

## Persistence

SQLite migrations add account and credential tables, identity, OAuth nonce consumption, local reports, public watchlists, observation history, vector metadata, content freshness and job state. Foreign keys delete dependencies when a connection is removed. The local Windows profile or Docker data volume must keep its Data Protection keys. Do not share this development instance publicly. See [operating limits](docs/API_SETUP.md).
