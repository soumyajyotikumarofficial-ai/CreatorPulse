from fastapi import FastAPI, Request
from fastapi import HTTPException
from fastapi.responses import JSONResponse
from secrets import compare_digest
from pydantic import BaseModel, Field
import json
import os
import re
import math
from .memory import embed, retrieve
from .feedback import summarize
from typing import TypedDict, Any
from functools import lru_cache


app = FastAPI(title="CreatorPulse AI Service", docs_url=None, redoc_url=None)
@app.middleware("http")
async def protect_internal_api(request: Request, call_next):
    required_token = os.getenv("AI_SERVICE_AUTH_TOKEN", "").strip()
    if request.url.path not in {"/health"}:
        supplied = request.headers.get("x-creatorpulse-internal-token", "")
        if not required_token or not compare_digest(supplied.encode(), required_token.encode()):
            return JSONResponse({"detail": "Internal authentication required"}, status_code=401)
    return await call_next(request)


class CreatorNote(BaseModel):
    text: str = Field(min_length=1, max_length=1000)


@app.post("/embed")
def encode_note(note: CreatorNote):
    return embed(note.text)


class Experiment(BaseModel):
    title: str
    postTitle: str | None = None
    views: int | None = Field(default=None, ge=0)
    median: float | None = Field(default=None, ge=0, allow_inf_nan=False)
    peers: int = Field(ge=0, le=10)


class IntelligenceRequest(BaseModel):
    experiments: list[Experiment] = Field(default_factory=list)
    notes: list[dict[str, str]] = Field(default_factory=list, max_length=50)
    competitors: list[str] = Field(default_factory=list, max_length=20)
    previous: dict | None = None
    demo: bool = False
    account_id: str
    platform: str
    content: list[dict[str, object]] = Field(default_factory=list)
    comments: list[dict[str, object]] = Field(default_factory=list)


class Recommendation(BaseModel):
    caution: str | None = None
    track: bool = False
    hook: str | None = Field(default=None, max_length=260)
    measure: str | None = Field(default=None, max_length=240)
    title: str = Field(min_length=1)
    action: str = Field(min_length=1)
    evidence: str = Field(min_length=1)
    priority: str = Field(min_length=1)


class IntelligenceResponse(BaseModel):
    audience: dict = Field(default_factory=dict)
    per_item: dict = Field(default_factory=dict)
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
    recommendations: list[GeminiRecommendation] = Field(min_length=1, max_length=6)
    limitations: list[str]


class WorkflowState(TypedDict, total=False):
    context: list[dict]
    rivals: list[str]
    signals: list[str]
    request: dict[str, Any]
    evidence: list[dict[str, Any]]
    performance: dict[str, Any]
    feedback: list[dict[str, Any]]
    recommendations: list[Recommendation]
    report: dict[str, Any]
    generation: str
    warning: str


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


def _competition(state):
    return {"rivals": state["request"].get("competitors", [])}


def _local_topics(state):
    from collections import Counter
    terms = Counter()
    for item in state["evidence"][:5]:
        terms.update(set(w for w in re.findall(r"\w+", item.get("title","").lower()) if len(w)>4))
    return {"signals": [word for word, count in sorted(terms.items()) if count >= 2][:3]}


def _history(state):
    if not state["evidence"]:
        return {"context": state["request"].get("notes", [])[:1]}
    return {"context": retrieve(state["request"])}


