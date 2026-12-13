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
empty_id = "00000000-0000-0000-0000-000000000000"
def add_buyer(token):
    buyer_id = str(uuid4())
    expect(201, request(prefix + "/contacts/" + buyer_id, "PUT", {
        "expectedRevision": empty_id,
        "fields": {"name": "Sample buyer", "address": {"state": "Punjab"}}
    }, token))
    return buyer_id

expect(400, request(draft_path, "POST", {"requestId": str(uuid4()), "draft": draft}, alpha))
draft["buyerContactId"] = add_buyer(alpha)
beta_buyer = add_buyer(beta)
create_request = {"requestId": str(uuid4()), "draft": draft}
expect(400, request(draft_path, "POST", dict(create_request, draft=dict(draft, buyerName="Typist")), alpha))
expect(400, request(draft_path, "POST", dict(create_request, draft=dict(draft, buyerContactId=beta_buyer)), alpha))
expect(400, request(draft_path, "POST", dict(create_request, draft=dict(draft, details={"buyerTaxId":"0001234"})), alpha))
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

different_draft = dict(draft, customerReference="Another reference")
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
    lambda: request(detail, "PUT", dict(update_request, draft=dict(draft, customerReference="Second editor")), second_alpha),
)
assert sorted(status for status, _ in updates) == [200, 409], updates
winner = next(data for status, data in updates if status == 200)
conflict = next(data for status, data in updates if status == 409)
assert conflict["currentRevision"] == winner["revision"]
assert expect(200, request(detail, token=alpha))["buyerName"] == winner["buyerName"]

own_requests = [{"requestId": str(uuid4()), "draft": draft} for _ in range(3)]
own_requests[2]["draft"] = dict(draft, buyerContactId=beta_buyer)
parallel_drafts = concurrent(
    lambda: request(draft_path, "POST", own_requests[0], alpha),
    lambda: request(draft_path, "POST", own_requests[1], second_alpha),
    lambda: request(draft_path, "POST", own_requests[2], beta),
)
assert {expect(201, response)["companyId"] for response in parallel_drafts} == {
    alpha_session["company"]["id"], beta_session["company"]["id"]
}
assert len({data["id"] for _, data in parallel_drafts}) == 3

contacts = prefix + "/contacts"
contact_id = str(uuid4())
contact_path = f"{contacts}/{contact_id}"
address = {
    "street": "Example Street", "street2": "Suite 2", "city": "Lahore",
    "state": "Punjab", "zip": "05400", "country": "Pakistan"
}
contact = {
    "name": f"Sample Contact {suffix}", "type": "Individual", "parentCompany": "Example Group",
    "title": "Dr", "jobPosition": "Purchasing lead", "address": address,
    "phone": "03200000000", "mobile": "03000000000", "email": "buyer@example.invalid",
    "website": "https://example.invalid", "tags": "sample, B2B", "ntn": "0000010",
    "buyerType": "Unregistered Distributor", "cnic": "00000-0000000-0", "strn": "00000000200",
    "advanceTax": "Demo advance tax", "furtherTax": "Demo further tax", "discountPercent": 2.125,
    "termsAndConditions": "Test terms",
    "relatedContacts": [{
        "type": "Invoice Address", "name": "Sample billing address", "title": "Ms", "jobPosition": "Billing",
        "phone": "04000000000", "mobile": "03100000000", "email": "billing@example.invalid",
        "address": address, "notes": "Use side entrance"
    }],
    "salesperson": "Test salesperson", "salesPaymentTerms": "30 days", "salesPaymentMethod": "Transfer",
    "salesPricelist": "Default (PKR)", "purchasePaymentTerms": "14 days",
    "purchasePaymentMethod": "Cheque", "fiscalPosition": "Demo position",
    "companyIdentifier": "000901", "reference": "Demo reference", "industry": "Demo industry",
    "bankAccounts": [{"accountNumber": "000012345", "bank": "Test bank", "sendMoney": True}],
    "invoiceSending": "by Email", "eInvoiceFormat": "EU Standard (Peppol Bis 3.0)",
    "peppolIdScheme": "0088", "eInvoiceEndpointId": "0000000010", "autoPostBills": "Never",
    "internalNotes": "Sample notes\nSecond line"
}
photo = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1uoAAAAASUVORK5CYII="
new_contact = {"expectedRevision": "00000000-0000-0000-0000-000000000000", "fields": contact, "photo": photo}
expect(403, request(contacts, token=admin))
expect(403, request(contact_path, "PUT", new_contact, reviewer))
expect(400, request(contact_path, "PUT", dict(new_contact, fields=dict(contact, address={})), alpha))
contact_creates = concurrent(
    lambda: request(contact_path, "PUT", new_contact, alpha),
    lambda: request(contact_path, "PUT", new_contact, second_alpha),
)
assert sorted(status for status, _ in contact_creates) == [200, 201], contact_creates
saved_contact = expect(200, request(contact_path, token=reviewer))
assert saved_contact["fields"] == contact and saved_contact["photo"] == photo
assert saved_contact["invoicedCount"] == 0
expect(404, request(contact_path, token=beta))
assert not expect(200, request(f"{contacts}?q={suffix}", token=beta))["items"]
assert expect(200, request(f"{contacts}?type=Individual&q={suffix}", token=alpha))["items"][0]["id"] == contact_id
assert not expect(200, request(f"{contacts}?type=Company&q={suffix}", token=alpha))["items"]

