"""Local retrieval over only the creator notes selected by the authorized API."""
from collections import Counter
from functools import lru_cache
from hashlib import blake2b
import json
import math
import os
import re

# Compact offline vocabulary for installations without a local sentence encoder.
GROUPS = ["video reel reels clip clips shorts short", "recipe cooking food cuisine meal",
          "education tutorial howto guide lesson teach", "travel trip vacation tourism adventure",
          "audience viewers subscribers followers community", "questions qna answers faq",
          "camera photography photos pictures photo", "music song audio sound"]
TERMS = {word: group.split()[0] for group in GROUPS for word in group.split()}


@lru_cache(maxsize=1)
def encoder(path):
    from sentence_transformers import SentenceTransformer
    return SentenceTransformer(path, local_files_only=True, device="cpu", trust_remote_code=False)


def embed(text):
    path = os.getenv("LOCAL_EMBEDDING_MODEL")
    if path:
        return {"model": blake2b(path.encode(), digest_size=8).hexdigest(),
                "vector": encoder(path).encode(text, normalize_embeddings=True).tolist()}
    terms = [TERMS.get(t, t) for t in re.findall(r"\w+", text.lower()) if len(t) > 2]
    weights = Counter(int.from_bytes(blake2b(t.encode(), digest_size=4).digest(), "big") % 2048 for t in terms)
    length = math.sqrt(sum(w*w for w in weights.values())) or 1
    return {"model": "offline-concepts-v1", "vector": {str(k): v/length for k, v in weights.items()}}


def retrieve(request):
    if not request.get("notes"):
        return []
    query = " ".join(f"{x.get('title','')} {x.get('format','')}" for x in request["content"][:5])
    target = embed(query)
    candidates = [(n, json.loads(n["embedding"])) for n in request["notes"]]
    candidates = [(n, v["vector"]) for n, v in candidates if v["model"] == target["model"]]
    if not candidates:
        return []
    if isinstance(target["vector"], dict):
        ranked = [(sum(w * target["vector"].get(k, 0) for k, w in vec.items()), note)
                  for note, vec in candidates]
        ranked.sort(key=lambda x: -x[0])
    else:
        import faiss
        import numpy as np
        index = faiss.IndexFlatIP(len(target["vector"]))
        index.add(np.array([vec for _, vec in candidates], dtype="float32"))
        scores, ids = index.search(np.array([target["vector"]], dtype="float32"), min(3, len(candidates)))
        ranked = [(score, candidates[idx][0]) for score, idx in zip(scores[0], ids[0]) if idx >= 0]
    return [note for score, note in ranked[:3] if score >= 0.12]
