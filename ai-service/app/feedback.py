from collections import Counter, defaultdict
import re
import unicodedata


def summarize(rows):
    """Heuristic labels. Never infer identity, authorship or anonymous views."""
    counts = Counter()
    texts = Counter()
    questions = Counter()
    participants = defaultdict(set)
    topics = Counter()
    requested = Counter()
    dates = []
    for row in rows:
        raw = str(row.get("text", ""))[:500]
        text = " ".join(raw.casefold().split())
        if not text:
            continue
        if row.get("published"):
            dates.append(row["published"])
        texts[text] += 1
        words = set("".join(c if c.isalpha() or unicodedata.category(c).startswith("M") else " " for c in text).split())
        negated = bool(words & {"not", "no", "nunca", "nicht", "pas", "नहीं"})
        positive = words & {"love","great","awesome","helpful","beautiful","thanks","amazing","gracias","excelente","genial","merci","super","danke","अच्छा","शानदार","धन्यवाद"}
        negative = words & {"hate","confusing","boring","bad","wrong","terrible","unhelpful","malo","horrible","mal","schlecht","बेकार","खराब"}
        label = "neutral"
        if positive and not negative and not negated:
            label = "positive"
        elif negative and not positive and not negated:
            label = "negative"
        counts[label] += 1
        if any(mark in text for mark in "?？؟¿"):
            questions[text[:160]] += 1
        if words & {"please","request","tutorial","more","favor","bitte","कृपया","बताइए"}:
            counts["requests"] += 1
            requested.update(w for w in words-positive-negative if len(w)>3 and w not in
                             {"please","request","more","favor","bitte","tutorial","would","about","could","this","your"})
        topics.update(w for w in words - positive - negative if len(w)>4 and w not in {"please","would","could","about","there","their"})
        if row.get("participant") and row.get("item"):
            participants[row["participant"]].add(row["item"])
    return {"sample":sum(texts.values()), "from":min(dates,default=None),"through":max(dates,default=None),
            "positive":counts["positive"],"negative":counts["negative"],"neutral":counts["neutral"],
            "requestedTopics":[{"term":w,"count":n} for w,n in requested.most_common(5) if n>=2],
            "requests":counts["requests"], "questions":[{"text":q,"count":n} for q,n in questions.most_common(3)],
            "topics":[w for w,n in topics.most_common(5) if n>1],
            "recurring":sum(len(items)>1 for items in participants.values()) if participants else None,
            "repeated":sum(1 for n in texts.values() if n>=3)}

def highlights(rows):
    """Rank actionable, distinct comments and flag text patterns for human review."""
    from pydantic import BaseModel, Field

    class Highlight(BaseModel):
        excerpt: str = Field(min_length=1, max_length=180)
        reason: str = Field(min_length=1, max_length=200)
        occurrences: int = Field(ge=1)

    groups = defaultdict(list)
    for row in rows:
        text = " ".join(str(row.get("text") or "").split())[:500]
        if text:
            groups[text.casefold()].append(text)
    candidates, review = [], []
    for key, copies in groups.items():
        words = set(re.findall(r"\w+", key))
        repeated = len(copies) >= 3 and len(words) >= 4
        promotion = bool(re.search(r"(?:https?://|www\.|t\.me/|wa\.me/)", key)) and bool(
            words & {"prize","giveaway","winner","crypto","investment","claim","earn","profit","telegram","whatsapp"})
        # Never display contact details, links, long identifiers or possible credentials.
        if re.search(r"(?i)\b(?:password|token|api[_ -]?key|secret|bearer|otp|credential)\b", key):
            continue
        excerpt = re.sub(r"(?i)(?:https?://|www\.|t\.me/|wa\.me/)\S+|\S*@\S+|\+?\d[\d .()-]{6,}\d|[\w.-]{24,}", "[redacted]", copies[0])[:180]
        if repeated or promotion:
            reason = ("Promotional wording with an external link." if promotion else
                      f"Same wording appears {len(copies)} times in this sample.")
            review.append(Highlight(excerpt=excerpt, reason=reason, occurrences=len(copies)).model_dump())
            continue
        if len(copies) != 1 or len(words) < 4:
            continue
        question = any(mark in key for mark in "?？؟¿")
        request = bool(words & {"please","request","tutorial","explain","show","more","how","why"})
        reason = ("A question you could answer in a follow-up." if question else
                  "A specific request to consider." if request else "Distinct wording in this sample.")
        score = 40 * int(question) + 30 * int(request) + min(len(words), 24)
        candidates.append((score, Highlight(excerpt=excerpt, reason=reason, occurrences=1).model_dump()))
    return {"standout": max(candidates, key=lambda pair: pair[0])[1] if candidates else None,
            "review": sorted(review, key=lambda item: -item["occurrences"])[:3]}
