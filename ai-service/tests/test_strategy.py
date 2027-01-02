from app.strategy import next_idea, related_questions
from app.main import IntelligenceRequest, Recommendation


def suggestion(posts, history=None):
    request = IntelligenceRequest(platform="youtube",account_id="one",content=posts,experiments=history or [])
    return Recommendation(**next_idea(dict(request=request.model_dump(),feedback=[],evidence=posts)))


def test_distinguish_history_from_current_demand():
    posts = [{"title":"Arrays","views":0},{"title":"Sorting","views":None},
             {"title":"Interviews","views":901},{"title":"Coding","views":11}]
    idea = suggestion(posts)
    assert "Interviews" in idea.title and "Arrays" in idea.title
    assert "901" in idea.evidence and "3 measured" in idea.evidence
    assert "Older" in idea.caution and idea.track
    assert "highest" not in suggestion(posts[:2]).evidence


def test_only_linked_measured_outcomes_change_advice():
    posts = [{"title":"Cameras"}]
    prior = dict(title="Try a comparison",postTitle="Photography",views=0,median=10,peers=3)
    assert "Change the opening" in suggestion(posts,[prior]).action
    assert "Reuse" in suggestion(posts,[dict(prior,views=12)]).action
    for invalid in [dict(postTitle=None),dict(views=None),dict(peers=2),dict(median=None)]:
        assert "Linked trial" not in suggestion(posts,[dict(prior,**invalid)]).evidence


def test_group_related_questions_without_double_counting_copies(monkeypatch):
    monkeypatch.delenv("LOCAL_EMBEDDING_MODEL",raising=False)
    q = {"text":"Camera tutorial?"}
    assert related_questions([q,q]) is None
    assert related_questions([q,{"text":"Photography guide?"}])
