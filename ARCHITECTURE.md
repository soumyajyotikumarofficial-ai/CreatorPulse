# Architecture

CreatorPulse uses .NET 10 as the primary application with clean architecture boundaries: Domain, Application, Infrastructure and API. Angular provides the SaaS dashboard. FastAPI hosts bounded AI workflows and RAG retrieval. SQLite is the local store and migrations preserve a future PostgreSQL-compatible model.

## Data flow

Angular → ASP.NET API → provider adapters/repositories → SQLite; ASP.NET API → internal AI service → Gemini or deterministic mock provider.

## Isolation

Every social account belongs to an application user and every repository query must include both user and account ownership constraints. Social credentials are never returned through API DTOs.

## Live integrations

Instagram and YouTube use server-side OAuth callback endpoints with protected
state and Data Protection-encrypted credential storage. Provider credentials
are never returned to Angular or Python. Live mode requires provider
credentials and authorization; demo accounts remain clearly labeled and cannot
be synchronized as live accounts.

The Python service has an internal-authenticated deterministic LangGraph
workflow and can serve Gemini-backed `/intelligence` analysis. All AI output
must contain evidence and limitations. Account isolation is enforced in the
.NET API before provider or AI data is selected.
