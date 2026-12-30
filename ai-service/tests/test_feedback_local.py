from app.feedback import summarize


def test_local_feedback_counts_nonempty_comments():
    result = summarize([{"text": text} for text in
                        ["excelente", "malo", "no gracias", "", "merci"]])
    assert result["sample"] == 4
    assert (result["positive"], result["negative"], result["neutral"]) == (2, 1, 1)

def test_requests_denominator_and_repeated_questions():
    result = summarize([{"text": "Please explain lighting?", "published": "2026-01-01"},
                        {"text":"Please explain lighting?", "published":"2026-01-02"},
                        {"text":"Thanks!"},{"text":""}])
    assert result["sample"] == 3
    assert result["questions"][0]["count"] == 2
    assert {"term":"lighting","count":2} in result["requestedTopics"]
    assert result["through"] == "2026-01-02"
