#!/usr/bin/env python3
"""Phase 41B: builds the sanitized "named pass option" fixtures under fixtures/memberships-and-season-passes/.

In December 2026 the official https://www.sixflags.com/carowinds/memberships-and-season-passes page
renamed each tier card's one-time purchase option from "Season Pass" to the tier's own pass name
("Silver Pass", "Gold Pass", "Prestige Pass"), reordered the tier cards (Gold, Prestige, Silver) and
published a Silver Pass promotion ("FREE UPGRADE TO GOLD", checking out with a Gold Pass keyword).

Input: one saved copy of that official page (a single bounded GET). Output: small HTML files with the
same data shape as the Phase 25 fixtures (see build_fixtures.py, whose extraction and page helpers this
script reuses unchanged): only the pricing fields of the product_v2 tier documents are kept. Variants
are derived from the real documents so tests never need the network. The amounts are the captured
values, used only as fixture data — never as production constants.

Usage: python3 -I build_named_pass_fixtures.py <saved-live-page.html> <output-dir>
"""
import copy
import importlib.util
import os
import sys

_spec = importlib.util.spec_from_file_location(
    "phase25_fixtures", os.path.join(os.path.dirname(os.path.abspath(__file__)), "build_fixtures.py"))
_phase25 = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_phase25)

extract_products = _phase25.extract_products
page = _phase25.page
by_title = _phase25.by_title
option = _phase25.option


def main(live_path, out_dir):
    live = extract_products(open(live_path, encoding="utf-8").read())
    assert [p["guestFacingTitle"] for p in live] == ["Gold Tier", "Prestige Tier", "Silver Tier"], live
    assert [o["optionTitle"] for o in by_title(live, "Prestige Tier")["paymentOptions"]] == ["Membership", "Prestige Pass"], live
    out = {}

    out["named-pass-page.html"] = page(live)

    # The page as the app read it before the fix would be unchanged — no variant needed for that.
    # A later price change of the Prestige Pass only.
    price_change = copy.deepcopy(live)
    option(by_title(price_change, "Prestige Tier"), "Prestige Pass")["price"] = "$$259"
    out["named-pass-price-change-page.html"] = page(price_change)

    # The Prestige tier card is no longer published at all (a genuine absence, not a parse failure).
    out["named-pass-missing-prestige-page.html"] = page(copy.deepcopy([by_title(live, "Gold Tier"), by_title(live, "Silver Tier")]))

    # The Prestige pass option is renamed to something the app does not recognize.
    renamed = copy.deepcopy(live)
    option(by_title(renamed, "Prestige Tier"), "Prestige Pass")["optionTitle"] = "Prestige All-Access Bundle"
    out["named-pass-unrecognized-option-page.html"] = page(renamed)

    # The Silver card's pass option names a different tier — never read as either tier's price.
    mismatched = copy.deepcopy(live)
    option(by_title(mismatched, "Silver Tier"), "Silver Pass")["optionTitle"] = "Gold Pass"
    out["named-pass-mismatched-tier-page.html"] = page(mismatched)

    # The Prestige pass shown with a monthly frequency — never a one-time annual price.
    monthly = copy.deepcopy(live)
    option(by_title(monthly, "Prestige Tier"), "Prestige Pass")["priceFrequency"] = "/mo*"
    out["named-pass-shown-monthly-page.html"] = page(monthly)

    for name, content in out.items():
        with open(f"{out_dir}/{name}", "w", encoding="utf-8") as handle:
            handle.write(content)
    print("\n".join(sorted(out)))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