def _starter_plan(state):
    platform = state["request"]["platform"]
    note = next((n.get("text", "").strip()[:120] for n in state["context"]), "")
    evidence = f"No {platform} posts in the supplied sample."
    if note:
        evidence += f" Saved creator note: {note}"
    topic = f'Use your note “{note}” to choose one beginner question.' if note else (
        "Pick one task you recently learned. What step would have saved you time?")
    example = {
        "youtube": "Film a YouTube Short. Show the finished result first, then demonstrate the hardest step. "
                   "Try the title “How to ___ without ___”.",
        "instagram": "Make an Instagram carousel. Show the result on slide one, one step per slide, "
                     "then a checklist people can save.",
    }.get(platform.lower(), "Show the result first, then demonstrate one step.")
    return [Recommendation(title=title, action=action, evidence=evidence, priority="Exploratory")
            for title, action in [
                ("Choose one viewer and one problem", topic + " Complete this sentence: I help ___ do ___ with ___."),
                ("Draft your first example", example + " Ask which step needs a closer look."),
                ("Plan a second post", "Keep the topic and format. Open with a common mistake instead. "
                 "After 48 hours per post, compare available views and note any questions. "
                 "Use one question for post three. If none arrive, show a worked example."),
            ]]


def _generate_strategy(state: WorkflowState) -> WorkflowState:
    top = state["performance"].get("top")
    rows = state["evidence"]
    recommendations = [] if rows else _starter_plan(state)
    if 0 < len(rows) < 3:
        for row in rows:
            values = [f"{key}: {row[key]}" for key in ("views", "likes", "comments")
                      if type(row.get(key)) is int]
            rate = row.get("engagementRate")
            if type(rate) in (int, float) and math.isfinite(rate):
                values.append(f"engagement: {rate:g}%")
            detail = ", ".join(values) or "performance metrics unavailable"
            recommendations.append(Recommendation(
                title=f"Baseline for {row.get('title') or 'untitled post'}",
                action="Record the post age alongside these observations. Compare future posts at the same age.",
                evidence=f"{row.get('title') or 'Untitled'} ({row.get('format') or 'post'}) — {detail}.",
                priority="Exploratory"))
    elif top:
        recommendations.append(Recommendation(
            title=f"Test a follow-up in {top.get('format', 'the strongest format')}",
            action="Reuse the measured topic and publish one controlled format variation.",
            evidence=f"Highest measured engagement in supplied evidence: {state['performance']['top'].get('title', 'Untitled')}",
            priority="High",
        ))
    elif state["evidence"]:
        rows = state["evidence"]
        metric = next((key for key in ("views", "likes") if any(isinstance(r.get(key), int) for r in rows)), None)
        if metric:
            measured = [r for r in rows if isinstance(r.get(metric), int)]
            best = max(measured, key=lambda r: r[metric])
            recommendations.append(Recommendation(
                title="Explore a follow-up",
                action=f"Try another {best.get('format', 'post')} with a new opening question. Compare {metric} after equal time windows.",
                evidence=f"{best.get('title', 'Untitled')} had {best[metric]} {metric}, highest among {len(measured)} measured items.",
                priority="Exploratory"))
    if not recommendations:
        recommendations.append(Recommendation(title="Establish a baseline",priority="Exploratory",
            action="Try two comparable posts with different opening questions. Review them after equal time windows.",
            evidence="Insufficient measured performance in this account sample."))
    if state["signals"]:
        subject = state["signals"][0]
        recommendations.append(Recommendation(title=f"What surprised me about {subject}",
            action="Test this opening in a short demonstration, then ask for a counterexample.",
            evidence=f"The term {subject} appears in multiple recent titles on this account. This is a local topic only.",
            priority="Exploratory"))
    audience = summarize(state["feedback"])
    if audience["questions"]:
        question = audience["questions"][0]
        recommendations.append(Recommendation(title="Answer a viewer question", priority="Medium",
            action="Paraphrase the question in your own words and demonstrate one answer.",
            evidence=f"Question in {question['count']} of {audience['sample']} sampled comments: {question['text']}"))
    if state["rivals"]:
        recommendations.append(Recommendation(title="Try an independent perspective",priority="Exploratory",
            action="Compare your own experience with the topic of a recent watchlist upload. Use an original example.",
            evidence=f"Latest public watchlist title: {state['rivals'][0][:140]}"))
    for note in state["context"][:1] if rows else []:
        recommendations.append(Recommendation(title="Revisit a creator note",priority="Exploratory",
            action="Compare this saved idea with your latest posts. Test one variation if it still fits your goals.",
            evidence=f"Creator note {note['id']}: {note['text'][:180]}"))
    recent = state["evidence"][:5]
    if recent:
        item = recent[0]
        topic = str(item.get("title") or "the latest topic")[:100]
        format_name = item.get("format") or "post"
        need = "a practical example"
        if audience["requestedTopics"]:
            term = audience["requestedTopics"][0]
            need = f"more detail on {term['term']} ({term['count']} requests)"
        elif audience["questions"]:
            need = "a clear answer to a question in the sampled feedback"
        recommendations.insert(0, Recommendation(
            title=f"What I would change about {topic}",
            action=f"Try a {format_name} follow-up. Open with the result, then show one decision behind it. "
                   f"Test whether viewers want {need}. Compare feedback over equal time periods.",
            evidence=f"Exploratory idea based on the newest of {len(recent)} recent items: {topic}. "
                     f"Sampled comments: {audience['sample']}. No posting-time signal is assumed.",
            priority="Exploratory"))
    previous = state["request"].get("previous") or {}
    prior = {item["title"] for item in previous.get("recommendations", [])}
    recommendations.sort(key=lambda r: r.title in prior)
    from .strategy import next_idea
    idea = next_idea(state)
    if idea:
        recommendations = [Recommendation(**idea)] + [
            r for r in recommendations if not r.title.startswith("What I would change about ")]
    return {**state, "recommendations": recommendations}


