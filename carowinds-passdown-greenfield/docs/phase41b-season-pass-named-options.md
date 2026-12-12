# Phase 41B — Season Pass retrieval for the renamed pass options

Status: implemented and committed locally (`85e3cce`, RC.16 close-out); owner confirmed on Windows that the Season Pass
and renewal pricing update works (`RC16-Phase41B2-LOCALTEST`, overall acceptance, §11). Not pushed, merged, tagged or released.

| | |
|---|---|
| Branch | `feature/admissions-placement` |
| Starting commit | `8a8ecc2` (Phase 41A follow-up record; the brief named `841f0de`, which Phase 41A's commits have since moved past) |
| Ending commits | `85e3cce` (committed in the RC.16 close-out, 2026-12-11; content as validated and packaged in `RC16-Phase41B2-LOCALTEST`) |
| Reviewed source baseline | `8a8ecc2` + this phase's changes |
| Dirty-tree caveats | `docs/phase38a-github-repository-file-audit.md` was already staged before this phase, is unrelated and was left untouched and uncommitted |
| Authorization | Owner report (via the coordinating session, 2026-12-11): "On Windows, Prestige Pass no longer appears in the full Passdown preview" — repair Season Pass pricing retrieval for the combined official page. Follow-up (owner, in this session, 2026-12-11): read renewal prices from the official checkout, one small request per pass ("Yes, add it") — §10 |
| Release status | `v0.1.0-rc.15` is the latest published prerelease; source `<Version>` stays `0.1.0-rc.15`; the next release ships as rc.16; nothing published, signed, tagged, pushed or merged |
| Database schema / sync formats | Unchanged: SQLite schema 18, sync envelope 1, draft payload 4, finalized snapshot 2; no new file or preference |

## 1. Scope

Repair how the Season Passes source reads the official combined page
`https://www.sixflags.com/carowinds/memberships-and-season-passes`, so that the Silver, Gold and Prestige
passes are verified again and a verified Prestige Pass can be selected and printed on the full Passdown.
Not changed: Products & Pricing layout, the full Passdown PDF and its three templates, Print Shows, the
database, Personal Sync, History snapshots, the source URL, the request count and every other source.

## 2. Root cause

Investigated in the order the brief asked for.

| Step | Finding |
|---|---|
| Retrieval | Unchanged and working: one plain GET of the approved official URL returns HTTP 200 and the page's embedded tier data (three `product_v2` documents). |
| HTML/data parsing (`PassTierPageParser`) | Unchanged and working: all three tier cards (Gold, Prestige, Silver — a new order) and all six purchase options are read. |
| **Name matching (`PassOfferInterpreter`)** | **The defect.** Each card's one-time option used to be titled "Season Pass"; the page now titles it with the tier's own pass name — "Silver Pass", "Gold Pass", "Prestige Pass". The interpreter only recognized titles containing "Season Pass" or "Membership", so it skipped every pass option ("unrecognized purchase option … was ignored"). The Memberships were still read. |
| Price qualification / validation | Not reached for the passes (they were skipped before it). |
| Caching / reconciliation | The check still counted as a successful verification (it verified the Memberships), so under the normal missing-product rule every Season Pass was marked "pending" after one check and **retired** after the second. Retired products are not offered on the Passdown. |
| PDF filtering | Correct: it prints only active, included, exportable Season Pass rows — so a retired Prestige Pass could not print. |

All three passes were affected the same way; the owner noticed Prestige. The approved domain rules were
followed throughout: the only URL requested is the approved official page (`SeasonPassCatalogSource.PageUrl`,
unchanged), and the repository guards that check the official-source allowlist pass.

**Reproduction:** six sanitized fixtures built from one saved copy of the official page (December 2026) by
`tools/research/memberships-season-passes/build_named_pass_fixtures.py` (only pricing fields kept; no images,
descriptions or personal data). Run against the original interpreter, 18 of the 22 new retrieval tests fail —
for example, the combined page yields no Silver, Gold or Prestige pass, and a Prestige Pass that was verified
before is retired after two checks. All 22 pass with the fix.

## 3. Corrected behavior

`src/Carowinds.Passdown.Infrastructure/Retrieval/Sources/PassOfferInterpreter.cs` only:

- **Named pass options.** An option titled "<Tier> Pass" (or "<Tier> Season Pass") on that tier's own card is
  that tier's Season Pass; "Season Pass" and "Membership" are read as before. Its new-purchase price is read
  from its own price field as before; the crossed-out amount stays the reference price only.
- **No cross-tier reading.** A title that names a different tier from its card (for example "Gold Pass" on the
  Silver card) is never read as either tier's price.
- **Silver-to-Gold promotion.** The Silver Pass ($95 in the fixture, "FREE UPGRADE TO GOLD", checking out with a
  Gold Pass keyword) is recorded only as the Silver Pass at its own published price. No Gold product or price is
  derived from it; the Gold Pass comes only from the Gold card. The promotion is noted in the check's technical
  detail. Silver and Gold remain two products even at the same price. The season year still comes from the
  checkout keyword's year (2027 for both), as before, so the existing Silver identity continues.
- **Renewals stay separate.** A renewal amount is recorded only when the page publishes a renewal line
  ("Renewals Just $239" → the Prestige renewal offer); a savings line ("Save $14") is never a renewal. Renewals
  are never printed in the Season Pass section.
- **Memberships stay monthly.** A Membership amount is only a monthly rate (with its initiation fee separate);
  a pass shown with a monthly frequency is never used as an annual price (kept unconfirmed instead).
- **Last-known-good when the page changes again.** If a tier card publishes a purchase option the app cannot
  classify, that tier's Season Pass (and, if no Membership was recognized on the card, its Membership) keeps
  its last verified values — the check is reported as "Partially verified", and the product is not counted
  missing. A tier card that is genuinely gone still follows the normal two-check retirement rule.

Identities are unchanged (for example `SeasonPasses:pass-offer:carowinds|prestige|season-pass|new-purchase|2027`),
so price history, manual overrides, Include choices and source timestamps continue. A pass retired by the defect
is **reactivated** by the next successful check under its existing identity (pass-offer key or legacy key), with
its history intact and no duplicate row.

Expected owner-visible effect after the first Check Online (or the daily check) on the fixed build: Silver,
Gold and Prestige Season Passes show again in Products & Pricing; with Season Passes included, all three print
on the full Passdown; the source line reads "Verified 3 Season Passes, 1 renewal offer, 2 Memberships (1 not
available)" plus the official fee note. (Superseded by §10: the Gold renewal now comes from the official checkout, so
the line reads "Verified 3 Season Passes, 2 renewal offers, 2 Memberships (1 not available)".)

