# Architecture

CreatorPulse uses .NET 10 as the primary application with clean architecture boundaries: Domain, Application, Infrastructure and API. Angular provides the SaaS dashboard. FastAPI hosts bounded AI workflows and RAG retrieval. SQLite is the local store and migrations preserve a future PostgreSQL-compatible model.

## Data flow

Angular → ASP.NET API → provider adapters/repositories → SQLite; ASP.NET API → internal AI service → Gemini or deterministic mock provider.

## Isolation

Every social account belongs to an application user and every repository query must include both user and account ownership constraints. Social credentials are never returned through API DTOs.

## Live integrations

Instagram and YouTube integrations remain disabled until credentials and API verification are supplied. Demo mode must never silently switch to simulated data in live mode.
