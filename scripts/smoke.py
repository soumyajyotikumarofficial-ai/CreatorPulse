"""Start isolated processes and test demo analysis through the Angular dev proxy."""
import http.cookiejar
import json
import os
from pathlib import Path
import secrets
import subprocess
import time
import sys
import urllib.request
import urllib.error

root = Path(__file__).resolve().parents[1]
children = []
client = urllib.request.build_opener(urllib.request.ProxyHandler({}),
    urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
safe = {k:v for k,v in os.environ.items() if not k.upper().startswith(
    ("YOUTUBE__", "AUTHENTICATION__", "META__", "GEMINI", "AI_SERVICE_", "LOCAL_EMBEDDING_MODEL"))}
env = {**safe, "ASPNETCORE_ENVIRONMENT":"Development",
       "ConnectionStrings__DefaultConnection":f"Data Source={root / 'smoke-local.db'}",
       "AI_SERVICE_AUTH_TOKEN":secrets.token_urlsafe(32), "AI_PROVIDER":"demo",
       "AI_SERVICE_URL":"http://127.0.0.1:18000", "ASPNETCORE_URLS":"http://localhost:15078"}

def start(path, *args):
    children.append(subprocess.Popen(args, cwd=root/path, env=safe if args[0]=="node" else env,
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))

def wait(url):
    deadline = time.monotonic() + 300
    while time.monotonic() < deadline:
        if any(p.poll() is not None for p in children):
            raise RuntimeError("A smoke process exited")
        try:
            with client.open(url, timeout=15) as response:
                if response.status == 200:
                    print("Ready", url, flush=True)
                    return
        except (OSError, urllib.error.URLError):
            time.sleep(2)
    raise TimeoutError(url)

def api(path, post=False):
    headers = {}
    if post:
        headers["X-CSRF-TOKEN"] = api("auth/csrf")["requestToken"]
    request = urllib.request.Request("http://localhost:14200/api/"+path,
        headers=headers, data=b"" if post else None)
    with client.open(request, timeout=60) as response:
        return json.load(response)

proxy = root / "frontend/creatorpulse-web/smoke-proxy.local.json"
try:
    with proxy.open("x") as file:
        json.dump({"/api/**":{"target":"http://localhost:15078","secure":False}}, file)
    start("ai-service", sys.executable, "-m", "uvicorn", "app.main:app", "--port", "18000")
    wait("http://127.0.0.1:18000/health")
    start("backend/src/CreatorPulse.API", "dotnet", "bin/Debug/net10.0/CreatorPulse.API.dll")
    wait("http://localhost:15078/health")
    start("frontend/creatorpulse-web", "node", "node_modules/@angular/cli/bin/ng.js", "serve",
          "--port", "14200", "--proxy-config", proxy.name)
    wait("http://localhost:14200/")
    assert not api("auth/options")["googleLoginEnabled"]
    api("auth/demo", True)
    account = api("accounts")[0]["id"]
    assert api(f"accounts/{account}/intelligence", True)["provider"] == "deterministic-langgraph"
    print("Demo proxy and internal workflow passed",flush=True)
    if "--playwright" in sys.argv:
        subprocess.run(["node", "node_modules/@playwright/test/cli.js", "test", "--workers=1"],
            cwd=root/"frontend/creatorpulse-web", env=safe, check=True)
finally:
    for process in children:
        if process.poll() is None:
            process.terminate()
    for process in children:
        process.wait(timeout=30)
    if children:
        proxy.unlink(missing_ok=True)