def _gemini(prompt):
    key = os.getenv("GEMINI_API_KEY", "").strip()
    if not key:
        raise HTTPException(503, "Gemini is not configured.")
    model = os.getenv("GEMINI_MODEL", "").strip()
    if not model:
        raise HTTPException(503, "Set GEMINI_MODEL.")
    try:
        from google import genai
        from google.genai import types
        options = types.HttpOptions(timeout=10000, retry_options=types.HttpRetryOptions(attempts=1))
        with genai.Client(api_key=key, http_options=options) as client:
            client.models.get(model=model)
            result = client.models.generate_content(model=model, contents=prompt,
                config=types.GenerateContentConfig(response_mime_type="application/json",
                    response_schema=GeminiIntelligenceOutput))
            return GeminiIntelligenceOutput.model_validate(result.parsed)
    except Exception as failure:
        if getattr(failure, "code", None) == 429:
            raise HTTPException(429, "Gemini quota unavailable.") from None
        raise HTTPException(502, "Gemini model or structured response unavailable.") from None


def _creative(state):
    # The prompt is constant. No identifiers, provider data, comments or notes leave the machine.
    if os.getenv("AI_PROVIDER") != "gemini" or state["request"].get("demo") or not state["evidence"]:
        return {}
    try:
        result = _gemini("Provide one exploratory hook and a filming experiment for an unspecified creator. "
                         "Use [topic] as an editable placeholder in the title. No statistics, links, niche "
                         "assumptions, claims about the user, trend claims, or promises.")
    except HTTPException as exc:
        return {"warning": exc.detail}
    suggestion = result.recommendations[0]
    title = state["evidence"][0].get("title","")[:90] or "your latest post"
    hook = Recommendation(title=suggestion.title.replace("[topic]", title),
        action=suggestion.action.replace("[topic]", title),
        evidence=f"Exploratory Gemini template adapted locally to the latest supplied item: {title}",
        priority="Exploratory")
    return {"generation":"gemini-template + local-langgraph",
            "recommendations":[*state["recommendations"], hook]}


def _validate_recommendations(state: WorkflowState) -> WorkflowState:
    valid = [item for item in state.get("recommendations", []) if item.title and item.evidence]
    return {**state, "recommendations": valid}


