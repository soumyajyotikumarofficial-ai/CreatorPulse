from collections import Counter, defaultdict
import re


def summarize(rows):
    """Heuristic labels. Never infer identity, authorship or anonymous views."""
    counts = Counter()
    texts = Counter()
    questions = Counter()
    participants = defaultdict(set)
    topics = Counter()
    dates = []
    for row in rows:
        raw = str(row.get("text", ""))[:500]
        text = " ".join(raw.casefold().split())
        if not text:
            continue
        if row.get("published"):
            dates.append(row["published"])
        texts[text] += 1
        words = set(re.findall(r"\w+", text))
        positive = words & {"love","great","awesome","helpful","beautiful","thanks","amazing"}
        negative = words & {"hate","confusing","boring","bad","wrong","terrible","unhelpful"}
        label = "neutral"
        if positive and not negative and "not" not in words:
            label = "positive"
        elif negative and not positive and "not" not in words:
            label = "negative"
        counts[label] += 1
        if "?" in text:
            questions[text[:160]] += 1
        if words & {"please","request","tutorial","more"}:
            counts["requests"] += 1
        topics.update(w for w in words - positive - negative if len(w)>4 and w not in {"please","would","could","about","there","their"})
        if row.get("participant") and row.get("item"):
            participants[row["participant"]].add(row["item"])
    return {"sample":sum(texts.values()), "from":min(dates,default=None),"through":max(dates,default=None),
            "positive":counts["positive"],"negative":counts["negative"],"neutral":counts["neutral"],
            "requests":counts["requests"], "questions":[{"text":q,"count":n} for q,n in questions.most_common(3)],
            "topics":[w for w,n in topics.most_common(5) if n>1],
            "recurring":sum(len(items)>1 for items in participants.values()) if participants else None,
            "repeated":sum(1 for n in texts.values() if n>=3)}
