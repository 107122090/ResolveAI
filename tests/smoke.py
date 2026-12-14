"""Run against the Compose stack or a locally started API: python3 tests/smoke.py [URL]."""
import json
import sys
from urllib.error import HTTPError
from urllib.request import Request, urlopen

base = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:4200"

def call(path, data=None, expected=200):
    req = Request(base + path, data=json.dumps(data).encode() if data is not None else None,
                  headers={"Content-Type": "application/json"})
    try:
        result = urlopen(req, timeout=75)
    except HTTPError as exc:
        result = exc
    with result:
        body = result.read().decode()
        assert result.status == expected, (path, result.status, body)
    return json.loads(body) if body else None

assert call("/api/health")["status"] == "ok"
ticket = call("/api/tickets", {"subject": "Payment failed after debit",
    "description": "My payment failed, but my account shows a debit. Should I retry?"}, 201)
path = "/api/tickets/" + ticket["id"]
call(path + "/review", {"action": "approve", "reply": "Hi there", "version": 0}, 400)
draft = call(path + "/analyze", {})
assert draft["status"] == "Needs review"
assert draft["analysis"]["mode"] == "demo", "Use demo mode for a deterministic smoke test."
assert draft["analysis"]["category"] == "Billing"
assert draft["analysis"]["priority"] == "High"
assert "KB-101" in [s["id"] for s in draft["analysis"]["sources"]]
call(path + "/review", {"action": "approve", "reply": "Hi there", "version": 0}, 409)
approved = call(path + "/review", {"action": "approve", "reply": "Please send the order reference.",
    "version": draft["version"]})
assert approved["status"] == "Approved"
escalated = call(path + "/review", {"action": "escalate", "note": "Billing review required.",
    "version": approved["version"]})
assert escalated["status"] == "Escalated"
resolved = call(path + "/review", {"action": "resolve", "note": "Billing confirmed the status.",
    "version": escalated["version"]})
assert resolved["status"] == "Resolved"
assert resolved["reply"] == "Please send the order reference."
assert call(path)["history"][-1]["event"] == "Resolved"
assert any(row["id"] == ticket["id"] for row in call("/api/tickets"))
print("PASS: create, invalid review, FAISS-cited analysis, stale review, approve, escalate, resolve, reload.")