linked_draft = dict(draft, buyerName=contact["name"], buyerContactId=contact_id, details={
    "buyerTaxId": contact["ntn"], "buyerRegistrationType": contact["buyerType"]
}, lines=[dict(draft["lines"][0], hsCode="1234.0000", saleType="Test sale", uom="Pieces", taxRate=18)])
linked_request = {"requestId": str(uuid4()), "draft": linked_draft}
expect(400, request(draft_path, "POST", linked_request, beta))
linked = expect(201, request(draft_path, "POST", linked_request, second_alpha))
assert linked["buyerContactId"] == contact_id
confirmed = expect(200, request(f"{draft_path}/{linked['id']}/confirm", "POST",
                              {"expectedRevision": linked["revision"]}, second_alpha))
assert confirmed["valueIncludingSalesTax"] == 324.50
sandbox = f"{draft_path}/{linked['id']}/sandbox"
check = {"expectedRevision": confirmed["revision"]}
assert expect(200, request(sandbox, token=alpha))["count"] == 0
expect(403, request(sandbox, "POST", check, reviewer))
expect(404, request(sandbox, "POST", check, beta))
expect(409, request(sandbox, "POST", {"expectedRevision": linked["revision"]}, alpha))
feed = f"{draft_path}/{linked['id']}/feed"
file_path = feed + "/" + str(uuid4())
attachment = {"kind": "File", "body": "sample.pdf", "file": "JVBERi0="}
expect(404, request(feed, token=beta))
expect(403, request(file_path, "PUT", attachment, reviewer))
expect(400, request(file_path, "PUT", dict(attachment, body="../test.pdf"), alpha))
for _ in range(2):
    events = expect(200, request(file_path, "PUT", attachment, alpha))["events"]
    assert len(events) == 1 and events[0]["body"] == attachment["body"]
assert expect(200, request(file_path, token=reviewer)) == attachment["file"]
expect(404, request(file_path, token=beta))
for action in ("Note", "Message", "Follow", "Activity", "Unfollow"):
    entry = {"kind": action, "body": "Sample item"}
    if action == "Activity":
        entry["due"] = "2026-12-31"
    timeline = expect(200, request(feed + "/" + str(uuid4()), "PUT", entry, alpha))
    if action in ("Follow", "Unfollow"):
        assert timeline["following"] == (action == "Follow")
assert len(expect(200, request(feed, token=reviewer))["events"]) == 4
reports = prefix + "/workspace/reports/"
report_id = linked["id"].replace("-", "")[:12].upper()
for route in ("fbr-sales", "fbr-hs?detailed=true&hs=1234&fbrStatus=Draft"):
    report = expect(200, request(reports + route, token=alpha))
    row = next(row for row in report["rows"] if row[1] == report_id)
    assert row[2] == contact["name"] and row[17] == "324.50"
    assert all(r[1] != report_id for r in expect(200, request(reports + route, token=beta))["rows"])
