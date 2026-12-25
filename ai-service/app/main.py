from fastapi import FastAPI, Request
from fastapi import HTTPException
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field
from google import genai
from google.genai import types
import json
import os
import re
import math
from typing import TypedDict, Any
from langgraph.graph import StateGraph, END


app = FastAPI(title="CreatorPulse AI Service", docs_url=None, redoc_url=None)
app.add_middleware(
    CORSMiddleware,
    allow_origins=["http://localhost:4200", "http://localhost:5078"],
    allow_methods=["*"],
    allow_headers=["*"],
)


@app.middleware("http")
async def protect_internal_api(request: Request, call_next):
    required_token = os.getenv("AI_SERVICE_AUTH_TOKEN", "").strip()
    if required_token and request.url.path not in {"/health"}:
        supplied = request.headers.get("x-creatorpulse-internal-token", "")
        if supplied != required_token:
            raise HTTPException(status_code=401, detail="Internal AI access is required.")
    return await call_next(request)


class IntelligenceRequest(BaseModel):
    account_id: str
    platform: str
    content: list[dict[str, object]] = Field(default_factory=list)
    comments: list[dict[str, object]] = Field(default_factory=list)


class Recommendation(BaseModel):
    title: str = Field(min_length=1)
    action: str = Field(min_length=1)
    evidence: str = Field(min_length=1)
    priority: str = Field(min_length=1)


class IntelligenceResponse(BaseModel):
    provider: str
    summary: str
    recommendations: list[Recommendation]
    limitations: list[str]


class GeminiRecommendation(BaseModel):
    title: str = Field(min_length=1)
    action: str = Field(min_length=1)
    priority: str = Field(min_length=1)


class GeminiIntelligenceOutput(BaseModel):
    summary: str = Field(min_length=1)
    recommendations: list[GeminiRecommendation]
    limitations: list[str]


class WorkflowState(TypedDict, total=False):
    request: dict[str, Any]
    evidence: list[dict[str, Any]]
    performance: dict[str, Any]
    feedback: list[dict[str, Any]]
    recommendations: list[Recommendation]
    report: dict[str, Any]


def _retrieve_evidence(state: WorkflowState) -> WorkflowState:
    request = state["request"]
    return {**state, "evidence": request.get("content", [])}


def _analyze_performance(state: WorkflowState) -> WorkflowState:
    measured = []
    for item in state.get("evidence", []):
        value = item.get("engagementRate")
        if value is not None and not isinstance(value, bool):
            try:
                parsed = float(value)
                if math.isfinite(parsed):
                    measured.append((item, parsed))
            except (TypeError, ValueError):
                pass
    top = max(measured, key=lambda pair: pair[1]) if measured else None
    return {**state, "performance": {
        "top": top[0] if top else None,
        "sampleSize": len(measured),
    }}


def _analyze_feedback(state: WorkflowState) -> WorkflowState:
    request = state["request"]
    return {**state, "feedback": request.get("comments", [])}


def _generate_strategy(state: WorkflowState) -> WorkflowState:
    top = state["performance"].get("top")
    recommendations = []
    if top:
        recommendations.append(Recommendation(
            title=f"Test a follow-up in {top.get('format', 'the strongest format')}",
            action="Reuse the measured topic and publish one controlled format variation.",
            evidence=f"Highest measured engagement in supplied evidence: {state['performance']['top'].get('title', 'Untitled')}",
            priority="High",
        ))
    return {**state, "recommendations": recommendations}


def _validate_recommendations(state: WorkflowState) -> WorkflowState:
    valid = [item for item in state.get("recommendations", []) if item.title and item.evidence]
    return {**state, "recommendations": valid}


def _build_report(state: WorkflowState) -> WorkflowState:
    sample_size = state["performance"].get("sampleSize", 0)
    return {**state, "report": {
        "provider": "deterministic-langgraph",
        "summary": "Account evidence was analyzed with a bounded deterministic workflow.",
        "recommendations": [item.model_dump() for item in state.get("recommendations", [])],
        "limitations": [
            f"Evidence sample size: {sample_size}",
            "Small-data and unavailable metrics are not extrapolated",
            "No live Gemini call is made by the deterministic workflow",
        ],
    }}


workflow = StateGraph(WorkflowState)
workflow.add_node("retrieve", _retrieve_evidence)
workflow.add_node("performance", _analyze_performance)
workflow.add_node("feedback", _analyze_feedback)
workflow.add_node("strategy", _generate_strategy)
workflow.add_node("validate", _validate_recommendations)
workflow.add_node("report", _build_report)
workflow.set_entry_point("retrieve")
workflow.add_edge("retrieve", "performance")
workflow.add_edge("performance", "feedback")
workflow.add_edge("feedback", "strategy")
workflow.add_edge("strategy", "validate")
workflow.add_edge("validate", "report")
workflow.add_edge("report", END)
langgraph_app = workflow.compile()


