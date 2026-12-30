# CreatorPulse AI

Read-only, local creator analytics for Instagram professional accounts and YouTube. ASP.NET Core Identity handles registration and login. Provider consent is separate. Angular displays account-specific content and metrics. Missing values remain unavailable.

## Windows quick start

Preserve your .env or copy .env.example for a new installation. Follow [configuration and verification](docs/API_SETUP.md) before connecting accounts.

    ./scripts/setup.ps1 -SkipStart
    ./scripts/start-local.ps1

For a faster launch from an existing build, run the following instead of the development launcher.

    dotnet build backend/CreatorPulse.slnx
    npm.cmd --prefix frontend/creatorpulse-web run build
    ./scripts/start-local.ps1 -Compiled

Open http://localhost:4200. The labeled demo workspace is isolated from live connections. For current limits see [project status](docs/PROJECT_STATUS.md).

Run `./scripts/test-browser.ps1 -Tour -Visible` for the demo and fixture walkthrough described in [API setup](docs/API_SETUP.md).

## Local verification

Run `./scripts/test-browser.ps1` for a headless browser check against the compiled app with isolated synthetic data. Screenshots are written to `artifacts/studio/`. See [progress](PROGRESS.md) for build results and [architecture](ARCHITECTURE.md) for the job and analysis boundaries.
