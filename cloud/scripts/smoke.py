"""Run against an opted-in development API with a dedicated sample database."""

import json
import os
import threading
from concurrent.futures import ThreadPoolExecutor
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from uuid import uuid4


base = os.environ.get("FBR_SMOKE_URL", "http://127.0.0.1:5075").rstrip("/")
password = os.environ["DevelopmentLogin__SeedPassword"]
prefix = "/api/v1"


def request(path, method="GET", body=None, token=None):
    headers = {"Accept": "application/json"}
    if body is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    data = None if body is None else json.dumps(body).encode()
    req = Request(base + path, data=data, headers=headers, method=method)
    try:
        with urlopen(req, timeout=15) as response:
            content = response.read()
            return response.status, json.loads(content) if content else None
    except HTTPError as error:
        with error:
            content = error.read()
            return error.code, json.loads(content) if content else None


def expect(expected, result):
    status, data = result
    assert status == expected, f"Expected {expected}, received {status}: {data}"
    return data


def sign_in(user_id):
    return expect(200, request(prefix + "/development/sign-in", "POST", {
        "userId": user_id, "password": password
    }))["accessToken"]


def concurrent(*operations):
    start = threading.Barrier(len(operations))

    def run(action):
        start.wait(timeout=10)
        return action()

    with ThreadPoolExecutor(max_workers=len(operations)) as pool:
        return list(pool.map(run, operations))


expect(200, request("/health/live"))
expect(200, request("/health/ready"))
expect(401, request(prefix + "/session"))
expect(401, request(prefix + "/development/sign-in", "POST", {
    "userId": "dev-alpha", "password": str(uuid4())
}))
admin, alpha, beta, reviewer = map(sign_in, ["dev-admin", "dev-alpha", "dev-beta", "dev-reviewer"])
alpha_session = expect(200, request(prefix + "/session", token=alpha))
beta_session = expect(200, request(prefix + "/session", token=beta))
assert alpha_session["company"]["id"] != beta_session["company"]["id"]

admin_company_path = prefix + "/admin/companies"
admin_account_path = prefix + "/admin/accounts"
suffix = uuid4().hex[:12]
company_request = {"code": f"SMOKE-{suffix}", "name": "Smoke test company"}
company = expect(201, request(admin_company_path, "POST", company_request, admin))
expect(403, request(admin_company_path, "POST", company_request, alpha))
expect(409, request(admin_company_path, "POST", company_request, admin))

other_request = {
    "companyId": alpha_session["company"]["id"],
    "userId": f"SMOKE-ALPHA-{suffix}",
    "displayName": "Second Alpha operator",
    "role": "InvoiceOperator",
    "developmentPassword": password
}
other = expect(201, request(admin_account_path, "POST", other_request, admin))
case_variant = dict(other_request, userId=other_request["userId"].lower(), companyId=company["id"])
expect(409, request(admin_account_path, "POST", case_variant, admin))
second_alpha = sign_in(other["userId"])
assert expect(200, request(prefix + "/session", token=second_alpha))["company"]["id"] == alpha_session["company"]["id"]

draft_path = prefix + "/invoices/drafts"
draft = {
    "buyerName": "Sample buyer", "invoiceDate": "2026-12-01", "customerReference": "Local test only",
    "lines": [{"description": "Sample goods", "quantity": 2, "unitPrice": 150, "discount": 25}]
}
create_request = {"requestId": str(uuid4()), "draft": draft}
expect(403, request(draft_path, "POST", create_request, reviewer))
expect(403, request(draft_path, token=admin))
same_type_requests = concurrent(
    lambda: request(draft_path, "POST", create_request, alpha),
    lambda: request(draft_path, "POST", create_request, second_alpha),
)
assert sorted(status for status, _ in same_type_requests) == [200, 201], same_type_requests
created = next(data for status, data in same_type_requests if status == 201)
assert created["preTaxTotal"] == 275
assert created["companyId"] == alpha_session["company"]["id"]
assert created["createdBy"] in (alpha_session["id"], other["id"])

different_draft = dict(draft, buyerName="Another sample buyer")
expect(409, request(draft_path, "POST", dict(create_request, draft=different_draft), alpha))
expect(400, request(draft_path, "POST", {
    "requestId": str(uuid4()), "draft": dict(draft, lines=[{"description": "Bad", "quantity": 0, "unitPrice": 25}])
}, alpha))

detail = draft_path + "/" + created["id"]
update_request = {"expectedRevision": created["revision"], "draft": different_draft}
expect(404, request(detail, token=beta))
expect(404, request(detail, "PUT", update_request, beta))
assert all(item["id"] != created["id"] for item in expect(200, request(draft_path, token=beta))["items"])
expect(200, request(detail, token=reviewer))
expect(403, request(detail, "PUT", update_request, reviewer))

updates = concurrent(
    lambda: request(detail, "PUT", update_request, alpha),
    lambda: request(detail, "PUT", dict(update_request, draft=dict(draft, buyerName="Second editor")), second_alpha),
)
assert sorted(status for status, _ in updates) == [200, 409], updates
winner = next(data for status, data in updates if status == 200)
conflict = next(data for status, data in updates if status == 409)
assert conflict["currentRevision"] == winner["revision"]
assert expect(200, request(detail, token=alpha))["buyerName"] == winner["buyerName"]

own_requests = [{"requestId": str(uuid4()), "draft": draft} for _ in range(3)]
parallel_drafts = concurrent(
    lambda: request(draft_path, "POST", own_requests[0], alpha),
    lambda: request(draft_path, "POST", own_requests[1], second_alpha),
    lambda: request(draft_path, "POST", own_requests[2], beta),
)
assert {expect(201, response)["companyId"] for response in parallel_drafts} == {
    alpha_session["company"]["id"], beta_session["company"]["id"]
}
assert len({data["id"] for _, data in parallel_drafts}) == 3

expect(200, request(f"{admin_account_path}/{other['id']}/status", "PATCH", {"isEnabled": False}, admin))
expect(403, request(prefix + "/session", token=second_alpha))
print("Passed: company-bound sessions, unique user IDs, role checks, tenant isolation, draft totals,")
print("parallel saves, request deduplication, edit conflicts, and account deactivation.")
