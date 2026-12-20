# Coding Instructions

- Preserve clean architecture dependency direction.
- Never put credentials or tokens in domain records, logs or API responses.
- Every social provider response must be normalized through an adapter.
- All platform metrics without live API values must be marked unavailable.
- AI outputs require Pydantic or C# validation and supporting evidence.
- UI demo data must remain visibly labeled.
- Keep the ASP.NET API the orchestration layer; Python remains an internal specialist service.
