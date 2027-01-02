"""Local-only editorial decisions. No provider data leaves the workflow."""
import re
from .memory import embed


def subject(title):
    title = re.sub(r"^\s*#?\d{1,2}[^\w\s]+\s*", "", title)
    title = re.sub(r"\s+\)", ")", title)
    parts = [part.strip(" #") for part in re.split(r"[|•]|#| - ", title)]
    parts = [part for part in parts if len(part) > 2 and not re.fullmatch(r"day\s*\d+", part, re.I)]
    return (parts[0] if parts else title)[:55].strip()


def related_questions(feedback):
    # Compare only short, distinct questions. Local concept vectors are the offline fallback.
    questions = list(dict.fromkeys(" ".join(str(r.get("text", "")).casefold().split())[:150]
                                   for r in feedback if "?" in str(r.get("text", ""))
                                   and not re.search(r"@|https?://|\d{6}", str(r.get("text", "")))))[:16]
    if len(questions) < 2:
        return None
    vectors = [embed(re.sub(r"\b(how|can|you|the|what|please|does|why|are|this|that)\b", "", q))["vector"]
               for q in questions]
    def score(a, b):
        if isinstance(a, dict):
            return sum(w * b.get(k, 0) for k, w in a.items())
        return sum(x*y for x,y in zip(a,b))
    pairs = [(score(v,w),i,j) for i,v in enumerate(vectors) for j,w in enumerate(vectors[:i])]
    confidence,i,j = max(pairs)
    if confidence >= 0.69:
        return questions[i], questions[j]


def next_idea(state):
    rows = state["evidence"]
    if not rows or not rows[0].get("title"):
        return None
    latest = rows[0]
    recent = subject(latest["title"])
    measured = [r for r in rows if type(r.get("views")) is int and r["views"] >= 0 and r.get("title")]
    best = max(measured, key=lambda row:row["views"], default=None)
    memory = state["request"].get("experiments", [])
    history = [r for r in memory if r["peers"]>=3 and r["views"] is not None
               and r["median"] is not None and r["postTitle"]]
    paired = related_questions(state["feedback"])
    hook = f"What would you change first in {recent}?"
    if paired:
        hook = paired[0].capitalize()
        one,two = paired
        title = f"Answer this question: {one}"
        action = "Give a direct answer first. Then show one example that addresses the second question."
        evidence = f"Two potentially related questions in {len(state['feedback'])} sampled comments: “{one}” and “{two}”."
        caution = "Similar wording can come from the same viewer. Check both questions before combining them."
    elif best and best is not latest and len(measured)>=3 and best["views"]>0 and subject(best["title"])!=recent:
        topic = subject(best["title"])
        hook = f"What can {recent} teach us about {topic}?"
        title = f"{recent} for viewers of {topic}"
        action = f"Start with one question from “{topic}”. Use a worked example from “{recent}” to answer it."
        if "interview" in topic.casefold() and re.search(r"\b(coding|neetcode|leetcode|algorithms?|programming)\b", recent, re.I):
            focus = next((part.strip() for part in latest["title"].split("|")
                          if re.search(r"\b(arrays?|hashing|graphs?|trees?|sorting|recursion|dynamic programming)\b",part,re.I)),recent)
            focus = focus[:48]
            hook = "Can you solve this without checking every pair?" if "pair" in focus.lower() else "How would you explain a faster solution in an interview?"
            title = f"Interview practice: {focus}"
            action = ("Walk through one problem as a mock interview. Start with brute force, "
                      "then explain which step you would optimize and why.")
        evidence = f"“{topic}” had {best['views']:,} views, the highest count among {len(measured)} measured posts. Latest topic: {recent}."
        caution = "Older uploads have had more time to collect views. Test the overlap before committing to a series."
    else:
        title = f"One decision behind {recent}"
        action = f"Show the result of “{recent}” first. Then contrast the approach you chose with one you ruled out."
        evidence = f"Latest post in a sample of {len(rows)}: {latest['title'][:140]}."
        caution = "A recent upload alone cannot establish audience demand."
    if history:
        # Retrieve the most relevant confirmed outcome, preferring recent ones on ties.
        words = set(re.findall(r"\w{4,}", recent.lower()))
        prior = max(history, key=lambda r:len(words.intersection(re.findall(r"\w{4,}",r["postTitle"].lower()))))
        evidence += (f" Linked trial “{prior['postTitle'][:70]}”: {prior['views']:,} views vs. "
                     f"{prior['median']:g} median across {prior['peers']} similar-age posts.")
        if prior["views"] > prior["median"]:
            action += " Reuse the linked post’s opening structure once and change only the example."
        else:
            action += " Change the opening from the linked post while keeping the format steady."
        caution += " This comparison cannot isolate the effect of the opening."
        if prior["title"] == title:
            title = f"Retest the opening for {recent}"
    return dict(title=title, action=action, evidence=evidence, caution=caution, track=True,
                hook=hook, measure="Compare views at 48–72 hours with at least three earlier posts of the same format, measured within six hours of the same age.",
                priority="Exploratory")