expect(400, request(reports + "fbr-sales?start=2027-01-01&end=2026-01-01", token=alpha))
expect(200, request(reports + "fbr-hs", token=alpha))
expect(200, request(reports + "fbr-logs", token=alpha))
print("Passed: contact-only invoices, report detail, filters, and sandbox access controls.")
saved_contact = expect(200, request(contact_path, token=alpha))
assert (saved_contact["invoicedCount"], saved_contact["invoicedAmount"]) == (1, 324.50)
assert expect(200, request(f"{draft_path}?contactId={contact_id}&status=Confirmed", token=alpha))["items"][0]["id"] == linked["id"]

save_contact = dict(new_contact, expectedRevision=saved_contact["revision"])
contact_updates = concurrent(
    lambda: request(contact_path, "PUT", dict(save_contact, fields=dict(contact, name="First editor")), alpha),
    lambda: request(contact_path, "PUT", dict(save_contact, fields=dict(contact, name="Second editor")), second_alpha),
)
assert sorted(status for status, _ in contact_updates) == [200, 409], contact_updates
updated = next(data for status, data in contact_updates if status == 200)
assert expect(200, request(f"{draft_path}/{linked['id']}", token=alpha))["buyerName"] == contact["name"]
archive = dict(save_contact, expectedRevision=updated["revision"], fields=updated["fields"], archived=True)
archived = expect(200, request(contact_path, "PUT", archive, second_alpha))
assert archived["archived"] and archived["invoicedCount"] == 1
assert not any(row["id"] == contact_id for row in expect(200, request(contacts, token=alpha))["items"])
expect(400, request(draft_path, "POST", dict(linked_request, requestId=str(uuid4())), alpha))
restored = expect(200, request(contact_path, "PUT", dict(archive, expectedRevision=archived["revision"], archived=False), alpha))
assert not restored["archived"] and restored["photo"] == photo
expect(200, request(contact_path, "PUT", dict(archive, expectedRevision=restored["revision"]), alpha))

lookups = expect(200, request(prefix + "/invoices/lookups", token=alpha))
assert all(row["contactId"] and row["contactId"] != contact_id for row in lookups["customers"])
setup = prefix + "/invoices/setup"
product_id = str(uuid4())
product = {"id": product_id, "revision": empty_id, "kind": "Products", "values": {
    "Name": "Test product", "HS code": "0101.2100", "UOM": "Numbers, pieces, units",
    "FBR price": "100.50", "Sale type": "Goods at standard rate (default)", "Sales taxes": "18"
}}
expect(403, request(setup + "/" + product_id, "PUT", product, reviewer))
saved = expect(200, request(setup + "/" + product_id, "PUT", product, alpha))
assert saved["values"] == product["values"]
assert not any(row["id"] == product_id for row in expect(200, request(setup, token=beta)))
assert any(row["unitPrice"] == 100.50 for row in expect(200, request(prefix + "/invoices/lookups", token=alpha))["products"])
expect(409, request(setup + "/" + product_id, "PUT", dict(product, values=dict(product["values"], Name="Changed")), alpha))
for register in ["credits", "bills", "refunds"]:
    info = {"register": register, "documentType": "Credit Note" if register != "bills" else "Sale Invoice",
            "salesperson": "Example", "paymentReference": "Test", "deliveryDate": "2026-12-05", "checked": True}
    entry = dict(draft, details={"other": info}, lines=[dict(draft["lines"][0], options={"Packing":"Bag", "SRO":"Example"})])
    document = expect(201, request(draft_path, "POST", {"requestId": str(uuid4()), "draft": entry}, alpha))
    assert document["register"] == register and document["details"]["other"]["checked"]
    assert document["lines"][0]["options"]["Packing"] == "Bag"
    archive_path = f"{draft_path}/{document['id']}/archive"
    moved = expect(200, request(archive_path, "PUT", {"expectedRevision":document["revision"], "archived":True}, alpha))
    assert moved["archived"]
    assert all(row["id"] != document["id"] for row in expect(200, request(draft_path+"?register="+register, token=alpha))["items"])
    expect(200, request(archive_path, "PUT", {"expectedRevision":moved["revision"], "archived":False}, alpha))

expect(200, request(f"{admin_account_path}/{other['id']}/status", "PATCH", {"isEnabled": False}, admin))
expect(403, request(prefix + "/session", token=second_alpha))
print("Passed: company-bound sessions, unique user IDs, role checks, tenant isolation, draft totals,")
print("parallel saves, request deduplication, edit conflicts, and account deactivation.")
print("Passed: complete contact round trip, isolation, invoice linking, archive and restore, and multi-user edit conflicts.")
