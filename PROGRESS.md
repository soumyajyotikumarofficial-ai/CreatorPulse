# Local verification on 28 December 2026

The .NET solution restored and built without warnings or errors. Two unit and 19 integration tests passed, including isolated SQLite migration, provider fixtures and report retries. Angular dependency installation, production compilation and four unit tests passed. Python dependencies installed and 17 tests passed with compatibility and deprecation warnings on Python 3.14.

The compiled Angular origin served the application and accepted a demo session. ASP.NET successfully called the internal FastAPI workflow and returned a deterministic LangGraph result.

Provider tests use fixtures. Personal OAuth, real provider metrics, approved Instagram permissions and Gemini generation remain unverified. See [project status](docs/PROJECT_STATUS.md) for coverage and [setup](docs/API_SETUP.md) for configuration and demonstration commands.

The production rebuild after the logout fix was 443.24 kB. All four Angular unit tests and all four Firefox Playwright scenarios passed on the rebuilt client. The scenarios cover registration, account isolation, logout and login, the demo account workflow including AI Studio, mobile navigation and a mocked public leaderboard. Six captures are in the ignored artifacts/studio directory. Chromium launch timed out on this machine. The default test browser is Firefox.

The compiled launcher returned HTTP 200 on ports 4200, 5078 and 8000. The normal SQLite migration history contains all five migrations through 20261228100000_BriefingJobs.