## 4. Changes

| File | Change |
|---|---|
| `src/Carowinds.Passdown.Infrastructure/Retrieval/Sources/PassOfferInterpreter.cs` | Named pass options, cross-tier guard, promotion diagnostic, unclassified-option last-known-good |
| `fixtures/memberships-and-season-passes/named-pass-*.html` (6) | Sanitized official-page fixtures: current page, price change, Prestige missing, unrecognized option, mismatched tier, pass shown monthly |
| `tools/research/memberships-season-passes/build_named_pass_fixtures.py` | Fixture builder (reuses the Phase 25 builder's extraction) |
| `tests/…Infrastructure.Tests/Retrieval/Sources/Phase41BNamedPassOptionSourceTests.cs` | 14 adapter contract tests |
| `tests/…Infrastructure.Tests/Retrieval/Sources/Phase41BNamedPassReconciliationTests.cs` | 8 real-SQLite reconciliation/history tests |
| `tests/…Application.Tests/Associate/Phase41BPrestigeSelectionTests.cs` | 4 workspace tests (selection, sections, overrides, reactivation) |
| `tests/…Ui.Tests/Phase41BPrestigePassdownPdfTests.cs` | 8 real-PDF tests (all three templates, Daily Admission, Fast Lane, Shows, Print Shows) |
| `src/Carowinds.Passdown.Infrastructure/Retrieval/Sources/SeasonPassCheckoutRenewals.cs` (§10) | New: official-checkout renewal check per pass keyword |
| `src/…/Retrieval/Sources/SeasonPassCatalogSource.cs` (§10) | Runs the renewal check after interpreting the page; "could not be checked" note |
| `fixtures/season-pass-checkout/*.json` (9) + `tools/research/memberships-season-passes/build_checkout_fixtures.py` (§10) | Sanitized checkout answers (Gold, Prestige, no packages) and derived variants |
| `tests/…Infrastructure.Tests/TestSupport/SeasonPassFakeHttpClient.cs` (§10) | Answers the page GET and each checkout POST separately |
| Five existing Season Pass test setups (§10) | Switched to that stand-in so the checkout request gets a checkout answer; one Phase 25 test now states that neither page nor checkout publishes the renewal |
| `AGENT_BUILD_SPEC.md` §6.1, `docs/architecture/retrieval-and-refresh.md` (§10) | Approved renewal source; request volume |
| `docs/retrieval/catalog-source-inventory.md`, `docs/architecture.md` | Current-state notes |

## 5. Test coverage (requested list)

| Requested | Tests |
|---|---|
| Combined page structure | `CombinedPage_IsVerified_WithEveryPassAndMembershipOfferExactlyOnce`, `CombinedPage_KeepsTheEstablishedPassIdentities…` |
| Silver/Gold same-price promotion | `SilverAndGold_AreSeparateProducts…`, `SilverUpgradePromotion_IsRecordedAsADiagnostic…`, `APassOptionNamingAnotherTier…` |
| Prestige retrieval | `PrestigePass_IsItsNewPurchaseAnnualPrice…`, `Phase25Install_ContinuesUnderTheSameIdentities…` |
| Membership vs annual pass | `Memberships_AreMonthlyRates…`, `APassShownAsAMonthlyAmount_IsNeverAnAnnualPrice` |
| Renewal vs new purchase | `PrestigePass_IsItsNewPurchaseAnnualPrice_WithTheRenewalAsASeparateOffer`, `APassWithoutAPublishedRenewalLine…`, `ARenewalNoLongerPublished…` |
| Price changes | `APriceChange_IsReadFromTheChangedPage`, `APriceChange_AppendsOneNewInterval…` |
| Missing products, unavailable source | `ATierNoLongerPublished…`, `ATierGenuinelyGone…`, `AnUnavailableSource_IsAnErrorWithoutAPayload` (503/404), `AnUnavailableSource_ChangesNothing` |
| Last-known-good retention | `AnUnrecognizedPassOption_KeepsThatTiersPassAsLastKnownGood…`, `AnUnrecognizedOrMonthlyPassOption_KeepsThePrestigePassLastKnownGood…`, `APassRetiredByTheMisreadPage_IsReactivated…`, `ALegacyKeyedPrestigeRetired…ComesBackUnderItsLegacyIdentity` |
| Manual overrides | `AManualOverrideAndExclusion_StayOnThePrestigePass…`, `ARetiredPrestigePass…ReturnsWithItsOverride…` |
| All three PDF styles | `SeasonPassesIncluded_PrintsSilverGoldAndPrestige…` (Classic, Modern, Compact) |
| Season Pass selection and inclusion | `VerifiedPrestigePass_IsASelectableSeasonPassRow…`, `SeasonPassesSection_HoldsExactlyTheThreeNewPurchasePasses…`, `APrestigeRowSwitchedOff_IsLeftOut…` |
| No regression to Daily Admission, Fast Lane, Shows, Print Shows | `OtherSections_StillPrint_WithOrWithoutSeasonPasses` (three templates), `PrintShows_PrintsTheShow_AndNeverASeasonPassOrMembership`, plus the full deterministic suite |

## 6. Validation

| Check | Result |
|---|---|
| Deterministic partitions (`build-and-test` skill) | 6,984 passed, 0 failed after §10 (6,970 before it; §7) |
| Repository guards | 31 passed, 0 failed |
| Clean Release build | `dotnet build CarowindsPassdown.slnx -c Release --no-incremental`: 0 warnings, 0 errors |
| Release-package test (`RealReleaseZip`) | 32 passed, 0 failed for each package (with the guards; §8) |
| Live website tests | Not run (opt-in). The official page was fetched once, read-only, to build the fixtures. |
| Windows validation | NOT EXECUTED when this record was written; overall owner acceptance recorded later (§11) |

## 7. Test results

Run on macOS (not Windows evidence), `-c Release --filter "Category!=LiveSmoke"`, after the clean build:

| Partition | Passed | Failed |
|---|---|---|
| Domain | 504 | 0 |
| Application | 1,608 (+4) | 0 |
| Infrastructure | 1,558 (+36; 1,544 before §10) | 0 |
| Documents | 715 | 0 |
| UI mixed (excluding the six real-window classes) | 2,323 (+8) | 0 |
| `OperationsCalendarViewTests` | 35 | 0 |
| `Phase15ERealWindowLayoutTests` | 165 | 0 |
| `RealWindowStartupTimingTests` | 2 | 0 |
| `SpellCheckNavigationLifecycleTests` | 7 | 0 |
| `Phase21DMathEditorWindowTests` | 4 | 0 |
| `Phase33PreviewWindowTests` | 63 | 0 |
| **Total** | **6,984** | **0** |

The previous total was 6,936 (Phase 41A follow-up); the first run added 34 tests (6,970), §10 added 14 more (6,984). No pre-existing or intermittent
failures occurred. No new real-window class was added.

## 8. Windows local-test package

| | |
|---|---|
| Label | `RC16-Phase41B-LOCALTEST` (new folder; every earlier package untouched) |
| Version shown in the app | `0.1.0-rc.16-LOCALTEST.phase41b` |
| ZIP | `artifacts/local-test/RC16-Phase41B-LOCALTEST/LOCAL-ONLY-RC16-Phase41B-LOCALTEST-win-x64.zip` |
| SHA-256 | `99a4c1137ed71568b4b2b1616545dbb37e952fe45d8e40ff36f5d5ccc29c102c` |
| Size | 73.8 MB ZIP, 164.7 MB extracted, 308 files |
| Command | `pwsh` 7.6.10: `Build-PortableRelease.ps1 -LocalTestLabel RC16-Phase41B-LOCALTEST -LocalTestVersion 0.1.0-rc.16-LOCALTEST.phase41b` |

Checks after the build: the script's release validation passed for the folder and the ZIP. `CAROWINDS_RELEASE_ZIP=<zip>`
with the `RealReleaseZip` and `RepositoryGuards` filters: 32 passed, 0 failed. The sorted SHA-256 listing of the 42
files under `artifacts/releases` is identical before and after the build, as is the listing of all 7,423 files under
`artifacts/releases` and `artifacts/local-test` excluding the new folder. The package is LOCAL-ONLY: unsigned, not a
release, not published.

**Superseding package (with §10):**

| | |
|---|---|
| Label | `RC16-Phase41B2-LOCALTEST` (new folder; `RC16-Phase41B-LOCALTEST` and every earlier package untouched) |
| Version shown in the app | `0.1.0-rc.16-LOCALTEST.phase41b2` |
| ZIP | `artifacts/local-test/RC16-Phase41B2-LOCALTEST/LOCAL-ONLY-RC16-Phase41B2-LOCALTEST-win-x64.zip` |
| SHA-256 | `9e97506116893ea433e70f4abbcb0adaaf05d51b32183e7505e4209d69bd30fe` |
| Size | 73.8 MB ZIP, 164.7 MB extracted, 308 files |

Built after the 6,984-test run and a clean Release build (0 warnings, 0 errors). Release validation passed;
`RealReleaseZip` + guards 32 passed, 0 failed; the 42 `artifacts/releases` files and all 7,989 other files under
`artifacts/releases` and `artifacts/local-test` (excluding the new folder) are byte-identical before and after.
**Test this package on Windows**, not the first one.

## 9. Windows checklist for the owner

1. Close any running copy. Extract `RC16-Phase41B2-LOCALTEST` (§8) to a new folder and start Carowinds Operations from it.
2. Products & Pricing → Check Online (or wait for the daily check). Season Passes should show **Silver**,
   **Gold** and **Prestige** Season Pass — 2027 with the official prices; Memberships stay in their own group.
3. If the Prestige Pass was missing before, it should now be back, with its earlier Price History and any price
   override or Include choice you had set.
4. Passdown → turn **Season Passes** on in Include in Passdown. Prestige (and Silver/Gold) should appear in the
   preview. Try Classic, Modern and Compact.
5. Turn one pass off in Products & Pricing; it should leave the preview. Turn it back on.
5a. In Products & Pricing, Gold and Prestige should each show a renewal offer (Gold $95, Prestige $239 on
   2026-12-11, or whatever the official checkout shows that day); the renewal never appears on the PDF.
6. Confirm Daily Admission, Fast Lane and Shows still print as before, and Print Shows still shows only shows.
7. Tell me "accepted", or what looked wrong.

## 10. Follow-up: renewal prices from the official checkout (owner-approved)

**Owner input (2026-12-11):** the Gold renewal is still sold — the official checkout package page
`cf-ca.buy.sixflags.com/packageDetails/10098144/keyword/WinterGoldSP2027` lists "Regular - Renewal $95.00" and
"Regular - New $95.00" — prices change over time, and Prestige's renewal differs from its new price. Asked whether
a whole-catalog download (about 2 MB) could be avoided, a per-keyword request (about 3.5 KB) was found; the owner
approved it ("Yes, add it").

**Behavior:** after reading the page, the source asks the checkout's API
(`POST https://ecomm.api.cf.accessoticketing.com/api/request/getmerchantpackagelist`, the host and storefront
headers the dated sources already use; no cart, session or sign-in) once per verified pass keyword whose keyword
names its own tier — today `WinterGoldSP2027` and `WinterPrestigeSP2027`; the Silver Pass (keyword names the Gold
Pass) is never checked. From the answer it reads the package's customer types (`renewal_flag`, `retail_amount`).

| Situation | Result |
|---|---|
| One matching 2027 Season Pass package, its "New" price equals the page, one renewal price | Renewal offer at that price (Gold: $95); a page line with the same price stays as is |
| Checkout sells no renewal, page shows none | No renewal offer (normal two-check absence rule) |
| Checkout "New" price ≠ page price, two renewal prices, or page and checkout renewal prices differ | Renewal kept at its last verified price; "Partially verified" |
| Checkout unreachable, error, no matching package, unreadable answer | Renewal kept at its last verified price (only if the page shows none); "Renewal prices could not be checked at the official checkout" appended; the source stays Verified |
| Page cannot be read | No checkout request at all |

Nothing from the checkout is stored except the renewal price (as before, in the catalog and Price History);
renewals still never print on the Passdown. Request volume: two extra POSTs (about 7 KB) per Season Pass check.

**Tests added:** 9 adapter tests (14 cases with inline data) and 2 real-SQLite tests; one Phase 41B test replaced
by a stronger one (the Gold renewal continues 89 → 95 → 99 under its existing identity) plus an absence test when
no source sells it. Five existing setups switched to the two-request stand-in; their assertions are unchanged
except the Phase 25 "no renewal published" case, which now states that neither the page nor the checkout publishes it.

## Documentation maintenance

**Product specification:** Updated

`AGENT_BUILD_SPEC.md` §6.1: the owner-approved renewal source (§10). The rest of the fix restores existing
requirements (official-only data, last-known-good retention, the Membership/Season Pass distinction and printable
Season Pass export eligibility: §6, §7, §11, §22).

**Architecture documentation:** Updated

`docs/architecture.md` (Phase 41B paragraph), `docs/architecture/retrieval-and-refresh.md` (Season Pass requests),
`docs/retrieval/catalog-source-inventory.md` (Phase 41B addendum). No project, dependency, DI, schema, sync, PDF or
UI architecture change.

## Known limitations and follow-ups

- The season year of a pass still comes from its checkout keyword. If the official page ever publishes a pass
  whose keyword has no year, it would be a new identity (as in Phase 25); this has not happened.
- The Silver Pass promotion is kept as a technical note only; showing it to associates would be a separate
  product decision.
- Headless PDF tests are not Windows evidence; Windows acceptance is overall only (§11).

## 11. Owner Windows acceptance (added 2026-12-11, RC.16 close-out)

The owner confirmed that the Season Pass and renewal pricing update works on Windows, using `RC16-Phase41B2-LOCALTEST`
(SHA-256 `9e97506116893ea433e70f4abbcb0adaaf05d51b32183e7505e4209d69bd30fe`, re-verified on disk). Recorded as
**overall owner acceptance**; the §9 checklist was not reported item by item, so no individual step is recorded as
passed. The working-tree changes were committed unchanged as `85e3cce`. Recorded in the RC.16 development close-out (`docs/rc16-development-closeout.md`).
