# Local setup and verification

Use the repository root. Preserve any existing .env. On a new installation copy .env.example to .env. The Windows launcher reads simple KEY=value lines and gives each process its own configuration. Never place provider credentials in Angular. Ignore obsolete Authentication__Google and Gemini__ApiKey variables.

## Start

Install .NET 10, Node 24.22.3 and Python with pip. From PowerShell run:

    ./scripts/setup.ps1 -SkipStart
    ./scripts/start-local.ps1

On later runs use just the second command. API startup applies EF migrations. Back up the existing SQLite file first while the API is stopped. The relative ConnectionStrings__DefaultConnection=Data Source=creatorpulse.db resolves in backend/src/CreatorPulse.API. Use an absolute path to reuse a database located elsewhere. Preserve the original Windows user profile and Data Protection key ring to decrypt prior credentials.

Open http://localhost:4200 and check http://localhost:5078/health and http://localhost:8000/health. Use localhost throughout the browser flow. The local launcher overrides AI_SERVICE_URL to http://localhost:8000 and generates an ephemeral shared AI_SERVICE_AUTH_TOKEN when blank or a placeholder. For Compose set a strong, unique random AI_SERVICE_AUTH_TOKEN, then run docker compose up --build. Compose keeps FastAPI internal and persists the database and key ring in backend-data.

Register with your name, email and matching passwords. Google application sign-in is disabled. Existing external-only users must retain their original row and GUID. For recovery, the local operator must independently verify the original owner and their internal GUID. Stop the API first. In backend/src/CreatorPulse.API run the following in an interactive console under the same Windows account with the same ConnectionStrings__DefaultConnection. Replace USER_GUID with the verified GUID. This command does not read the root .env automatically.

    dotnet run --no-launch-profile -- --recover-user USER_GUID

The operator must retype the GUID. The owner enters a new password twice with echo disabled. Recovery refuses demo accounts, existing password accounts and users without an external Google login. It does not send mail, reveal reset tokens, or combine accounts.

## YouTube

Enable YouTube Data API v3 and YouTube Analytics API. Configure OAuth consent, add your test Google account in testing mode, create a web OAuth client and register exactly:

    http://localhost:5078/api/providers/youtube/callback

Set YouTube__ClientId, YouTube__ClientSecret and YouTube__RedirectUri accordingly. YouTube__ApiKey is required only for public watchlist lookup. Restrict it to the Data API. Frontend__Origin must be http://localhost:4200. Do not substitute 127.0.0.1. Restart after editing. In Connected Accounts choose YouTube, select a Google account and grant read access. The callback discovers channels under that grant. When the grant returns multiple channels select one in the app within five minutes. The protected grant expires on server restart. Reconnect for new scopes. Account activity shows available watch minutes and country views for the last 28 complete UTC dates. API processing lag can shorten coverage. Missing reports remain unavailable.

## Instagram

Configure Instagram API with Instagram Login for a Business or Creator account. Personal accounts need conversion. Add the professional account as a tester and accept its invitation. Configure Meta__AppId and Meta__AppSecret with Instagram product credentials. Set Meta__InstagramRedirectUri to the exact registered value:

    http://localhost:5078/api/providers/instagram/callback

If the dashboard rejects HTTP localhost, use an approved HTTPS development origin and align the browser, secure session cookie and backend callback on the same host before testing. Production access for users outside app roles may require advanced access, business verification and app review. Connect in Connected Accounts. Basic access is the default. Optional local configuration:

    Meta__Insights=true
    Sync__Comments=true

Enable only after confirming eligibility for the additional permissions, storage and processing. Reconnect to change scopes. Insights requests instagram_business_manage_insights. Comment sampling requests instagram_business_manage_comments, which bundles broader moderation capabilities. CreatorPulse only reads comments. No publishing, messaging or comment mutation endpoints exist. If permission confirmation is absent, the adapter falls back to basic access. Sampled text and per-account pseudonymous participation identifiers remain local. Up to 50 comments per item are read on each of the latest five items. The English keyword estimates can misread sarcasm and other languages. A repeated text pattern is not proof of automation. Instagram competitor lookup and individual viewer tracking are unavailable.

## Local account memory

On a personal connected account enter creator-authored notes only. Each note is embedded at creation. Up to 50 notes per account are stored in SQLite for 90 days. The API authorizes the account before sending a bounded set to internal Python. The default local concept vocabulary and hashed word vectors require no model downloads. To use neural retrieval set LOCAL_EMBEDDING_MODEL to an existing trusted sentence-transformers model directory before creating notes. The Python service uses offline CPU inference and a fresh FAISS index scoped to each request. Models are not downloaded automatically. After switching encoders, delete and re-add previous notes to re-embed them. Removing a note also clears cached reports for its account. Social API data is not indexed.

## Retention and removal

The daily cleanup keeps seven calendar days of account observations and reports, up to 28 days of performance snapshots and unrefreshed content, and 90 days of run history. Live accounts whose last successful refresh is more than 28 days old are removed at cleanup with their local data. Back up your database before upgrades. Disconnect deletes local account records and dependent notes, content, credentials and observations. Revoke Google access is a separate explicit choice because other channels sharing that authorization can be affected. Use Manage Instagram grants for provider-side removal. Stopping all services also pauses local deletion jobs.

## Verify daily work

Set Sync__Zone=Asia/Kolkata and Sync__Time=07:00 or choose a local time a few minutes ahead. Keep the API running. New connections become eligible on the next minute tick. Normal work catches up on restart. Check last sync on Connected Accounts and inspect SQLite locally:

    SELECT SocialAccountId, StartedAtUtc, CompletedAtUtc, Status, Error FROM SynchronizationHistory ORDER BY StartedAtUtc DESC LIMIT 10;
    SELECT AccountId, Day FROM DailyReports;

Manual attempts have a 15-minute cooldown. Automatic attempts are limited to three per scheduled window. Run one API instance. Select a channel, verify Latest Five against the source and add a public @handle. Watchlist__Limit defaults to 5 per channel. Check that another account has a separate list. Disconnect removes stored account data. Also revoke the grant in the provider security settings.

## Gemini verification

Use only a dedicated CreatorPulse GEMINI_API_KEY. Set GEMINI_MODEL to an available model from your project and AI_PROVIDER=gemini. Confirm free-tier eligibility and quota yourself before invoking. Restart, use the labeled demo workspace, select one seeded account with measured engagement and run AI Studio. Verify the returned provider is gemini and inspect the evidence against the sample. A successful health response is insufficient. For a live workspace the expected provider is gemini-template + local-langgraph. Only a fixed creative writing prompt is submitted. Item titles, performance evidence and creator notes are combined locally. If Gemini fails or quota is exhausted, the daily workflow keeps local findings and labels the limitation. The template is exploratory. No account is assigned a permanent niche. To disable external generation restore AI_PROVIDER=demo. No automatic billing setup is performed.

## Regression checks

With the local dependencies installed, run these commands from the root:

    dotnet test backend/CreatorPulse.slnx
    npm.cmd --prefix frontend/creatorpulse-web run build
    npm.cmd --prefix frontend/creatorpulse-web test
    Push-Location ai-service
    python -m pytest -q -p no:cacheprovider
    Pop-Location
    ./scripts/test-browser.ps1

The browser script expects Google Chrome installed and uses headless Playwright. It starts isolated services on ports 18000, 15078 and 14200 using smoke-local.db, an ephemeral internal token and demo mode. It starts the browser suite only after verifying all health checks and a real request through the dev proxy and local workflow. No social credentials or Gemini key are needed. Browser requests to external hosts are blocked. Results include a mocked competitor view. No consent screen is automated.
