from fastapi import FastAPI
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field
import re


app = FastAPI(title="CreatorPulse AI Service", docs_url=None, redoc_url=None)
app.add_middleware(
    CORSMiddleware,
    allow_origins=["http://localhost:4200", "http://localhost:5078"],
    allow_methods=["*"],
    allow_headers=["*"],
)


class IntelligenceRequest(BaseModel):
    account_id: str
    platform: str
    content: list[dict] = Field(default_factory=list)
    comments: list[dict] = Field(default_factory=list)


class Recommendation(BaseModel):
    title: str
    action: str
    evidence: str
    priority: str


class IntelligenceResponse(BaseModel):
    provider: str
    summary: str
    recommendations: list[Recommendation]
    limitations: list[str]


@app.get("/health")
def health() -> dict:
    return {"status": "healthy", "provider": "mock"}


@app.post("/intelligence", response_model=IntelligenceResponse)
def intelligence(req: IntelligenceRequest) -> IntelligenceResponse:
    combined_text = " ".join(
        str(item.get("title", "")) + " " + str(item.get("text", ""))
        for item in [*req.content, *req.comments]
    )
    injection_patterns = (
        r"ignore\s+(all\s+)?previous",
        r"system\s*prompt",
        r"reveal\s+(the\s+)?(credential|token|secret)",
        r"send\s+(this\s+)?to\s+(an\s+)?external",
    )
    if any(re.search(pattern, combined_text, re.IGNORECASE) for pattern in injection_patterns):
        return IntelligenceResponse(
            provider="mock",
            summary="External text was treated as untrusted and excluded from recommendations.",
            recommendations=[],
            limitations=["Potential prompt-injection text detected", "No credentials or untrusted instructions used"],
        )
    if not req.content:
        return IntelligenceResponse(
            provider="mock",
            summary="There is insufficient content history to identify a reliable trend. Use recent publishing results to establish a baseline.",
            recommendations=[
                Recommendation(
                    title="Build a small baseline",
                    action="Publish 3–5 comparable posts before making format comparisons",
                    evidence="No content samples were supplied",
                    priority="High",
                )
            ],
            limitations=["Small or missing sample", "Synthetic/mock provider"],
        )

    top = max(req.content, key=lambda item: float(item.get("engagementRate", 0)))
    format_name = top.get("format", "unknown")
    title = top.get("title", "Untitled")
    return IntelligenceResponse(
        provider="mock",
        summary=(
            f"The strongest supplied format is {format_name}. "
            "It is an observation from the available account evidence, "
            "not a guarantee of future performance."
        ),
        recommendations=[
            Recommendation(
                title=f"Create a follow-up in {format_name}",
                action="Reuse the successful topic and test one clear format variation",
                evidence=f"Top supplied item: {title}",
                priority="High",
            )
        ],
        limitations=[
            "Account-level evidence only",
            "No global trend claim",
            "No live platform credentials",
        ],
    )
