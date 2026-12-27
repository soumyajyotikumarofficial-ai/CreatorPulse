# Current local build

Native registration and recovery for existing Google-only identities, OAuth channel selection, encrypted credential refresh, bounded content sync, optional insights and comment sampling, account dashboards, public YouTube comparisons and local daily briefs are implemented. The user controls all connections. Nothing is posted automatically.

The API owns authorization and orchestration. The Python service handles local analysis, retrieval and optional Gemini templates. Daily summaries use recent observations and include evidence or an exploratory label. Notes stay account-specific. Configure and verify using [API setup](API_SETUP.md).

## Boundaries

- No authorized provider or Gemini request has been verified with personal credentials.
- At most 150 eligible media items are requested per refresh. The historical standout covers stored measurements only. The newest five items receive optional detailed sampling. No assertion is made about all-time rank, Shorts classification, individual views or platform-wide trends.
- YouTube comparisons show public channel and latest upload fields. Instagram competitor discovery, returning viewers, unsupported demographic breakdowns and restricted metrics remain unavailable.
- The first local installation is intended for a single API instance. Keep it running for scheduled jobs. The API applies missed-window recovery and persists attempts. The channel-selection cache is process-local.
- Use a trusted local machine. SQLite holds local notes and eligible comment samples. Limit database and key-ring access to the local user. Verify provider permissions and data retention before enabling optional collection.
- See [progress](../PROGRESS.md) for the verification record.

## Historical notes from earlier revisions

# CreatorPulse AI - Project Status

Last verified: 2026-12-24.

## Current state

The application uses an Angular frontend, ASP.NET Core API, SQLite
persistence, and Python AI service. The API is the orchestration layer; Python
remains an internal specialist service. At the last local runtime verification,
the development services were available at:

