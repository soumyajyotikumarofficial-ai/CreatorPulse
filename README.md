# CreatorPulse AI

CreatorPulse AI is a local-first personal social media intelligence application for Instagram and YouTube creators.

## Quick start

### Docker
Copy `.env.example` to `.env` first. The checked-in example explicitly selects
the deterministic `demo` AI provider; set `AI_PROVIDER=gemini` and provide
`Gemini__ApiKey` only when you intend to use the live Gemini provider.

```bash
docker compose up --build
```

Frontend: http://localhost:4200  
Backend: http://localhost:5078  
AI service: http://localhost:8000  

### Development
- Frontend requires Node `^22.22.3 || ^24.15.0 || >=26.0.0` (Angular 22 supported versions).
- Backend: `dotnet run --project backend/src/CreatorPulse.API`
- Frontend: `cd frontend/creatorpulse-web && npm ci && npm start`
- AI demo: set `AI_PROVIDER=demo`, then run `cd ai-service && python -m pip install -r requirements.txt && python -m uvicorn app.main:app --reload --port 8000`
- AI live: set `AI_PROVIDER=gemini` and `GEMINI_API_KEY` before starting the AI service. Missing or invalid provider configuration returns an error; the service never silently falls back to demo output.

### Windows setup
Run `.\scripts\setup.ps1 -SkipStart` to verify tools and restore dependencies.
The script requires .NET SDK 10, a supported Angular 22 Node release
(`^22.22.3 || ^24.15.0 || >=26.0.0`), npm, and Python. It does not print
credentials or secret values.

Use the standardized environment variables:

- `Authentication__Google__ClientId`
- `Authentication__Google__ClientSecret`
- `Frontend__Origin`
- `Meta__AppId`
- `Meta__AppSecret`
- `Meta__InstagramRedirectUri`
- `YouTube__RedirectUri`
- `Gemini__ApiKey`
- `GEMINI_MODEL`
- `AI_SERVICE_AUTH_TOKEN`

Google sign-in callback: `http://localhost:5078/signin-google`.
Instagram callback: `http://localhost:5078/api/providers/instagram/callback`.
YouTube callback: `http://localhost:5078/api/providers/youtube/callback`.
Use HTTPS for deployed applications. Configure the exact redirect URIs in the
provider consoles. Ordinary CreatorPulse Google sign-in does not request
YouTube scopes; YouTube authorization is a separate provider connection.
Sign in to one CreatorPulse workspace, then use **Connected Accounts → Connect
YouTube with Google**. Google prompts you to choose the Google account for that
connection; CreatorPulse discovers all channels available to that Google
account. Repeat to add channels managed by other Google accounts. Live
subscriber counts and channel images are retrieved from YouTube, and expired
access tokens are refreshed automatically. YouTube video/content analytics and
Instagram live data are not yet available. The OAuth flow uses Google's
consent screen; do not share Google passwords with CreatorPulse or enter them
in the app.

To use Gemini locally on Windows, run `.\scripts\start-gemini.ps1` from the
repository root. Paste your Gemini API key only into the hidden PowerShell
prompt shown by the script; it passes the key to the local AI service as
`GEMINI_API_KEY` and does not save it in the repository. Alternatively, set
`AI_PROVIDER=gemini` and `GEMINI_API_KEY` in the environment of the AI-service
process before starting it. Never paste the key into chat, source files, or a
committed `.env` file.

The local Development experience requires no external credentials: use
**Continue with demo workspace** on the sign-in page. ASP.NET Core Identity
provides CreatorPulse sign-in and API account ownership is scoped to the
authenticated user. Google sign-in and YouTube channel connections are
available only when OAuth client credentials are configured. The shared demo
workspace remains simulated, visibly labeled, and cannot connect live social
accounts. See [PROJECT_STATUS.md](docs/PROJECT_STATUS.md) for current scope and
verified results.