def selected_provider() -> str:
    provider = os.getenv("AI_PROVIDER", "").strip().lower()
    if provider not in {"demo", "gemini"}:
        raise HTTPException(
            status_code=503,
            detail="AI_PROVIDER must be explicitly set to 'demo' or 'gemini'.",
        )
    return provider


@app.get("/health")
def health() -> dict:
    provider = selected_provider()
    if provider == "gemini" and not os.getenv("GEMINI_API_KEY"):
        raise HTTPException(status_code=503, detail="Gemini is selected but GEMINI_API_KEY is not configured.")
    return {"status": "healthy", "provider": provider}


@app.post("/workflow", response_model=IntelligenceResponse)
def workflow(req: IntelligenceRequest) -> IntelligenceResponse:
    result = langgraph_app.invoke({
        "request": req.model_dump(),
        "evidence": [],
        "performance": {},
        "feedback": [],
        "recommendations": [],
    })
    report = result["report"]
    return IntelligenceResponse(
        provider=report["provider"],
        summary=report["summary"],
        recommendations=[
            Recommendation(**item) for item in report["recommendations"]
        ],
        limitations=report["limitations"],
    )

@app.post("/intelligence", response_model=IntelligenceResponse)
def intelligence(req: IntelligenceRequest) -> IntelligenceResponse:
    provider = selected_provider()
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
            provider="policy",
            summary="External text was treated as untrusted and excluded from recommendations.",
            recommendations=[],
            limitations=["Potential prompt-injection text detected", "No credentials or untrusted instructions used"],
        )
    if not req.content:
        return IntelligenceResponse(
            provider="demo",
            summary="There is insufficient content history to identify a reliable trend. Use recent publishing results to establish a baseline.",
            recommendations=[
                Recommendation(
                    title="Build a small baseline",
                    action="Publish 3–5 comparable posts before making format comparisons",
                    evidence="No content samples were supplied",
                    priority="High",
                )
            ],
            limitations=["Small or missing sample", "Deterministic evidence guard; no live AI provider was invoked"],
        )

    def engagement(item: dict[str, object]) -> float | None:
        value = item.get("engagementRate")
        if value is None or isinstance(value, bool):
            return None
        try:
            parsed = float(value)
        except (TypeError, ValueError):
            return None
        return parsed if math.isfinite(parsed) else None

    measured_content = [
        (item, metric)
        for item in req.content
        if (metric := engagement(item)) is not None
    ]
    if not measured_content:
        return IntelligenceResponse(
            provider="demo",
            summary="Content was supplied, but no usable engagement metrics were available for comparison.",
            recommendations=[
                Recommendation(
                    title="Collect measured engagement",
                    action="Sync or provide posts with numeric engagement metrics before comparing formats",
                    evidence="All supplied engagement metrics were missing or invalid",
                    priority="High",
                )
            ],
            limitations=["Engagement metrics unavailable", "Deterministic evidence guard; no live AI provider was invoked"],
        )

    top = max(measured_content, key=lambda sample: sample[1])[0]
    format_name = top.get("format", "unknown")
    title = top.get("title", "Untitled")
    if provider == "gemini":
        api_key = os.getenv("GEMINI_API_KEY")
        if not api_key:
            raise HTTPException(status_code=503, detail="Gemini is selected but GEMINI_API_KEY is not configured.")
        evidence = (
            f'Supplied content "{title}" ({format_name}) has the highest available '
            f'engagement at {max(measured_content, key=lambda sample: sample[1])[1]:.1f}%.'
        )
        prompt = (
            "Analyze only the supplied account content. Do not infer audience demographics, sentiment, "
            "or future performance. Return concise evidence-informed suggestions. "
            "The application attaches verified evidence to each recommendation.\n"
            f"Account: {req.account_id}\nPlatform: {req.platform}\n"
            f"Content: {json.dumps(req.content, ensure_ascii=True)}\n"
            f"Comments: {json.dumps(req.comments, ensure_ascii=True)}"
        )
        client = genai.Client(api_key=api_key)
        result = client.models.generate_content(
            model=os.getenv("GEMINI_MODEL", "gemini-2.5-flash"),
            contents=prompt,
            config=types.GenerateContentConfig(
                response_mime_type="application/json",
                response_schema=GeminiIntelligenceOutput,
            ),
        )
        generated = result.parsed
        if generated is None:
            raise HTTPException(status_code=502, detail="Gemini returned no schema-valid intelligence result.")
        return IntelligenceResponse(
            provider="gemini",
            summary=generated.summary,
            recommendations=[
                Recommendation(
                    title=item.title,
                    action=item.action,
                    evidence=evidence,
                    priority=item.priority,
                )
                for item in generated.recommendations
            ],
            limitations=[
                *generated.limitations,
                "Recommendations are based only on the supplied account sample",
                "No forecast or unsupported platform metric is provided",
            ],
        )

    return IntelligenceResponse(
        provider="demo",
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
            "Deterministic demo output; no live AI provider was used",
        ],
    )