- Frontend: [http://localhost:4200](http://localhost:4200)
- Backend: [http://localhost:5078](http://localhost:5078)
- Python AI service: [http://localhost:8000](http://localhost:8000)

The working local experience uses explicitly labeled demo data and the
deterministic `AI_PROVIDER=demo` provider. It does not represent live social
platform data or live AI.

## Verified runtime behavior

- Frontend returns HTTP 200 and renders the CreatorPulse Studio sign-in page.
- The development-only **Continue with demo workspace** flow signs in using
  the ASP.NET Identity cookie and opens the dashboard.
- `/health` returns `Healthy` from the backend; the Python health endpoint
  reports the `demo` provider.
- Authenticated API reads return the seeded demo workspace and its four
  accounts. API ownership is derived from the signed-in user principal.
- The overview renders API-provided account totals, published-content reach,
  engagement, metric-history points, recent content, and demo analysis.
- Selecting an individual Instagram account renders the account-specific
  dashboard and its Instagram follower metric/content. Selecting a YouTube
  account renders its subscriber metric/content; reach with no measurements
  is displayed as unavailable.
- A cookie-authenticated POST to
  `/api/accounts/{id}/intelligence` was verified through the .NET API into
  the running Python demo service. It returned schema-valid deterministic
  output with evidence from supplied account content.
- Browser/API calls that mutate state use antiforgery validation. A fresh
  antiforgery token is required after authentication.

## Implemented

- Google OAuth configuration is standardized as
  `Authentication__Google__ClientId` / `Authentication__Google__ClientSecret`.
  Existing local accounts are no longer linked by matching email alone.
- Angular uses same-origin `/api` requests with a development reverse proxy.
- Instagram and YouTube provider OAuth/callback, credential storage,
  owner-scoped disconnection and live synchronization endpoints exist and are
  explicitly gated by external configuration. YouTube OAuth discovers all
  channel pages for each selected Google account and supports repeated Google
  account connections into one CreatorPulse workspace. It reads live channel
  subscriber counts and thumbnails and refreshes expired access tokens.
- The Python service exposes a bounded LangGraph workflow and internal-token
  authentication; the Angular AI Manager invokes the authenticated .NET
  intelligence route.

### API, authentication, and persistence

- ASP.NET Core Identity registration/login, logout, current-user lookup,
  cookie authentication, lockout/password policy, and antiforgery validation.
- Google OAuth wiring is conditional on both client credentials being
  configured. It has not been exercised with real OAuth credentials.
- A development-only demo login is enabled by local Development configuration.
- Fallback authorization protects application data routes. Route handlers
  derive the owner ID from the authenticated principal; repository reads
  filter by owner.
- EF Core SQLite migrations, Identity persistence, repository-backed reads,
  persistent demo seeding, and repair of legacy demo-user Identity fields.
- Cross-user isolation and authentication behavior have integration tests.
- API enum values serialize as strings. Date-range, platform, account, and
  complete platform-content filters are implemented.
- Account-specific dashboards, API metric history, evidence-based daily
  reports, and content detail endpoints are available.
- Missing platform metrics remain null/unavailable rather than fabricated.

### Frontend

- Angular 22.3.x Studio sign-in/register experience and authenticated shell.
- API-driven overview and individual Instagram/YouTube account views.
- Account and date-range selection, content navigation/detail, and current API
  metric history.
- Loading, empty, retry/error, and unavailable-metric states.
- The dashboard marks demo totals/content and deterministic demo analysis as
  such; it does not claim that they are live insights.

### Python AI service

- Pydantic-validated request/response models and evidence-bearing
  recommendations.
- Explicit provider selection (`demo` or `gemini`); invalid/missing provider
  configuration does not silently fall back.
- Null, malformed, boolean, and non-finite metric values are treated as
  unavailable.
- Deterministic demo provider is running and was exercised through the .NET
  API. Gemini behavior has mocked-client coverage only; no live Gemini
  request was made.

## Validation results

| Area | Result |
| --- | --- |
| Stable .NET SDK | 10.0.405 |
| .NET solution build | Passed; 0 warnings / 0 errors |
| .NET unit tests | Passed: 2 |
| .NET integration tests | Passed: 14 |
| NuGet vulnerability scan | No vulnerable packages reported |
| Angular production build | Passed with Node 24.22.3 |
| Angular tests | Passed: 3 using the serial Vitest configuration |
| Python tests | Passed: 9 |
| `npm audit` | 0 advisories |
| `npm ci` | Passed with Node 24.22.3 |
| Local API, AI, and frontend | All three started and responded over HTTP |
| Authenticated browser demo | Sign-in, overview, and individual Instagram dashboard verified |
| .NET-to-Python API call | Passed with explicit demo provider |
| Docker Compose configuration | Previously passed with `AI_PROVIDER=demo` |
| Docker runtime | Not verified in this run |
| Live Gemini / Google / social providers | Not verified; credentials were not requested |

Angular 22 requires Node `^22.22.3 || ^24.15.0 || >=26.0.0`. The machine-wide
Node runtime is 24.22.3. Frontend tests use a repository Vitest configuration
with one worker to avoid intermittent fork-worker startup failures. The local
Development API uses the Windows profile and DPAPI-protected Data Protection keys.

## Outstanding requirements and risks

### Identity, provider security, and deployment

- Local email/password registration does not require email confirmation.
- Google and YouTube OAuth require configured client credentials and still
  need end-to-end validation against the Google consent screen.
- YouTube video/content metrics and synchronization are not implemented;
  simulated data remains visibly labeled. Instagram live OAuth/data still
  needs provider validation.
- Social-provider tokens are encrypted with Data Protection. Production key
  ring persistence and deployment secret/key management still need
  configuration. Local Windows Development uses the local profile.

### AI intelligence

- Gemini has mocked-client validation only; the running AI provider is
  deterministic demo mode.
- LangGraph workflows and account-isolated vector/RAG retrieval are not
  implemented.
- Sentiment, topic, and audience-demand analysis from actual supplied comments
  is not implemented. Reports intentionally omit unsupported claims.
- Broader unified reports based on real provider data remain outstanding.

### Data scale and quality

- SQLite date filtering and ordering currently occur in application memory
  after selecting the relevant account/platform rows. This works for the
  current small demo dataset but is not intended for large histories.
- All seeded social metrics/content are demonstration data. They are labeled
  in the UI and must not be described as real account measurements.

### Operations and test coverage

- Docker Compose syntax is valid, but container startup and health checks were
  not run in this verification.
- Angular coverage is currently 3 tests; broader UI, end-to-end, and CI
  coverage remain needed.
- Google OAuth and live Gemini/social integrations are unverified because no
  external credentials were supplied.

## Safe local use

1. Open [http://localhost:4200](http://localhost:4200).
2. Select **Continue with demo workspace**.
3. Use the account selector to inspect an individual account.

This flow requires no external credentials. Social authorization is separate
from CreatorPulse sign-in. YouTube live authorization requires Google OAuth
credentials; the demo workspace cannot connect live accounts. The last
verified local run used Development configuration and `AI_PROVIDER=demo`.

For development commands and provider settings, see [README.md](../README.md).
