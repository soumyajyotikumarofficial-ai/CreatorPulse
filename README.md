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

The local Development experience requires no external credentials: use
**Continue with demo workspace** on the sign-in page. ASP.NET Core Identity
provides CreatorPulse sign-in and API account ownership is scoped to the
authenticated user. Google sign-in is available only when OAuth credentials
are configured. Instagram/YouTube authorization and live provider data are
not implemented; the current social accounts and metrics are simulated and
visibly labeled. See [PROJECT_STATUS.md](docs/PROJECT_STATUS.md) for current
scope and verified results.
