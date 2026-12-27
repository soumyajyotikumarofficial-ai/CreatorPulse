# CreatorPulse AI

Read-only, local creator analytics for Instagram professional accounts and YouTube. ASP.NET Core Identity handles registration and login. Provider consent is separate. Angular displays account-specific content and metrics. Missing values remain unavailable.

## Windows quick start

Preserve your .env or copy .env.example for a new installation. Follow [configuration and verification](docs/API_SETUP.md) before connecting accounts.

    ./scripts/setup.ps1 -SkipStart
    ./scripts/start-local.ps1

Open http://localhost:4200. The labeled demo workspace is isolated from live connections. For current limits see [project status](docs/PROJECT_STATUS.md).