def _build_report(state: WorkflowState) -> WorkflowState:
    from .feedback import highlights
    sample_size = len(state["evidence"])
    summary = f"Reviewed {sample_size} posts and {len(state['feedback'])} sampled comments. Suggestions are experiments."
    if sample_size == 0:
        summary = (f"Your {state['request']['platform']} starter plan. No posts were available in this sample. "
                   "If you have published, check the date range and last sync. Otherwise, start with one useful demonstration.")
    elif sample_size < 3:
        summary = (f"Early observations from {sample_size} {'post' if sample_size == 1 else 'posts'}. "
                   "It is too early to identify a trend. Keep the format steady and test a different opening.")
    item_ids = {item["id"] for item in state["evidence"] if isinstance(item.get("id"), str)}
    by_item = {}
    for row in state["feedback"]:
        item_id = row.get("item")
        if isinstance(item_id, str) and item_id in item_ids:
            by_item.setdefault(item_id, []).append(row)
    per_item = {key: {**summarize(rows), **highlights(rows)} for key, rows in by_item.items()}
    return {**state, "report": {
        "provider": state.get("generation","deterministic-langgraph"),
        "summary": summary,
        "audience": {**summarize(state["feedback"]), **highlights(state["feedback"])},
        "per_item": per_item,
        "recommendations": [item.model_dump() for item in state.get("recommendations", [])],
        "limitations": [
            f"Evidence sample size: {sample_size}",
            "Small-data and unavailable metrics are not extrapolated",
            state.get("warning") or ("Only a generic creative template was requested from Gemini."
                                     if state.get("generation") else "Local deterministic analysis."),
        ],
    }}


@lru_cache(maxsize=1)
def _graph():
    from langgraph.graph import StateGraph, END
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
    workflow.add_node("competitors", _competition)
    workflow.add_node("local_topics", _local_topics)
    workflow.add_node("history", _history)
    workflow.add_edge("feedback", "competitors")
    workflow.add_edge("competitors", "local_topics")
    workflow.add_edge("local_topics", "history")
    workflow.add_edge("history", "strategy")
    workflow.add_node("creative", _creative)
    workflow.add_edge("strategy", "creative")
    workflow.add_edge("creative", "validate")
    workflow.add_edge("validate", "report")
    workflow.add_edge("report", END)
    return workflow.compile()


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
    result = _graph().invoke({
        "request": req.model_dump(),
        "evidence": [],
        "performance": {},
        "feedback": [],
        "recommendations": [],
    })
    return finish_report(req, result)


@app.post("/workflow-progress")
def workflow_progress(req: IntelligenceRequest):
    from fastapi.responses import StreamingResponse

    def events():
        state = {"request": req.model_dump(), "recommendations": [], "feedback": [],
                 "performance": {}, "evidence": []}
        steps = {"retrieve": 1, "performance": 2, "feedback": 3, "history": 4, "creative": 5}
        for update in _graph().stream(state, stream_mode="updates"):
            for node, values in update.items():
                if node in steps:
                    yield json.dumps({"completed": steps[node]}) + "\n"
                if node == "report":
                    validated = finish_report(req, values)
                    yield json.dumps({"result": validated.model_dump()}) + "\n"

    return StreamingResponse(events(), media_type="application/x-ndjson")


def finish_report(req, result):
    if req.demo and selected_provider() == "gemini" and len(req.content) >= 3:
        return intelligence(req.model_copy(update={"comments": [], "notes": [], "competitors": []}))
    report = result["report"]
    return IntelligenceResponse(
        audience=report["audience"], per_item=report["per_item"],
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
        generated = _gemini("Draft one exploratory creative experiment using [topic] as a placeholder. "
                            "Do not infer creator identity or make statistics, trend or performance claims.")
        return IntelligenceResponse(
            provider="gemini",
            summary="Exploratory Gemini suggestions adapted locally to the measured sample.",
            recommendations=[
                Recommendation(
                    title=item.title.replace("[topic]", title),
                    action=item.action.replace("[topic]", title),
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
