#!/usr/bin/env python3
"""Phase 41B: builds the sanitized official-checkout package fixtures under fixtures/season-pass-checkout/.

Input: saved responses of the official accesso checkout's `POST .../api/request/getmerchantpackagelist`
for one checkout keyword each (the request the cf-ca.buy.sixflags.com package page answers from; one
read-only, anonymous request per keyword, no cart). Output: small JSON files keeping only the fields the
Season Pass renewal check reads — SERVICE.status/request_type and, per package, id, name, keyword,
package_class, season_pass_flag, season_pass_year and each customer type's id, name, active,
renewal_flag and retail_amount. Session ids, request tokens, client IP addresses, taxes, fees,
images and descriptions are removed. Variants are derived from the real responses.

Usage: python3 -I build_checkout_fixtures.py <gold.json> <prestige.json> <no-packages.json> <output-dir>
"""
import copy
import json
import sys

PACKAGE_KEEP = ["id", "name", "keyword", "package_class", "season_pass_flag", "season_pass_year"]
CT_KEEP = ["id", "name", "active", "renewal_flag", "retail_amount"]
SERVICE_KEEP = ["status", "request_type", "error_code", "error_msg"]


def as_list(value):
    if value is None:
        return []
    return value if isinstance(value, list) else [value]


def sanitize(response):
    service = response["SERVICE"]
    out = {k: service[k] for k in SERVICE_KEEP if k in service}
    packages = as_list((service.get("PS") or {}).get("P"))
    if packages:
        slim = []
        for package in packages:
            p = {k: package[k] for k in PACKAGE_KEEP if k in package}
            p["CT"] = [{k: ct[k] for k in CT_KEEP if k in ct} for ct in as_list(package.get("CT"))]
            slim.append(p)
        # Keep the live shape: one package is an object, several are an array.
        out["PS"] = {"P": slim[0] if len(slim) == 1 else slim}
    return {"SERVICE": out}


def customer(package, renewal):
    return next(ct for ct in package["CT"] if ct["renewal_flag"] == ("1" if renewal else "0"))


def write(out_dir, name, data):
    with open(f"{out_dir}/{name}", "w", encoding="utf-8") as handle:
        json.dump(data, handle, indent=1)
        handle.write("\n")


def main(gold_path, prestige_path, missing_path, out_dir):
    gold = sanitize(json.load(open(gold_path, encoding="utf-8")))
    prestige = sanitize(json.load(open(prestige_path, encoding="utf-8")))
    missing = sanitize(json.load(open(missing_path, encoding="utf-8")))
    assert gold["SERVICE"]["PS"]["P"]["name"] == "2027 Gold Pass", gold
    assert prestige["SERVICE"]["PS"]["P"]["name"] == "2027 Prestige Pass", prestige
    out = {"gold.json": gold, "prestige.json": prestige, "no-packages.json": missing}

    changed = copy.deepcopy(gold)
    customer(changed["SERVICE"]["PS"]["P"], renewal=True)["retail_amount"] = "99.00"
    out["gold-renewal-changed.json"] = changed

    mismatch = copy.deepcopy(gold)
    customer(mismatch["SERVICE"]["PS"]["P"], renewal=False)["retail_amount"] = "109.00"
    out["gold-new-price-mismatch.json"] = mismatch

    no_renewal = copy.deepcopy(gold)
    no_renewal["SERVICE"]["PS"]["P"]["CT"] = [customer(no_renewal["SERVICE"]["PS"]["P"], renewal=False)]
    out["gold-no-renewal.json"] = no_renewal

    two_renewals = copy.deepcopy(gold)
    extra = copy.deepcopy(customer(two_renewals["SERVICE"]["PS"]["P"], renewal=True))
    extra["id"] = "104"
    extra["retail_amount"] = "89.00"
    two_renewals["SERVICE"]["PS"]["P"]["CT"].append(extra)
    out["gold-ambiguous-renewal.json"] = two_renewals

    wrong_year = copy.deepcopy(gold)
    wrong_year["SERVICE"]["PS"]["P"]["season_pass_year"] = "2026"
    out["gold-wrong-year.json"] = wrong_year

    for name, data in out.items():
        write(out_dir, name, data)
    with open(f"{out_dir}/truncated.json", "w", encoding="utf-8") as handle:
        handle.write(json.dumps(gold)[:200])
    print("\n".join(sorted(list(out) + ["truncated.json"])))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4])
