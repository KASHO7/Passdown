# Carowinds Operations — Product Specification

## 1. Purpose and authority

This document defines the approved product requirements, functionality, business rules, user experience, operational constraints, and acceptance criteria for Carowinds Operations.

Carowinds Operations was originally developed as Carowinds Passdown under the internal project namespace `Carowinds.Passdown`.

The application is now an established Windows desktop product. Development must preserve existing functionality, user data, compatibility, and approved operational behavior.

### Documentation hierarchy

- `AGENT_BUILD_SPEC.md` — authoritative product requirements and acceptance criteria.
- Development instructions — `docs/architecture.md`, its subsystem guides and the phase record template. Claude Code instruction files (`CLAUDE.md`, the `.claude` folder) are kept locally by the developer and are not tracked in the repository (owner decision, 2026-12-11, RC.16 close-out); no build, test, guard or release step depends on them.
- `docs/architecture.md` — current implemented architecture.
- `docs/architecture/` — detailed subsystem architecture.
- Phase records — historical implementation decisions and validation evidence.
- Release records — release identity, compatibility, and validation evidence.
- Production source and tests — evidence of actual implementation.

Explicitly approved later product decisions supersede conflicting historical requirements.

Implementation behavior does not automatically establish a new product requirement. Discrepancies between approved requirements, documentation, and implementation must be investigated.

Do not silently change product requirements to match accidental implementation behavior.

---

## 2. Product objective

Carowinds Operations is a professional, local-first desktop application supporting Carowinds Admissions operational preparation, communication, and historical reference.

The application enables employees and managers to:

- View official park operating information.
- Review operating schedules and events.
- Prepare date-specific Associate Passdowns.
- Review official products and pricing.
- Maintain operational notes.
- Generate, preview, print, and save professional operational documents.
- Access finalized historical Passdowns.
- Synchronize supported operational information between personal devices when explicitly enabled.
- Receive verified application updates.

The application must remain approachable for nontechnical employees while providing reliable operational information and efficient workflows.

The application must not require an external custom server, artificial intelligence service, OpenAI account, or administrator access for normal operation.

---

## 3. Intended users and operating environment

### 3.1 Users

Primary users:

- Carowinds Admissions managers.
- Admissions supervisors.
- Operational leadership.
- Associates responsible for preparing or reviewing daily operational information.

The interface must not assume technical knowledge.

Use clear operational terminology rather than implementation terminology.

### 3.2 Platform

- Target platform: Windows 11 x64.
- Native desktop application.
- Portable, self-contained distribution.
- No administrator permissions required for normal operation.
- No separately installed runtime required for normal portable distribution.
- No mandatory company account or external service account.
- No required AI integration.

### 3.3 Offline operation

The application must remain usable without an internet connection.

Offline capabilities include:

- Opening the application.
- Viewing previously cached official information.
- Creating and editing Passdown drafts.
- Managing local operational notes.
- Accessing finalized history.
- Generating PDFs from available information.
- Printing and saving documents.

Internet access is required for online functionality such as official data retrieval and application update discovery, but must not be required for ordinary local workflows.

---

## 4. Product scope

### 4.1 Active product areas

The application includes:

1. Dashboard.
2. Operations Calendar.
3. Associate Passdown.
4. Products and Pricing.
5. Operational Notes.
6. Finalized Passdown History.
7. Personal Sync.
8. Settings.
9. PDF Preview and Document Output.
10. Application Updates.
11. Morning Message (the team-lead Teams message, its own navigation section since RC.19; §24) — approved 2026-12-10, see §4.4.
12. Admissions Placement (placement planning by day and week with an overview, and location operating rules; its own navigation section; §24A) — approved 2026-12-10, redesign approved the same day, Phase 40C refinement approved 2026-12-11, see §4.4.

Some capabilities are integrated into other workspaces rather than exposed as independent navigation destinations.

### 4.2 Deferred functionality

The Manager Passdown workflow remains deferred.

Do not implement Manager Passdown functionality without explicit product-owner authorization.

Do not create placeholder Manager navigation, views, view models, forms, or PDF templates.

Preserve existing compatibility infrastructure where required.

### 4.3 Retired functionality

The Phase 29–30 Morning Message Builder (its composer, formatted copy, local files and Morning Message synchronization) is retired (rollback of 2026-10-23).

Do not restore that implementation, its local files or its synchronization channel without explicit authorization.

The product owner approved a new Morning Message on 2026-12-10 (§24.1). It is a new implementation, not a restoration of the retired one, and its approval does not reactivate Morning Message synchronization.

Preserve compatibility safeguards required for existing installations and historical files.

### 4.4 Approved, not yet implemented

Weather information (§6.6) is approved by the product owner (2026-11-27, recorded in `docs/phase37a-weather-source-architecture-plan.md`). It is not active functionality until an implementation milestone delivers it and that milestone is validated and approved for release. Do not describe it as available before then. Status (2026-11-28): implemented, Windows-accepted as part of the integrated Phase 37E2 test build and released in RC.15 (`0.1.0-rc.15`, GitHub prerelease published 2026-11-28; `docs/releases/rc15-release-preparation.md` §21) (§6.6).

The Morning Message (§24) is approved by the product owner (2026-12-10). It is not active functionality until its implementation is validated on Windows, accepted by the product owner and released. Do not describe it as available before then. Status (2026-12-11): implemented on `feature/admissions-placement`, owner-accepted on Windows overall in local test builds, and released in RC.16 (`0.1.0-rc.16`, GitHub prerelease published 2026-12-12 UTC; `docs/releases/rc16-release-preparation.md` §21).

Admissions Placement (§24A) is approved by the product owner (2026-12-10). The same condition applies. The owner may still decide not to keep it; `checkpoint/pre-admissions-placement` marks the source state without it. Status (2026-12-11): implemented on `feature/admissions-placement`, owner-accepted on Windows overall in local test builds, and released in RC.16 (`0.1.0-rc.16`, GitHub prerelease published 2026-12-12 UTC; `docs/releases/rc16-release-preparation.md` §21).

Guest Shows printing (§12.1) is approved by the product owner (Phase 41A brief "Guest-Friendly Daily Shows Printing", 2026-12-11) as an RC.16 development feature. The same condition applies: it is not active functionality until it is validated on Windows, accepted by the product owner and released. Status (2026-12-11): implemented on `feature/admissions-placement`, owner-accepted on Windows overall in local test builds, and released in RC.16 (`0.1.0-rc.16`, GitHub prerelease published 2026-12-12 UTC; `docs/releases/rc16-release-preparation.md` §21).

---

## 5. Core operational principles

The following requirements apply throughout the application:

- Never invent official information.
- Never silently substitute another operating date.
- Never present marketing prices as confirmed exact-date prices.
- Never overwrite verified cached information because a retrieval attempt failed.
- Never overwrite official cached values with manual draft edits.
- Never trigger online retrieval merely because the selected date changes.
- Never silently discard manual user entries. Typed text that isn't saved is asked about before it would be lost (§18.4).
- Never silently resolve conflicting synchronized edits.
- Never modify finalized historical Passdowns.
- Never sacrifice operational accuracy for visual appearance.
- Never present planned or unverified functionality as completed.

When information is unavailable or uncertain, communicate that uncertainty clearly and preserve available verified information.

---

## 6. Official data retrieval

### 6.1 Official sources

Use public, official Carowinds and Six Flags sources.

Supported operational data may include:

- Park operating hours.
- Operating dates and closures.
- Entertainment schedules.
- Special operating events.
- Daily admission products.
- Fast Lane products.
- Seasonal and haunted-attraction products.
- Season Passes.
- Memberships.
- Renewal offers.
- Promotions.
- Add-ons.
- Season Pass add-ons.
- Current Deals.
- Pass Perks.
- Other explicitly approved official operational information.

Do not use third-party ticket websites, search-engine snippets, unofficial estimates, or fabricated fallback values.

Approved 2026-12-11 (owner decision, Phase 41B): a Season Pass renewal price may also be read from the official Six Flags checkout's public package information for the checkout keyword the official Memberships & Season Passes page links that pass to (one small anonymous request per pass; no cart, sign-in or purchase step). The official page remains the source of which passes exist and of their new-purchase prices; a checkout answer is used only when its new-purchase price matches the page, and a checkout that cannot be read keeps the last verified renewal price.

Approved exception: weather information comes from the U.S. National Weather Service (§6.6). That exception covers weather only. It does not widen the Carowinds/Six Flags source requirement for ticket pricing, operating schedules, shows, promotions, Pass Perks, or any other park-specific official information.

Official source URLs and structures may change. The application must tolerate individual source failures without losing unrelated operational functionality.

### 6.2 Retrieval strategy

Prefer official structured HTTP/API responses, followed by direct official HTML retrieval where appropriate.

Browser automation is not an active product requirement.

Do not reintroduce Playwright, Chromium, or other browser automation dependencies without an approved technical justification.

Do not use private credentials, bypass authentication, submit payment information, or interact with purchase flows beyond the public retrieval requirements.

### 6.3 Retrieval status

Maintain explicit distinctions between:

- Verified.
- Closed.
- NotPublished.
- Unavailable.
- Error.
- Stale.

Presentation wording may use approved user-friendly equivalents.

An unavailable, unpublished, stale, or failed result must not be presented as currently verified.

An official closure must not be inferred merely because information could not be retrieved.

### 6.4 Source evidence

Retain appropriate source evidence, including:

- Source identity.
- Official source URL.
- Requested operating date, where applicable.
- Confirmed operating date, where applicable.
- Verification timestamp.
- Result status.
- Relevant result details.
- Retrieval strategy.
- Sanitized technical diagnostics.

Present understandable freshness and verification information to users.

Detailed technical errors belong in diagnostic infrastructure rather than ordinary operational workflows.

### 6.5 Exact-date verification

Date-specific information must be verified for the requested operating date.

Reject results that silently fall back to today, a default date, or another operating date.

A starting-at marketing price is not an exact-date price.

Do not treat a successfully retrieved response as valid for the requested date without appropriate verification.

### 6.6 Weather information

Status: approved; released in RC.15 (2026-11-28, prerelease) (§4.4). Implemented locally: the Dashboard summary (Phase 37C, `docs/phase37c-dashboard-weather-integration.md`), the Passdown PDF Weather Outlook (Phase 37F, `docs/phase37f-compact-pdf-weather-outlook.md`), and the Calendar selected-date forecast and the Settings control for the Weather Outlook preference (Phase 37D, `docs/phase37d-calendar-weather-settings-integration.md`). The product owner accepted the integrated Phase 37E2 Windows test build (2026-11-28) and authorized RC.15 release preparation (`docs/releases/rc15-release-preparation.md`); the owner then authorized publication, and RC.15 was published as a GitHub prerelease on 2026-11-28 (record §21); the owner reported a successful genuine RC.14 → RC.15 Windows in-app update (record §22). Authority: the product owner's approved specification amendment of 2026-11-27, recorded in `docs/phase37a-weather-source-architecture-plan.md`, which also holds the source research and architecture plan.

**Source.** Carowinds Operations may retrieve and display publicly available weather forecasts, observations, and official weather alerts from the U.S. National Weather Service (NWS/NOAA). NWS is an explicitly approved source for weather information and the primary provider for the initial implementation.

**Location.** Weather information is associated with Carowinds' fixed geographic location, with appropriate coverage of both the North Carolina and South Carolina portions of the property. Official alerts must reflect NWS geographic applicability for both portions. Never use the computer's location, GPS, or a location permission. Coverage uses two fixed reference points inside the property, one in North Carolina and one in South Carolina; their coordinates and NWS alert applicability must be verified before weather retrieval is enabled, and an unverified coordinate must never be treated as accepted (owner decision D8, 2026-11-27).

**Presentation and integrity.** Weather data must be:

- Attributed to its source.
- Timestamped.
- Cached responsibly, respecting the provider's caching guidance and avoiding unnecessary requests.
- Clearly labelled as an observation, a forecast, or an active official alert, and clearly marked when stale or unavailable.

A station observation is not a measurement taken at the park and must be identified by its station and time. A forecast value must never be presented as a current observation. A failed retrieval must not replace previously retrieved weather with fabricated or empty values. An expired alert must never be presented as active. Weather must not be shown for dates outside the provider's available forecast, and current weather must not be presented as a historical observation.

**Informational only.** Weather information must not automatically determine park closures, ride operations, lightning clearance, or other operational safety decisions. It does not replace official warning channels or established park procedures, and the application must not present itself as an emergency-warning or continuous-monitoring system.

**Initial scope.** A compact Dashboard summary (§8) and forecast details for the Calendar's selected date (§9). Date selection and navigation remain local operations (§7.1).

**Passdown PDF Weather Outlook.** Approved by the product owner on 2026-11-27 (brief "Phase 37F — Compact, Park-Hours-Aware PDF Weather Outlook", which also withdrew the PDF alert example of its single-day mock-up). Newly generated Associate Passdown PDFs (§15) may include a compact, informational forecast summary:

- It describes the selected Passdown date's effective park operating hours (official hours, or the manual or private-buyout hours that apply), in Eastern time, including hours that end after midnight. When the PDF is created after the park has opened, it covers the rest of the hours and says which period it covers.
- It may show: a small "Weather" label, one vector icon (never an emoji), the lowest and highest hourly forecast temperature over those hours, the dominant forecast condition, the highest hourly precipitation probability (labelled "up to", never as the chance of rain for the whole day), the approximate time precipitation becomes more likely only when the hourly forecast shows a clear rise ("possible after"), and a small NWS attribution with the forecast's issue time (or its retrieval time, labelled as such, when NWS gives none). A value the forecast does not give for every covered hour is left out; nothing is estimated or invented.
- It never shows NWS watches, warnings, advisories, alert badges, banners or expiry times, station observations, radar or graphs. Active alerts remain the Dashboard's responsibility.
- It is omitted, without reserving space, when the date has no effective park hours (closed or not checked; no other period is substituted), when no hourly forecast is cached, when the forecast was retrieved more than three hours earlier, when the hours have ended, or when the hourly forecast does not cover every remaining operating hour (beyond the NWS horizon or a gap). Weather never prevents a PDF from being created.
- It fits the existing header of each template (Classic, Modern, Compact) without adding a row, a page or header height; when even its most compact form does not fit, it is omitted. It reads in black and white.
- Each generation uses one immutable weather summary captured with the rest of the document for that document's own date; creating, previewing, printing or saving a PDF never requests weather, and a weather refresh can never change a document already being generated. A weather update alone does not redraw a preview already on screen: Print, Save PDF and Create PDF use the latest cached weather, so they can include newer weather than the preview showed a moment earlier, and the preview then shows the document just printed or saved. Output is never older than the preview and never another date's weather. The RC.15 release notes state this (owner decision D-2, Phase 37E, 2026-11-28, `docs/phase37e-integrated-weather-pricing-release-readiness.md`).
- Weather is not added to drafts, Personal Sync, finalized snapshots or the database. Finalized PDFs keep their stored bytes; scheduled finalization, which runs after the operating day, produces no forecast for past hours.
- **Include Weather Outlook** (owner requirement restated in the Phase 37F follow-up brief, 2026-11-27): a checkbox labelled "Weather Outlook" in the Overview's Also print choices (named Include in Passdown until RC.18), directly after Shows, decides whether the outlook is included (moved there from the Actions menu by the owner, 2026-11-27; there is no second control). It is on when nothing has been saved, is remembered on this computer only (a device preference, §16.6: never in drafts, Personal Sync, the database or finalized snapshots), and applies the same way to the live preview, Print, Save PDF and Create PDF; each document captures the setting together with its weather. Changing it refreshes the preview promptly. When it is off, no template prints any weather and each keeps its original layout with no reserved space. It never changes finalized History documents.
- **Settings control** (owner brief "Phase 37D — Calendar Weather Integration + PDF Weather Default Setting", 2026-11-27): Settings → Passdown Defaults shows the same preference as a checkbox labelled "Include Weather Outlook by default", described as "Include the Weather Outlook in Passdown PDFs when a valid forecast is available." It supersedes the earlier statement that the Passdown checkbox is the only control: the two checkboxes are one preference (one stored value, `passdown-weather-outlook.json`; no second preference, no separate default-versus-override). Changing either changes the other at once and refreshes the Passdown preview; the last saved choice applies after a restart; a first-time user starts with it on. A change that cannot be saved still applies until the app closes, and Settings says it was not saved.

Approved presentation decisions (owner decisions D4, D6 and D7, 2026-11-27):

- The Dashboard summary is a compact card at the top of the existing right-hand column, above Daily Ticket Pricing. Its visual design follows the owner-approved mock-up (D4, approved 2026-11-27; identified in `docs/phase37a-weather-source-architecture-plan.md`), which is a visual reference only: its sample values never enter the application.
- Weather-specific manual refresh is offered only in the expanded weather details. No additional global Check Online command is added, and Check Online keeps its official-data meaning. A manual refresh still respects each request's minimum interval and failure backoff, never runs alongside another weather refresh, and reports a failure as a failure.
- The Dashboard's rain chance is the highest hourly NWS precipitation probability for today's park operating hours (from now on, once they have started), or for the rest of the day when the park is closed, has no hours or has closed; the card states that period (approved mock-up, D4).
- Calendar month-grid day cells show no weather; weather appears only in the selected-date panel.
- **Calendar selected-date forecast** (Phase 37D, owner brief of 2026-11-27): a compact "Weather" group in the selected-date panel, after Park information, built only from the cached forecast (selecting dates or months never requests weather). For a date with confirmed park hours it describes those hours (the rest of them once they have started; hours past midnight belong to the operating date), using the Passdown PDF's selection and wording: the condition, the temperature range over the covered hours, the rain chance ("up to", or "possible after" a clear rise), the day's NWS high and low, and a collapsed hourly disclosure for those hours with Eastern times, a vector icon, temperature, condition, rain chance and wind when given. A closed date or a date without confirmed hours is labelled a general forecast for the day and never presented as park hours; when today's hours have ended the rest of the day is shown and labelled. Partial coverage (the forecast ends or has a gap inside the period, or only the 12-hour day forecast reaches the date) is stated; a missing value is left out or said in words, never a zero. Past dates show no weather; dates beyond the forecast say so; an outage or never-retrieved state shows words, not values; a forecast older than the freshness policy is marked "may be out of date". Official alerts appear only from a current alert check and only on dates their own effective and end times cover, as one line each with a pointer to the Dashboard for details; an unchecked or stale alert feed is never read as "no alerts".

**Refresh.** Weather is refreshed only while the application is open, following provider caching guidance, minimum request intervals, error handling, and backoff. Official alerts are checked with a target of every five minutes (owner decision D5).

**Exclusions.** Weather data stays outside Personal Sync, Passdown drafts and finalized History snapshots. PDF output carries only the Passdown Weather Outlook above. Other uses require a future explicitly authorized feature. Alternative providers, forecast-accuracy comparisons, historical weather, and operational automation are outside the approved scope.

**Validation.** Each implementation milestone requires its own validation and release approval (§22.13).

---

## 7. Cache, freshness, and refresh behavior

### 7.1 Local-first access

Changing the selected date must be a local operation.

The application must:

- Load available cached information.
- Load the relevant local Passdown draft.
- Combine applicable catalog information locally.
- Display missing or unverified information accurately.
- Avoid unnecessary network access.

Ordinary navigation, searching, filtering, changing tabs, opening details, and modifying presentation preferences must not trigger unintended online retrieval.

### 7.2 Freshness policies

Maintain separate freshness policies for different official information categories.

Preserve the original approved policy principles:

- Frequently changing dated information is refreshed more frequently.
- Short-term promotions are checked regularly.
- Stable catalog products are refreshed according to their individual due policies.
- Date-independent catalog information is not duplicated or retrieved for every selected date.

The original baseline cadences are:

| Information category | Baseline cadence |
|---|---|
| Park hours | Daily |
| Dated admission | Daily |
| Dated Fast Lane | Daily |
| Seasonal dated products | According to publication and operating season |
| Short-term promotions | Daily |
| Season Passes | Every seven days |
| General and Season Pass add-ons | Every fourteen days |

Later explicitly approved source-specific policies take precedence.

**Park hours** (owner approval of 2026-12-28; released in RC.18): today's hours alone are checked every 30 minutes while the application is open. An ended date's hours are checked once more after midnight. Ticket prices keep the four-hour schedule.

Current precise cadence values, eligibility rules, and scheduling implementation must be maintained in the relevant retrieval architecture and configuration documentation.

Do not silently change freshness policies.

### 7.3 Scheduled refresh

Preserve the established refresh scheduling behavior, including:

- Eastern operating dates.
- Due-only refreshes.
- Daily operational refresh scheduling.
- Rolling date-window retrieval.
- Missed-run handling.
- Scheduled refresh resilience.
- Per-user Windows scheduling where supported.
- Independent source failure handling.
- Last-known-good protection.

The original daily refresh target is 6:00 AM Eastern, with a default rolling window of today and the following six days.

Any later approved scheduling changes supersede these original defaults.

### 7.4 Manual refresh

Provide explicit online-check actions in approved operational locations.

Users must be able to distinguish between selecting a date locally and requesting online verification.

Manual refresh must preserve:

- Unsaved manual draft information.
- Product inclusion selections.
- Display-price overrides.
- Operational notes.
- Applicable workspace state.

Do not reintroduce removed refresh actions in unrelated screens solely because historical specifications mentioned them.

### 7.5 Last-known-good information

A failed retrieval must never destroy a previously verified value.

Retain last success and last attempt independently.

When older verified information is used:

- Communicate its stale status.
- Preserve its source evidence.
- Do not represent it as newly verified.
- Allow applicable user controls over its inclusion in operational documents.

**Previously verified date-specific prices** (owner brief "Pre-RC.15 Pricing Reliability Fix — Preserve Verified Daily Pricing After Park Closing", 2026-11-27). The official dated-ticket calendar stops listing a date once its sales window ends (after closing). A later successful check that only says the date is no longer offered (or not published), with no products, must not erase that date's officially verified dated prices (Daily Admission, Fast Lane, SCarowinds/haunted, Bring-A-Friend, Bring-A-Friend Duo, Military/First Responder):

- Keep the prices verified for that exact date and product, with their original verification time and source.
- Present them as previously verified, never as currently available ("Last verified … — sales availability not confirmed"); the PDF keeps its existing "not recently verified" note. This includes the Calendar's selected-date Daily ticket line (§9.2).
- A new verified official answer for the date still replaces them, including price increases, decreases and products withdrawn while the date is still on sale.
- Retention applies only to the same date, category and product evidence; a date never verified shows no price. Show schedules and catalog products are unaffected; park hours have the rule below.
- Manual overrides remain draft-only and keep their effective-price role.

**Previously verified park hours** (owner approval of 2026-12-28, extended to future dates on 2026-12-29; released in RC.18). For every date:

- An answer without hours, or no answer, doesn't erase verified hours or a confirmed closure. They stay with their original verification time and are presented as older information.
- Newly published hours, earlier or later, and an explicit official closure for the date replace them.
- The end of the operating day is not a closure, and the application never concludes a closure from missing hours.
- Manual hours stay in effect whatever the source answers.
- Replaced hours are kept in the history of changed hours (§9.4).

### 7.6 Retrieval efficiency

Official retrieval should be efficient and respectful of official services.

Preserve:

- Bounded concurrency.
- Request coalescing.
- Appropriate cancellation.
- Timeouts.
- Independent result handling.
- Due-source planning.
- Source-specific verification.
- Existing measured retrieval optimizations.

Do not introduce unnecessary repeated requests.

---

## 8. Dashboard

The Dashboard provides a concise operational overview for the selected or relevant operating date.

Its purpose is to help employees understand the current operating situation without opening individual editing workspaces.

Dashboard capabilities should follow the existing approved functionality, including applicable:

- Operating date.
- Park operating status.
- Operating hours.
- Relevant operating events.
- Operational summaries.
- Current information and freshness indicators.
- Relevant operational alerts or notes.
- Navigation to associated workflows.

The Dashboard must use real application information rather than static demonstration values.

Dashboard navigation must not trigger unintended online retrieval.

The Dashboard's Daily Feature summary shows formulas formatted with the same renderer as the Passdown PDFs and the editor preview, keeping the surrounding words; text without a formula that can be laid out (including malformed math) is shown as typed. (Phase 42A UX-02; owner-approved 2026-12-11, implemented, released in RC.16.)

### Today's work

Since RC.19 (owner-approved prototype and plan, 2026-12-30; Stage 4 authorized 2026-12-31; implemented, not released).

- The Dashboard shows where today's Placement, Morning Message and Passdown stand and opens each of them, always on today's Eastern date.
- **Placement:** how many open locations have names and which are still to be entered. Open means open by its rule or an exception, or with someone placed there. A location without an automatic status is never counted as missing, and unknown park hours never count as complete. One name where two are usual is a quiet hint, except at Lost & Found and South Gate, where one is enough. A placement that can't be read, or is only partly restored, is said in words.
- **Morning Message:** when today's message was copied, and "changed since" when it would read differently now. This is remembered only while the app is open and is never saved or synced. After a restart it says that nothing was copied since the app was opened, not that the message wasn't sent. The forecast moving on its own doesn't count as a change.
- **Passdown:** its status, the entered figures, notes and latest finalized record, as before.
- The next of the three is the primary button: Placement while names are missing, then the message until it is copied, then the Passdown. It is a suggestion: nothing is blocked, and there is no warning. A closed park or a finalized Passdown asks for nothing before it.
- Showing all this reads only this computer's files and never checks online.
- **The day before** (Stage 5): one line when its published closing moved earlier during the day or it was closed altogether, worded with the certainty of §9.4 and with a link to that date in the Calendar. Other changes aren't mentioned.

### Dashboard design status

The current Dashboard follows the approved polished RC.19 prototype (owner, 2026-12-30): one page of plain sections, with weather, prices and Pass Perks at the right and a third column in a maximized 1080p window. Until RC.18 it followed the approved Admissions Overview visual reference, which the product owner supplied after the earlier reference gap and accepted on Windows with the final Phase 35 candidate (`docs/phase35e-dashboard-calendar-redesign.md`, `docs/phase35g-final-uiux-polish-readiness.md`).

Any further Dashboard redesign must follow an explicitly approved visual reference. Do not invent or substitute a generic Dashboard redesign when the approved reference has not been supplied.

Preserve the existing Dashboard functionality until a replacement is authorized.

An approved compact weather summary (§6.6; Phase 37C, released in RC.15) may be added. It must keep the existing Dashboard content intact, must not push essential operations content out of view unnecessarily, and follows an approved visual reference as above.

---

## 9. Operations Calendar

The Operations Calendar provides a date-oriented view of official operating information.

### 9.1 Calendar behavior

Support:

- Month navigation.
- Operating-date selection.
- Today navigation.
- Operating and closed-day distinctions.
- Published operating hours.
- Applicable operating events.
- Relevant seasonal information.
- Applicable Pass Perks indicators.
- Selected-date details.
- Approved shortcuts to related operational workflows.

Operating dates follow Eastern time rather than the computer's arbitrary local timezone.

Calendar navigation and date selection must use local information without automatically performing online retrieval.

### 9.2 Calendar presentation

Preserve the approved Calendar design, including:

- Consistent calendar grid.
- Selected-date details panel.
- Clearly distinguishable event markers.
- Accessible date controls.
- Predictable navigation.
- Appropriate empty and unavailable states.

Do not communicate event or operational status by color alone.

Since RC.19 (owner-approved prototype of 2026-12-30; Stage 5 authorized 2026-12-31; implemented, not released): the day cells mark changed hours (§9.4) and a past open day without a finalized Passdown once this computer has a first one; a finalized date is the ordinary case and is no longer marked in its cell, but still announced and shown in the panel. Older information reads "Older hours". Narrow days use shorter words, and nothing essential is cut off.

The selected-date Daily ticket line shows a previously verified price (§7.5) with its original verification date, "$49.00 · last verified Nov 27", and an accessible name that adds "availability not confirmed"; other price states keep their existing wording (owner decision D-1, Phase 37E, 2026-11-28, `docs/phase37e-integrated-weather-pricing-release-readiness.md`; released in RC.15).

Approved weather forecast details for the selected date (§6.6; Phase 37D, released in RC.15) appear only in the selected-date panel; they must not crowd the day cells or change the existing open/closed, draft/finalized, or Pass Perks presentation.

### 9.3 Pass Perks

Display supported official Pass Perks information according to its publication, eligibility, applicable dates, and approved presentation behavior.

The Show Pass Perks preference controls its approved visibility across applicable workspaces.

Do not interpret an unsuccessful retrieval as evidence that a previously known perk has expired or disappeared.

Maintain appropriate historical information and provenance.

**Permanent history of perks and deals** (owner decisions of 2026-12-30 and 2026-12-31; Stage 6 authorized 2026-12-31; implemented, not released). It replaces the former limit of 400 days:

- No recorded perk or deal is ever dropped.
- When the published price, wording or dates of one change, the earlier version is kept whole, with when it was last seen, and when the new one was first seen. Spacing and the order of lines are no change.
- "No longer listed" needs a successful check that could tell. A failed check, a page or offer that couldn't be read, or an answer without any deal ends nothing. A time it wasn't listed before being listed again is kept too.
- What wasn't recorded is said to be unknown, never filled in: deal versions from before this version of the application, and when a deal that had already ended was first missing.
- Reading, merging and saving happen in one step or not at all. A record that can't be read is kept aside, never overwritten, and mentioned.
- It stays on the computer (§16.3) and causes no request. Products still lists ended deals for 400 days; all of them are in History (§14.5).

### 9.4 Changed hours and lookup

Owner decisions of 2026-12-30 and 2026-12-31 (build plan with amendments; Stage 5 authorized 2026-12-31). Implemented, not released.

**Recording**

- Every version of a date's official main-gate hours that this computer sees is kept for good, with when it was first and last seen. The first hours are never replaced.
- Only successful official answers with hours, or an official closure, count. Failed checks, blank or "not published" answers, manual hours and private buyouts never create or end a change. The same hours seen again add nothing.
- Replacing the current hours and recording the earlier ones happen together or not at all. After an interruption the next check does both.
- A record that can't be read is kept, never overwritten, and said to be unreadable. New hours are still saved.
- No reason is asked for. Carolina Harbor's hours are not part of this.
- Recording causes no request, and the history stays on the computer (§16.3): it is what this computer observed, and the application says so.

**What a change is called**

| Kind | When |
|---|---|
| Closing moved earlier | The longer hours were still seen on the day itself (Eastern) and shorter ones after that |
| Extended | The day became longer and neither opening later nor closing earlier |
| Closed all day | Hours were published, then a closure |
| Hours changed | Everything else, including hours shortened before the day, or while the application wasn't checking, so that it can't be told |

A shortened schedule says what was published, not when the park actually closed. "Closed early" is said only where the early closing itself is confirmed, and as a question or "may have" where it is suspected.

**Known without recording** (owner decisions of 2026-12-30 and 2026-12-31). They come with the application. The final hours are those of the official single-date files, except 2026-08-02; when they changed is not recorded. Every one is confirmed by the owner, which supersedes "suspected" for 2026-11-22:

| Date | First hours | Final hours | First hours from |
|---|---|---|---|
| 2026-04-05 | 10 AM–8 PM | 10 AM–4 PM | Admissions' record of early closings |
| 2026-07-13 | 10 AM–9 PM | 10 AM–7 PM | Admissions' record |
| 2026-07-23 | 10 AM–8 PM | 10 AM–2 PM | Admissions' record |
| 2026-08-02 | 10 AM–9 PM | 10 AM–7 PM (owner; the official file says 7:30 PM, which is shown with it) | Admissions' record |
| 2026-08-04 | 10 AM–8 PM | 10 AM–6:30 PM | Admissions' record |
| 2026-08-06 | 10 AM–8 PM | 10 AM–6 PM | Admissions' record |
| 2026-08-21 | 10 AM–9 PM | 10 AM–4:30 PM | Admissions' record |
| 2026-10-10 | 11 AM–12 AM | 11 AM–3 PM | The day's official event times |
| 2026-11-22 | 11 AM–6 PM | 11 AM–1 PM | Official schedule saved 2026-10-17 |
| 2026-12-23 | 12–8 PM | Closed | Official schedule saved 2026-10-17 |
| 2026-12-24 | 12–8 PM | Closed | Owner; the schedule saved 2026-10-17 already said closed |
| 2026-12-27 | 12–8 PM | 12–2 PM | Official schedule saved 2026-10-17 |

**What isn't known:** a date without a record, a date first seen after it was over, a date without a change since a stated day, and an unreadable record are different statements. None of the others may read as "unchanged".

**Lookup:** the Calendar finds a date ("Nov 22"), changed hours ("closed early", "extended", "closed all day") and Pass Perks and deals by name, from this computer's saved records only. It says since when it has records and tells "no match" from "nothing recorded". The dates of perks and deals are when they were seen, not their official validity. The selected date also lists the deals seen around it.

---

## 10. Associate Passdown

### 10.1 Purpose

The Associate Passdown is a pre-opening operational document intended for front-line Admissions employees.

It must be concise, professional, readable, accurate, and appropriate for ordinary office printing.

The Associate Passdown remains the primary operational document workflow.

### 10.2 Workspace structure

Preserve the approved Passdown workspace organization:

- Overview.
- Products & Pricing.
- Shows.
- Notes.
- Live PDF companion.

The workspace provides:

- Selected operating date.
- Draft and verification status.
- Create PDF functionality.
- Approved document and workspace actions.
- Date navigation.
- Editing controls.

Changing workspace tabs must preserve the current draft and must not trigger unintended online retrieval.

Layout (owner approval of RC.19 Stage 3, 2026-12-31; implemented, not released):

- The page bar holds Print, Actions and, last, Create PDF as the primary action; Show Preview stands there only while the preview is hidden. Save PDF, the copies, PDF styles, Check Online and Season Price History are under Actions.
- Each tab is one plain page of rows with a label and a value. The usual case carries no source label; what differs is marked in words: a changed gate time or price ("Changed", with the normal or official value beside it), hours that are not the official ones, older data, failed retrievals and values that couldn't be saved.
- A message about a sync conflict offers "Compare and choose", which opens the conflict review.

### 10.3 Overview information

Support the approved operational fields, including:

- Selected operating date.
- Official operating hours and operating status.
- Manual hours override.
- Private buyout information.
- Applicable custom hours.
- Projected attendance.
- Pre-solds.
- Early Ride Time.
- Participating ERT attractions.
- Daily Feature.
- Applicable document inclusion preferences.

Preserve existing approved validation and presentation behavior.

### 10.4 Gate opening calculations

Use the effective park opening time.

The effective opening time is determined from verified official hours or an applicable enabled manual override.

The following calculations are mandatory:

- North Gate opening: exactly 30 minutes before effective park opening.
- Avenue opening: exactly 45 minutes before effective park opening.

Recalculate immediately when effective opening time changes.

Handle date-boundary and midnight-crossing calculations correctly.

Do not fabricate gate times when the necessary opening time is unavailable.

### 10.5 Closures and buyouts

Distinguish between:

- Verified official operation.
- Verified official closure.
- Unpublished operating information.
- Unavailable operating information.
- Approved manual overrides.
- Private buyout operation.

A verified closure must remain distinguishable from an unknown operating schedule.

An applicable private-buyout override may establish custom operational hours without altering official cached data.

Which hours apply is one choice (owner approval of RC.19 Stage 3, 2026-12-31; implemented, not released): Official, Manual, or Private buyout. Only the fields of the choice are shown, and the official hours stay visible beside other hours. Changing the choice keeps the valid times typed for the others; an entry that isn't valid is asked about before its field goes (§18.4). In a draft that has both manual hours and a private buyout switched on, the buyout applies, as before, and showing the draft changes nothing.

### 10.6 Early Ride Time

Preserve approved ERT functionality, including:

- Applicable ERT schedules.
- Monthly configuration.
- Date-specific overrides.
- Participating attractions.
- Relevant conflict handling.
- Document inclusion behavior.

Manual ERT configuration must not overwrite unrelated official information.

### 10.7 Daily Feature

Provide the approved Daily Feature editing functionality.

Preserve supported content types, formatting, mathematical presentation, and document behavior.

Daily Feature content is manually authored.

Do not introduce a dependency on an AI service.

### 10.8 Draft lifecycle

Each operating date has its own Associate Passdown draft.

Preserve:

- Automatic local saving.
- Visible save status.
- Save failure handling.
- Date-specific ownership.
- Manual fields.
- Product selections.
- Numeric price overrides.
- Show selections.
- Daily notes.
- Included persistent-note copies.
- Applicable document preferences.
- Conflict protection.

Refreshes must not erase manually entered information.

Changing dates must not mix information between separate drafts.

Pending changes must be handled safely before operations that depend on the latest saved or captured draft.

Closing the app (owner approval of 2026-12-29): when something typed is unsaved or could not be saved, in any of the places listed in §20.3, the app stays open once, shows where it is and says that closing again discards it. Closing again with the same text ends the app; text typed or changed since the warning, also while the app is saving to close, is never given up by it but warned about again, and once closing is decided nothing more can be typed (owner, 2026-12-31). Since RC.19 (owner approval of Stage 2, 2026-12-30) this includes a note that was typed but never saved, a price typed in the price editor and a time still being typed in its field, and the warning counts for about two minutes: closing later warns again.

---

## 11. Products and Pricing

### 11.1 Product categories

Support the established official product categories, including applicable:

- Daily admission.
- Fast Lane.
- Season Passes.
- Memberships.
- Renewal offers.
- Promotions and bundles.
- Current Deals.
- General add-ons.
- Season Pass add-ons.
- Seasonal products.
- Haunted-attraction products.
- Other officially published supported products.

Use approved product grouping and display order.

### 11.2 Official product identity

Maintain stable product identities independently of display price.

Use reliable official identifiers where available.

Preserve appropriate product lifecycle information, including:

- Product identity.
- Display name.
- Category.
- Price and pricing qualifiers.
- Applicable date or season.
- Source evidence.
- Verification status.
- Visibility.
- Product history.
- Confirmed absence or retirement state.

A product name or price change must not unnecessarily destroy its established identity or history.

### 11.3 Product lifecycle

Official product reconciliation must:

- Add newly verified supported products.
- Update verified existing products.
- Preserve historical evidence.
- Distinguish confirmed absence from retrieval failure.
- Hide or archive products according to approved confirmation rules.
- Reactivate returning products appropriately.

An Error must never count as confirmed product absence.

### 11.4 Dynamic seasonal visibility

Seasonal product visibility must follow verified official information and approved seasonal applicability rules.

Do not permanently display irrelevant seasonal sections.

Do not infer seasonal product removal from failed retrieval.

Avoid empty product categories in operational documents.

### 11.5 Official and manual prices

Official prices are read-only from the Passdown editing perspective.

Users may apply approved numeric display-price overrides for their draft.

Requirements:

- Manual overrides must not change official cached values.
- Manual overrides must remain distinguishable from official prices.
- Users must be able to restore the official value.
- Overrides must be associated with the correct draft and product.
- Numeric validation must follow approved pricing rules.
- Do not introduce arbitrary text-price overrides without authorization.

Preserve applicable pricing qualifiers, reference prices, renewal prices, units, and unavailable states.

### 11.6 Price editor

Preserve the approved anchored price-editing interaction.

The editor must support:

- Viewing the applicable official price.
- Entering a valid manual display-price override.
- Saving.
- Cancelling.
- Restoring the official value.
- Appropriate keyboard and focus behavior.
- Safe dismissal when the editing context becomes invalid.

Opening or dismissing an editor must not unintentionally modify a price.

A changed price can also be set back beside it on the Products page with "Use official" (owner approval of RC.19 Stage 3, 2026-12-31; implemented, not released).

### 11.7 Product controls

Preserve approved controls for:

- Searching products.
- Expanding and collapsing product groups.
- Including and excluding eligible products.
- Editing supported prices.
- Restoring official prices.
- Adding supported custom internal products.
- Viewing product details and applicable official source information.

Not every displayed official product is necessarily eligible for inclusion in the Associate PDF.

Preserve existing approved export eligibility, including the distinction between Memberships and printable Season Pass products.

### 11.8 Price history

Provide access to historical official price observations.

Preserve:

- Product identity.
- Historical price values.
- Applicable price units.
- Observation dates.
- Relevant source information.
- Local and synchronized provenance.
- Supported filtering.
- Official price history compatibility.

Manual draft overrides must not become official price-history observations.

### 11.9 Memberships and offers

Preserve the approved distinction between:

- Season Passes.
- Memberships.
- New-purchase offers.
- Renewal offers.
- Recurring monthly prices.
- Initiation fees.
- Other supported price units.

Do not combine different offer types as if they were equivalent prices.

---

## 12. Shows and Entertainment

Display supported official entertainment schedules for the applicable operating date.

Requirements:

- Preserve exact-date verification.
- Distinguish unavailable or unpublished schedules.
- Present available show times clearly.
- Support approved show inclusion controls.
- Preserve existing show-selection behavior.
- Use approved disclosure controls for detailed show times.
- Preserve draft selections during refresh.

Do not fabricate show names, times, locations, or schedules.

Only include approved and selected show information in the Associate Passdown.

**Print summaries (Phase 42A UX-01; owner-approved 2026-12-11, implemented, released in RC.16).** Under Overview ▸ Also print (named Include in Passdown until RC.18), the Shows and Season Passes switches each show a short caption of what will actually print, and the Shows page states the same for Shows. The counts come from the same document model the PDF is built from (never a separate approximation): Shows count the distinct selected shows on this date's schedule that will print, and only while the Shows switch is on; Season Passes count the eligible new-purchase prices that will print (switch on, the product included, a new-purchase price) — renewal-only and membership offers never count. When nothing will print, the caption says why (switch off, no shows selected, no schedule for the date, selected shows not on the schedule, or no Season Pass price included). The captions update with the switches, show selection, Select all / Clear, product includes, date changes, loads, refreshes and restored drafts; they are text (not colour alone) and are read by Narrator. They change no default, selection, draft, eligibility rule or PDF content.

### 12.1 Guest Shows printing (Phase 41A; approved 2026-12-11; released in RC.16)

Supervisors are asked about entertainment by guests. **Print Shows**, beside Select all and Clear in Passdown → Shows, prints or saves only a guest-facing show schedule for the Passdown's open date, without printing the Passdown (owner brief "Phase 41A — Guest-Friendly Daily Shows Printing", 2026-12-11; record `docs/phase41a-guest-shows-printing.md`).

- It opens a preview of the actual generated printout with **Print…** (Windows print dialog) and **Save PDF…** (suggested name `Carowinds-Show-Schedule-YYYY-MM-DD.pdf`); both use exactly the previewed document.
- Content comes only from the date's verified official show schedule — the same last-known-good classification the Shows page, Dashboard and Calendar use. It is the whole official schedule for the date, independent of which shows are selected for the Passdown. Opening, previewing, printing and saving never retrieve online data, never save or change the draft, History or official data, and never change the date. Changing the Passdown date closes it.
- The printout: "Carowinds Show Schedule", the full date ("Saturday, December 12, 2026"), then one row per show — name, venue when the official schedule gives one, and every published start time in Eastern wall-clock order (times after midnight at the end of the operating day). Rows are ordered by each show's first performance, then name. Duplicate shows and duplicate times print once; a show with no published time is not printed; missing venues and times are never invented. A small note says the times are from the official Carowinds schedule as checked on the stated date and time (ET) and that performances and times are subject to change.
- It never prints show ids, the Passdown selection, operational or Passdown notes, staffing, Admissions Placement, prices, weather, supervisor comments or source-verification details.
- US Letter portrait, black on white, embedded fonts, no emoji or images for text. Long names and long time lists wrap; nothing is shortened, left out or printed over something else.
- **One page with the largest readable text (RC.19 Stage 8; owner-approved plan of 2026-12-30, amended "readability comes before one page"; supersedes the tighter-spacing rule of Phase 41A).** Show names and times are between 20 and 12 points, venues at least 10, and nothing is below 9 points. The schedule is one list with the times beside the names, or two columns with the times under the names when that allows text at least 1 point larger or is the only way to fit. If it doesn't fit one page at 12 points, it takes the fewest pages that hold it, with the largest text for that number, and Print Shows says so in words. Later pages have a short "continued" heading, the labels repeat on each page, rows are never split unless a single show is longer than a page, "Page N of M" appears only when there is more than one page, and there are no blank pages.
- Only a verified schedule with at least one performance can print. No shows scheduled, park closed, not published, not checked, could not be checked, or nothing recorded for a past date each show their reason in words and offer nothing to print. A verified schedule kept after a later failed check still prints, with an in-app caution naming when it was last verified; a past date with a recorded schedule prints with an in-app note that it is a past date. These cautions are never printed.
- No new database schema, sync format, preference or file. The Associate Passdown PDF, its templates, preview and finalized History PDFs are unchanged.

---

## 13. Operational Notes

### 13.1 Persistent notes

Provide an independent Operational Notes workspace.

Users must be able to perform approved note-management operations, including:

- Creating notes.
- Viewing note details.
- Editing applicable notes.
- Searching.
- Filtering.
- Managing note lifecycle states.

Preserve existing note validation, persistence, and synchronization behavior.

### 13.2 Passdown notes

Support date-specific Passdown notes and the inclusion of appropriate persistent Operational Notes.

Persistent notes and their included Passdown copies are separate concepts.

Editing a persistent note must not silently modify an already included frozen copy where the established behavior preserves that copy.

Adding, removing or updating an included note that could not be stored is said on the Passdown screen until the next note change is started or another date is opened; saving something else does not clear it. A note change that was stored is never undone by a later save (approved 2026-12-25; released in RC.18).

### 13.3 Note presentation

Use the approved searchable list-and-detail presentation.

Preserve:

- Clear note status.
- Accessible dialogs.
- Predictable keyboard navigation.
- Safe editing and dismissal.
- Appropriate empty states.

### 13.4 Privacy

Operational Notes may contain internal operational information.

Do not expose note contents unnecessarily in:

- Diagnostic logs.
- Public reports.
- Release packages.
- Test fixtures.
- Unrelated workspaces.

---

## 14. Finalized Passdown History

### 14.1 Purpose

Finalized History preserves completed operational documents as historical records.

It is distinct from editable Passdown drafts.

### 14.2 Finalization

When a Passdown is finalized, preserve the approved immutable historical information and final PDF.

Finalization must follow the established product workflow and validation requirements.

Do not reconstruct finalized records from current official information.

Before automatic finalization the date's official hours are checked once more, if that is still outstanding (owner approval of 2026-12-28; released in RC.18). The check has a time limit; without an answer finalization goes on with the stored hours. It asks for no prices and never changes a record that is already finalized. Every other online refresh still runs after finalization.

### 14.3 Immutability

Finalized records must not be modified by:

- Subsequent draft edits.
- Official price changes.
- Updated operating hours.
- Updated show schedules.
- Persistent-note changes.
- Template changes.
- Personal Sync reconciliation.

Do not introduce reopening or editing of finalized history without explicit authorization.

### 14.4 History workspace

Preserve the approved read-only History experience, including:

- Searching supported metadata.
- Filtering.
- Viewing historical record details.
- Opening the stored final PDF.
- Saving a copy of the stored final PDF.

Since RC.19 this is History's first section; §14.5 has the others.

History search must not introduce unintended searches through PDF content or unrelated private note content.

Saving a PDF copy must not modify the original finalized record.

Finalized versions of other computers (§16.4) stand beside the record of their date (owner decision of 2026-12-26; not in RC.17 or earlier):

- History shows how many differ and are not reviewed, and on how many dates. Counted are single versions. Not counted are reviewed ones, ones that differ only in their creation time, PDF style, or Scheduled or Recovery, and ones waiting because this computer has no record of the date. What can't be compared counts. A version whose record number already belongs to another date on this computer counts until it is reviewed, whatever its content, and History names that date.
- Every kept version can be found, also when nothing is to review: its text, in which sections it differs, its computer, and whether its original PDF is there. A date without a record of this computer has its own row.
- Text and PDF on screen always belong to the chosen version. A missing or unverified PDF is never replaced by another.
- "Reviewed" marks one version as seen on this computer and can be taken back. It decides nothing, changes no record, text or PDF, and is not sent. Later versions are not covered by it.
- A count that can't be read is shown as unknown, not as zero.

### 14.5 Changed hours, Pass Perks and Deals

Owner-approved prototype and build plan of 2026-12-30; Stage 6 authorized 2026-12-31. Implemented, not released.

- History has four sections: Passdowns, Changed hours, Pass Perks and Deals. A date opened from the Calendar shows Passdowns.
- The last three read the records of §9.3 and §9.4 on this computer, work offline and are read-only. They can be searched by date, month or year; changed hours also by kind ("closed early"), perks and deals by name, price or any published words, earlier ones included.
- A perk or deal shows its official dates, what was published, what changed (before and after) and when this computer saw it. Official dates and days seen are always apart and named.
- Owner decisions of 2026-12-31: Pass Perks are grouped by the month they are listed for, newest first. Clicking a month closes its perks, a second click opens them (keyboard: Enter, Space, Left, Right). All are open at first, and a search opens them; the perk shown beside the list stays. The ordinary Bring-A-Friend Ticket and Park Ticket are sold every open day and are not listed as deals in History or the Calendar, unless something is special about them (a highlighted offer, its own dates or choices, or a price cut on the Park Ticket). They are still recorded, and searching for their name finds them.
- Owner decision of 2026-12-31: offers for buying or renewing a Season Pass on the official Season Pass page (a saving, a renewal price or special, a highlighted offer, a free upgrade) are recorded as deals. A pass at its plain price is not one. The page adds no product and no price to a Passdown. Offers that were no longer published when first checked can't be added. Pass Perks and deals of 2026 that could still be established from official pages come with the application, with the day the page was saved, marked as not recorded by this computer: the perks of November and December and the Appreciation Weekend of September 25–27; the Season Pass Sale until September 7, the three Black Friday deals, the December Renewal Special and the Free Upgrade to Gold. One this computer recorded itself takes its place. They stand on their official dates. The perks of the other months are not known.
- "No match", "recorded only since …, so it can't tell", "nothing recorded yet" and "can't be read" are different answers.
- A changed date can be opened in the Calendar.
- Beside a finalized Passdown stand the hours, perks and deals recorded around its date, marked as not part of the record. They never change the record, its PDF, its versions or its review.

---

## 15. PDF generation and document output

### 15.1 Document purpose

Associate PDFs provide concise operational information for daily use.

Documents must be:

- Professional.
- Readable.
- Operationally accurate.
- Suitable for ordinary office printers.
- Readable in black and white.
- Visually consistent with approved templates.

### 15.2 Page requirements

- US Letter page size.
- Preserve approved Associate document orientation.
- Typical Passdowns should fit within one readable page where practical.
- Support the established multi-page behavior when additional content requires it.
- Do not silently truncate critical operational content.
- Do not sacrifice readability merely to force a document onto one page.

### 15.3 Templates

Preserve the approved document templates.

Template selection must not alter the underlying official information or draft ownership.

Do not modify approved document content, template styling, pagination behavior, or output contracts without authorization.

### 15.4 Document content

Include applicable approved operational information, such as:

- Operating date.
- Park hours.
- Gate opening times.
- Operating status.
- Attendance.
- Pre-solds.
- ERT.
- Included products and prices.
- Selected entertainment information.
- Included operational notes.
- Daily Feature.
- Approved verification and supporting information.
- The compact Weather Outlook for the operating date's park hours, when a valid forecast exists (§6.6; Phase 37F, released in RC.15).

Empty or excluded categories must not introduce unnecessary document clutter.

### 15.5 Live PDF preview

The Passdown workspace provides a live preview of the actual generated PDF.

Preserve:

- Actual document rendering.
- Automatic updates following applicable edits.
- Approved preview scheduling.
- Page navigation.
- Zoom and fit behavior.
- Preview visibility and layout preferences.
- Correct operating-date association.
- Protection against stale preview results.

The live preview must not mutate persisted draft information.

A previously selected date's PDF must not appear as if it belongs to the current date.

Reading the preview (owner approval of RC.19 Stage 3, 2026-12-31; implemented, not released): until its divider is moved, the preview takes the room the editor doesn't need, up to a page at full size; a width chosen with the divider is kept. Enlarge shows the preview alone where it is smaller than that, and "Back to editing" returns. Its controls stand on one line. Print and Save PDF are on the page, not repeated in the preview.

### 15.6 Printing and saving

Preserve the approved document actions, including:

- Create PDF.
- Print.
- Save PDF.
- Finalize.
- Copy for Teams, where applicable.

Document output must reflect the latest applicable draft information.

Printing and saving must not silently use an obsolete preview.

Native printing must remain compatible with the target Windows environment.

Print Shows (§12.1, Phase 41A) is a separate guest document with its own preview, Print and Save PDF; it is not a Passdown template and does not change Passdown output.

Failures must preserve the underlying draft and provide understandable recovery guidance.

### 15.7 Finalized documents

Opening or saving a finalized PDF must use the stored final document rather than regenerating it from current information.

---

## 16. Personal Sync

### 16.1 Purpose

Personal Sync provides optional exchange of supported operational information between devices.

It must remain optional.

The application must remain fully usable without enabling Personal Sync.

### 16.2 User control

Users must explicitly configure and enable Personal Sync.

Preserve approved controls for:

- Sync-folder configuration.
- Enablement.
- Synchronization status.
- Supported manual synchronization actions.
- Conflict review.
- Conflict resolution.
- Applicable failure and recovery information.

### 16.3 Supported information

Preserve the established supported synchronization entities, including applicable:

- Associate Passdown drafts.
- Operational Notes.
- Monthly ERT configuration.
- ERT date overrides.
- Finalized Passdown history.
- Official price-history observations.

Additional synchronized entities require explicit approval and compatibility analysis.

Weather information (§6.6) is not synchronized. The histories of changed hours (§9.4) and of perks and deals (§9.3) are not synchronized (owner decision, 2026-12-30).

### 16.4 Conflict handling

Conflicting edits must not be silently overwritten.

Preserve:

- Explicit conflict detection.
- Supported conflict-resolution choices.
- Revision and identity tracking.
- Deletion and retirement semantics.
- Finalized-record immutability.
- Existing compatibility guarantees.

For drafts, notes, monthly ERT and ERT date overrides, including their deletions (owner-approved 2026-12-21, Phase 43S2; brought to `main` with the owner's correction authorization of 2026-12-26):

- Another computer's version replaces the one held here without asking only if it was made from it. Otherwise the user is asked in the existing conflict review. Having no unsent change here is not enough.
- A file in the sync folder that can't be read, comes from a newer version of the app, or hasn't been taken in yet is never overwritten. The change waits, Settings names the file, and it is tried again.
- A decision applies to the version that was reviewed. If a still newer one has arrived, its author is asked.
- While another computer still uses an older version (RC.17 or earlier), the updated one asks when it can't tell. Edits made on the older computer stay at risk, so release notes must say to update all computers together.
- If the chosen sync folder is missing, it is reported as unavailable and never created anew; edits stay on the computer and go out when it is back.
- Closing the app or installing an update waits at most 2 seconds for Personal Sync. Edits are saved on the computer first; unsent ones go out at the next start.

Finding a waiting conflict (owner-approved RC.19 plan, 2026-12-30; implemented, not released):

- While a Personal Sync or Placement Sync conflict waits on this computer, the sidebar shows "To decide" with their number on every page. Without one, nothing is shown.
- One click opens the existing review, Personal Sync's first. Nothing opens by itself, there is no pop-up, and the click decides nothing.
- Finalized versions of other computers are not counted: nothing is decided about them (History has its own count).

Conflict preservation (owner authorization of 2026-12-26):

- An item and its sync status are stored together or not at all. A save that can't store both reports a failure, and the text stays in its editor.
- One other version of an item can wait for a decision. No save, import or folder change replaces it with a different one. A save that would need its place is refused: nothing is stored, the text stays, and the message says where to decide.
- While a refused note is open, Settings can be opened to decide the conflict. A refused Early Ride Time change holds the date.
- Closing warns once about text that could not be saved, and again only if that text has changed. Two closes in a row always end the app.
- The user's latest choice of sync folder and on/off always counts, in every window and after a restart; a running sync never changes it back. The choice is stored at once. Only the one record being transferred at that moment may still end in the earlier folder; nothing further goes there (owner authorization of 2026-12-26).
- A choice that can't be stored is reported, and Settings shows what is stored. When that can't be read, the message says it is uncertain.
- The file of a different finalized record in a sync folder is never overwritten, also when its PDF is missing or its JSON file is missing or unreadable. That includes a PDF that doesn't match beside this computer's own JSON file; only a missing one is written (owner decision of 2026-12-26; before, it was replaced).
- Choosing another sync folder keeps the versions that wait for a decision, since 2026-12-26 also those of finalized History. A decision that has to be sent waits for the first sync with the new folder, and the message says so.
- A decision that is interrupted never ends with computers that differ and report agreement.
- The conflict review shows every kind of difference between two versions of a Passdown, says what each choice does, and decides only the version on screen.

Identity of the sync folder (owner approval of 2026-12-26; not in RC.17 or earlier):

- Opening Settings, switching sync on and choosing a folder never create the file that identifies the folder (`manifest.json`). The first sync creates it, and only in a folder in which the app's part is empty. (A valid file that holds no identity, as early development versions wrote it, is given one by a sync only if nothing else is in the app's part and this computer knows none for the folder. Otherwise it counts as damaged; owner decision of 2026-12-27.)
- If the file is missing or damaged in a folder that is in use, sync is paused: nothing is sent, received, changed or forgotten. It is looked at again by itself, and sync goes on when the known identity is back.
- "Use This Folder Again" is offered only when this computer reliably knows the identity of this folder. It writes back that identity and nothing else; what was synced and deletions not sent yet stay noted. A valid file that has appeared meanwhile is never replaced, and a damaged one is first copied to this computer.
- If the folder holds data but its identity isn't reliably known, none is made up and none offered. Settings says what can be done.
- If the folder has another valid identity than the known one, sync is paused until the user chooses, and it may stay paused. "Same Folder" takes the identity over and keeps what was synced and deletions not sent yet; an item another computer has changed meanwhile is asked about, never ignored or overwritten. "Different Folder" compares everything anew and forgets deletions not sent yet. Both consequences are shown before the choice.
- A folder the user has just chosen is another folder without a question.
- RC.17 and earlier still create a new identity, so all computers have to be updated together.

Finalized versions of other computers (owner decisions of 2026-12-26; not in RC.17 or earlier):

- This computer's record of a date stays its record. Every other version that arrives is kept beside it with its PDF, any number per date or record number, each once. None replaces another, and none is deleted automatically.
- A PDF is kept with a version only if it is exactly the one that version declares. A good text is kept also when its PDF is missing or not the right one, and completed when the right one arrives. The app never makes up a missing original PDF; one made later must be recognizable as such.
- Kept versions don't depend on the folder: they stay when it is changed or lost and when sync is off.
- Versions that differ in content are never treated as differing only in the time they were made. Those that do are kept as well, and don't count as something to review (§14.4).
- Records deleted from the sync folder are not sent again by themselves; repairing the folder is an explicit action. (Not implemented yet, like recovery after a lost database.)
- Settings shows the count of finalized versions to review on a line of its own, with sync on or off. It is no part of the sync status and hides neither other conflicts nor "Last synced".

Finalized files in the sync folder (Stage 3A, owner decisions of 2026-12-26; not in RC.17 or earlier):

- The app checks the finalized files in the sync folder and reports missing, empty, damaged and mismatching ones. It only reads: it repairs, sends, moves, deletes and takes back nothing, and makes no manifest.
- A problem counts only after two looks at the same thing at least 15 minutes apart. One look that finds the file in order ends it; a file that goes away or can't be read doesn't. A file that can't be read is never called damaged, and a missing one never deleted.
- A file is missing only when it was in this folder: a check listed it, or it was synced after the first check of the folder. Otherwise its date is listed as not seen here and not counted (owner decision of 2026-12-26).
- Whose a PDF is, is said only when its checksum shows it. A date known only from a file name says so.
- "No problems found" is shown only when every file was checked and none is listed as not seen or without a date. Otherwise Settings says how many were, when, and why others weren't.
- Affected dates and files are both counted, each file once, apart from versions to review, conflicts and the sync status. History names them in one quiet line and on the page of the date. Records of this computer that are only in the folder are named apart and not counted.
- Every affected date can be reached in Settings, at most 100 on a page and counted ones first, also while the folder can't be read.
- Only one window of the app on a computer checks at a time; another one shows its result.
- Files that are only in OneDrive are not opened for this, not even by "Check Again". Starting values: one automatic check an hour, 50 MB per check, files read again after 90 days.
- What the checks remember stays on this computer and holds no texts or PDFs. Losing it changes nothing else.

Sending finalized records again (Stage 3B, owner approval of 2026-12-27; not in RC.17 or earlier):

- For a counted problem the user can send the record of a date, or of all listed dates, again. First a page names every file as added, replaced or refused with its reason. Nothing happens before the confirmation, and never by itself.
- Only records of this computer whose exact original text and PDF are here are sent. A record of another computer, a valid other version, and files that are only in OneDrive, can't be read, are too large, of a newer format or have changed are refused.
- A file that may exist nowhere else is made safe on this computer before it is replaced. An owner is recognised only by checksum and size; a PDF without a proven owner is kept unchanged and never attached to a record. An empty file, or a PDF that is exactly the beginning of the original, needs no copy.
- Folder, identity and files are looked at again after the confirmation. If anything differs from the page, that record isn't touched. What was written is read back.
- The result names for every record whether it was sent, refused or not finished. Kept copies stay also when a repair fails.
- The local folder for kept files holds at most 50 MB. The app never removes anything from it; without room the repair is refused. Settings explains the limit and opens the folder. The kept files are part of the backup of the operational data (§19.6).

After this computer's database was lost or replaced by an older copy (Stage 4, owner approval of 2026-12-27; not in RC.17 or earlier):

- What this computer had sent and its database doesn't know is treated like another computer's version. The ordinary sync takes finalized records with their verified original PDFs, drafts, notes and Early Ride Times back by itself. Taking back sends nothing.
- A recovered finalized record never replaces one in History; it is kept beside it. Without its right PDF its text is kept, and the record follows when the PDF is there.
- A draft, note or Early Ride Time that differs is the usual conflict. Neither the local nor the shared version is replaced without a decision. Deleted records stay deleted, also when they were deleted while another sync folder was in use.
- While finalized records may still come back, their dates are not finalized automatically, for however long that takes. Their drafts stay available. Later dates are finalized as always, and with Personal Sync off nothing waits.
- Settings says what was taken back, for which dates a record could not be, and that records which never reached the folder can't come back. Files are called missing only if they were seen in the folder.

The comparison names every field and marks those that differ, in words and in weight (RC.19 Stage 9, 2026-12-31; implemented, not released). What each choice does is unchanged.

### 16.5 Local database protection

The live SQLite database and its associated WAL or SHM files must never reside in a cloud-sync folder.

Personal Sync exchanges supported data through the established synchronization format, not by copying or sharing the live database.

### 16.6 Device-local settings

Device-local presentation and configuration preferences must remain local unless synchronization of a particular preference is explicitly approved.

### 16.7 Privacy and compatibility

Do not introduce mandatory cloud services, external accounts, or telemetry.

Do not change established Personal Sync formats without appropriate compatibility review and explicit authorization.

Approved 2026-12-21 (Phase 43S2) and for `main` 2026-12-26: the optional envelope field `Includes`, which lists the versions a file was made from. The envelope version stays 1, older versions can read these files, and the database schema and folder layout are unchanged by it. That they can be read doesn't make mixed versions safe (§16.4).

Approved 2026-12-26: database version 19, which keeps the finalized versions above. The shared files don't change. The upgrade happens only after a checked backup. RC.17 and earlier can't open the upgraded database; restoring the backup loses what was made after the upgrade, and the release notes must say so.

Do not reactivate the retired Morning Message synchronization channel.

---

## 17. Settings and preferences

Settings provides organized access to approved application preferences and configuration.

Preserve the approved Settings organization, including applicable:

- Appearance.
- Interface animations.
- Passdown Defaults.
- Data Refresh information.
- Windows Scheduling.
- Personal Sync.
- Application Updates.
- About.

### 17.1 Appearance

Support:

- System appearance.
- Light appearance.
- Dark appearance.

Appearance changes must preserve readable contrast and consistent visual presentation.

### 17.2 Interface animations

Provide the approved interface animation preference.

Respect operating-system reduced-motion preferences.

Animations must not delay operational commands or interfere with editing, saving, navigation, and document output.

### 17.3 Passdown Defaults

Preserve approved configurable defaults for future Passdown creation and applicable document behavior.

Passdown Defaults includes "Include Weather Outlook by default" (§6.6), the same device preference as the Passdown's Weather Outlook checkbox.

Changing a default must not silently overwrite existing date-specific draft decisions.

### 17.4 Data Refresh

Present approved data freshness and refresh information.

Do not reintroduce removed diagnostics or online-check controls into Settings without authorization.

### 17.5 Preference persistence

Preferences must survive application restarts according to their approved storage behavior.

Device-local preferences must not be automatically synchronized.

---

## 18. User experience and visual design

### 18.1 General direction

The application should feel like a polished, professional internal operations product.

Prioritize:

- Clear hierarchy.
- Efficient use of space.
- Consistent typography.
- Predictable alignment.
- Readable controls.
- Plain-language labels.
- Low visual clutter.
- Fast access to frequently used workflows.
- Clear operational status.

Avoid unnecessary decoration, excessive animation, inconsistent layouts, and technical implementation terminology.

### 18.2 Application shell

Preserve the approved application shell, including:

- Native Windows window behavior.
- Original application icon.
- Approved title-bar appearance.
- Collapsible sidebar navigation.
- Clear active navigation state.
- Consistent page headers.
- Existing workspace organization.

Do not introduce placeholder navigation for deferred features.

Navigation order (owner-approved RC.19 plan, 2026-12-30; implemented, not released): Dashboard, Calendar, Passdown, Placement, Morning Message, Operational Notes, History; at the bottom "To decide" (only while a synchronization conflict waits, §16.4) and Settings.

### 18.3 Date controls

Preserve approved compact date-navigation behavior.

Date controls must provide:

- Clear selected operating date.
- Previous and next date navigation.
- Calendar selection.
- Today functionality where approved.
- The same joined control in Passdown, Placement and Calendar: previous, date or period, next, Today (RC.19).
- Keyboard accessibility.
- Accurate Eastern operating-date behavior.

Do not trigger network retrieval merely because the date changes.

### 18.4 Shared design system

Use the established shared design system.

Preserve consistent:

- Colors.
- Typography.
- Spacing.
- Control sizes.
- Focus behavior.
- Buttons.
- Status indicators.
- Dialogs.
- Filters.
- Dropdowns.
- Tooltips.
- Motion behavior.

Do not invent a separate visual language for each workspace.

Text sizes (owner-approved RC.19 plan, 2026-12-30): 28 for the one main value, 20 for page titles and values, 16 for section headings, 14 for ordinary text, 13 for supporting text. Views use these shared sizes and set none of their own. Printed documents are not affected. Hints in empty fields are as readable as supporting text in both themes.

Unsaved text (owner approval of RC.19 Stage 2, 2026-12-30): editors that keep their text until Save, and entries that aren't valid, are protected by one question in the same words everywhere.

- It is asked before leaving the page, changing the date, or closing the editor (Cancel, ×, Escape, a click outside), for prices, Early Ride Time, gate, manual and private buyout times, attendance and pre-solds, operational notes, Placement locations, and names being added to or renamed in the roster.
- **Keep editing** changes nothing: the page, date and text stay exactly as they were, also when the text is incomplete or not valid. It has the focus, and Escape means it.
- **Don't save** gives the text up. Text is only given up by this answer (or **Leave without it**), or by closing the app a second time.
- **Save** uses the editor's own save. If that fails, nothing is left: the text stays with the editor's message. An entry that can't be saved as it is offers no Save, says why, and offers **Leave without it**.
- Nothing is asked when nothing was changed, when the text is back as it was, or when it is saved, automatic saving included. An empty new note simply closes.
- Newer official data, Personal Sync and Check Online never replace a price being typed; they are shown once it is saved or given up.
- Text refused because of a sync conflict stays in its editor while the conflict is decided in Settings, without a question.

### 18.5 Approved design references

Approved prototypes and visual references establish the desired presentation direction.

They are not authoritative sources of business logic, operational information, or production sample data.

Do not copy placeholder content into production.

Do not substitute an unapproved visual design when a required reference is unavailable.

### 18.6 Accessibility

Support:

- Keyboard navigation.
- Visible focus indicators.
- Predictable tab order.
- Accessible control names.
- Appropriate status announcements.
- Sufficient color contrast.
- Status distinctions beyond color.
- Readable text.
- Light and Dark appearance.
- Reduced-motion preferences.
- Common Windows display-scaling configurations.

Avoid unnecessary focus traps.

Dialogs and popovers must restore focus appropriately.

### 18.7 Responsive behavior

Preserve usable layouts across supported window sizes and Windows display scaling.

Validate applicable behavior at:

- 100% scaling.
- 125% scaling.
- 150% scaling.

Do not claim Windows-specific visual or accessibility validation based only on non-Windows screenshots or headless tests.

---

## 19. Local storage, privacy, and reliability

### 19.1 Local-first storage

Store operational information locally by default.

Use the established versioned SQLite persistence architecture and approved supporting local files.

Do not introduce a server database.

### 19.2 Data ownership

Maintain separation between:

- Official cached information.
- Editable Passdown drafts.
- Manual display-price overrides.
- Persistent Operational Notes.
- Finalized historical records.
- Official price history.
- Device-local preferences.
- Personal Sync exchange files.
- Application update files.

Do not allow one information category to unintentionally overwrite another.

### 19.3 Compatibility and migrations

Preserve:

- Existing user data.
- Historical database migrations.
- Supported upgrade paths.
- Backup requirements.
- Integrity verification.
- Safe handling of unsupported newer schemas.

Do not require users to delete existing data to install an ordinary application update.

### 19.4 Privacy

Do not collect unnecessary personal information.

Do not collect employee credentials, payment information, or company authentication secrets.

Do not expose private operational information through diagnostic exports or release packages.

Use appropriately sanitized or synthetic test data.

### 19.5 Failure recovery

The application must remain usable when:

- Internet access is unavailable.
- An official source changes.
- A source temporarily fails.
- Future information has not been published.
- A product is unavailable.
- PDF output fails.
- A file cannot be accessed.
- Personal Sync temporarily fails.
- Windows scheduling cannot be configured.
- Application update discovery fails.

Communicate what remains usable and what recovery action is available.

### 19.6 Backup and restore of the operational data

Owner approval of 2026-12-28 (OPERATIONAL DATA BACKUP WINS); not in RC.17 or earlier. Every computer with operational data needs one successful backup and one test restore before RC.18 is installed on it.

- Two helpers of the Windows package, started by a double-click, back up and restore the data of the current Windows account. They are no part of the app: no new screen, no background service, no schedule.
- A backup holds everything the app keeps in its local data folder, also files the helper doesn't know. Left out are only the logs, the weather cache, empty lock and database side files, and the app's own database copies.
- It goes to another drive, never into the app's data, a sync folder or OneDrive. The app must be closed and can't use the data meanwhile. Every file and the database are checked on the drive; only then the backup gets its final name. An unfinished one keeps a name that says so.
- A restore checks the whole backup first, shows its date, contents and database version, and asks which case it is. A newer database than the helper knows is refused. The present data is set aside complete and can be put back; an interrupted restore leaves it complete.
- After a restore of data with Personal Sync on, no past date is finalized automatically until one complete sync has brought back the original records (§16.4, Stage 4). With sync off in the backup nothing can come back, and past dates are finalized from it as it is; the helper says so before the confirmation. RC.17 and earlier don't have this protection: they open a backup only while no day has ended since it was made.
- A computer whose app has no records after an interrupted restore isn't backed up; the helper asks for the earlier data to be put back.
- The identity of the computer is restored with the data: for the same computer, or for one that replaces it for good. An additional computer is never set up from a backup but through Personal Sync.
- A test restore copies and checks a backup in a folder of its own.
- Neither helper ever deletes anything. Recommended: weekly, before every update and after important changes; eight weekly backups and one a month for twelve months; a separate USB drive encrypted with BitLocker.

---

## 20. Application updates and distribution

### 20.1 Distribution

Provide the established portable Windows 11 x64 distribution.

The ordinary installation experience is:

1. Obtain an authorized application package.
2. Extract the complete package.
3. Launch the application.
4. Use the application without administrator permissions.

Preserve the approved application branding and executable identity.

### 20.2 Package requirements

Release packages must not include:

- Source code.
- Git metadata.
- Build intermediates.
- User databases.
- Personal Sync files.
- Private configuration.
- Signing keys.
- Credentials.
- Unrelated development artifacts.

Include appropriate user instructions and required dependency notices.

Browser runtime distribution is not required by the current product.

### 20.3 Application update experience

Preserve the established update system, including:

- Update discovery.
- Supported update channels.
- Update availability information.
- Release notes.
- Approved reminder behavior.
- Verified package download.
- Installation readiness checks.
- Safe application restart.
- Installation recovery.
- Rollback where supported.

Unsaved information (owner approval of 2026-12-29; applies to updates started from RC.18 on):

- While Restart and Install prepares the update, nothing can be typed.
- The update is not installed while anything typed is unsaved or could not be saved: Passdown, Early Ride Time, Morning Message, Placement and its locations, Operational Notes, or the Admissions roster, and since RC.19 a price being typed. The app stays open, keeps the text, names where it is, and Personal Sync and Placement Sync go on.
- Placement entries that were kept for the next start because they couldn't be saved postpone an update too, also those of an earlier run that Placement hasn't taken in yet. Ordinary closing may go on when they are safely kept; if they can't be kept, closing asks as in §10.8 (owner decision 2026-12-29).
- If the updater is already waiting for the app to close, the message says so, and until when closing the app installs the update. A retry never starts a second updater.
- **Not Now** cancels a waiting installation: closing the app then only closes it. The download stays, and the update is installed only after Restart and Install is chosen again. If the cancellation isn't possible, the app says so. An installation that has begun changing files is never interrupted (owner authorization of 2026-12-29).

### 20.4 Update integrity

Only trusted, verified application updates may be installed through the automatic update mechanism.

Preserve:

- Signed release manifests.
- Package verification.
- File-integrity verification.
- Version and channel compatibility.
- Protection against unintended downgrades.
- Safe extraction.
- Installation recovery.
- User-data protection.

Do not bypass verification for convenience.

### 20.5 Published release integrity

Published releases are immutable.

Never replace or modify a previously published release under the same version identity.

Clearly distinguish:

- Development builds.
- Local-test packages.
- Release candidates.
- Published releases.

Release publication requires explicit authorization.

---

## 21. Performance requirements

The application should remain responsive during ordinary operational use.

Prioritize:

- Fast application startup.
- Fast local date changes.
- Responsive navigation.
- Immediate ordinary editing feedback.
- Efficient product filtering.
- Responsive Calendar interaction.
- Efficient PDF preview updates.
- Reliable autosave.
- Bounded background activity.
- Efficient official retrieval.
- Stable resource consumption.

The original cached-date navigation target remains under 250 milliseconds on an appropriate Windows office computer.

Later approved performance targets and established benchmark baselines must be maintained in the relevant performance documentation.

Do not introduce artificial delays into ordinary operational interactions.

Background refresh, synchronization, preview generation, and update discovery must not unnecessarily interrupt active editing.

Preserve existing measured performance improvements unless an approved change requires a different approach.

Distinguish development-host measurements from actual Windows performance results.

---

## 22. Product acceptance criteria

### 22.1 Core application

- Application launches on supported Windows 11 x64 systems.
- Ordinary operation requires no administrator privileges.
- No mandatory external custom server, AI service, or account is required.
- Previously saved local information remains available offline.
- Existing user data survives supported upgrades.

### 22.2 Official information

- Official sources are used.
- Exact-date results are associated with the correct operating date.
- Unavailable or unpublished information is not fabricated.
- Failed retrieval preserves last-known-good information.
- Product absence is distinguished from retrieval failure.
- Date selection does not trigger online retrieval.
- Manual refresh preserves draft edits.
- Separate freshness policies remain effective.

### 22.3 Associate Passdown

- Date-specific drafts remain independent.
- Autosave preserves manual information.
- Official and manual hours remain distinguishable.
- Buyout behavior follows approved rules.
- North Gate and Avenue calculations are correct.
- Attendance and pre-solds are retained.
- ERT functionality remains correct.
- Daily Feature functionality remains available.
- Product inclusion and numeric overrides work.
- Show inclusion works.
- Notes and included persistent-note copies behave correctly.
- Changing dates does not mix draft information.

### 22.4 Products and pricing

- Supported official products are grouped correctly.
- Dynamic seasonal visibility works.
- Official prices remain unchanged by manual overrides.
- Price restoration works.
- Dated prices verified earlier for a date remain, marked previously verified, after the official calendar stops listing that date (§7.5).
- Price-history observations remain accurate.
- Membership and Season Pass offer distinctions are preserved.
- Unsupported products do not appear in operational documents.

### 22.5 Operations Calendar

- Calendar navigation works locally.
- Operating dates follow Eastern time.
- Operating status is represented accurately.
- Applicable events and Pass Perks appear correctly.
- Selected-date details remain consistent.
- Date navigation does not trigger unintended retrieval.
- Changed hours show the first and final hours and when the change was seen; a failed check changes nothing.
- "closed early" finds the twelve known dates of §9.4, all confirmed.
- A date without a record is never presented as unchanged.

### 22.6 Operational Notes

- Notes can be managed through approved workflows.
- Search and filtering work.
- Persistent notes remain independent of frozen included copies.
- Note data survives ordinary application restarts.
- Private note contents are protected.

### 22.7 History

- Finalized records remain immutable.
- Historical metadata can be searched and filtered.
- Stored final PDFs can be opened.
- Other versions of a date are listed with their own text and PDF; marking one as reviewed changes only its mark.
- PDF copies can be saved without modifying the original.
- Current official data does not change historical records.
- No unauthorized reopen or edit functionality is introduced.
- A deal whose price changed shows both prices and when the change was seen; a failed or partly read check never ends one.
- A search tells no match from a time this computer has no records of.

### 22.8 PDF output

- Preview represents the actual generated PDF.
- Latest applicable edits appear in document output.
- Stale results do not replace current-date output.
- Typical documents remain readable on US Letter paper.
- Black-and-white readability is maintained.
- Printing and saving work through approved workflows.
- Finalized PDFs remain unchanged.
- Existing approved templates are preserved.
- Where a Weather Outlook prints (§6.6), it adds no page, header height or overlap, shows no alerts, and is omitted when no valid forecast exists.

### 22.9 Personal Sync

- Synchronization remains optional.
- Supported records synchronize according to approved behavior.
- Conflicts are not silently overwritten.
- The live database never resides in the sync folder.
- Existing format compatibility is preserved.
- Device-local preferences remain local.
- Finalized history remains immutable.

### 22.10 Interface and accessibility

- Approved navigation remains consistent.
- Light and Dark themes remain usable.
- Keyboard navigation works.
- Focus is visible and predictable.
- Reduced-motion preferences are respected.
- Status is not communicated by color alone.
- Supported display scaling remains usable.
- Approved interface behavior is preserved.

### 22.11 Updates and release safety

- Update discovery does not prevent normal application use.
- Unverified update packages are rejected.
- Existing user data is protected during updates.
- Installation recovery remains available.
- Published release artifacts are not modified.
- Release packages contain no private user information.

### 22.12 Validation

Relevant automated tests, build checks, and required Windows validation must support claims of product acceptance.

Implementation completion, automated test success, Windows validation, product-owner approval, and release publication are separate statuses.

Do not represent one status as proof of another.

Deferred features are not active acceptance requirements.

### 22.13 Weather information (approved; released in RC.15)

These criteria apply once weather information (§6.6) is implemented:

- Every weather value shows its NWS source and its time, except the Morning Message weather line copied to Teams (§24.5; product-owner decision, 2026-12-10).
- Observed, forecast, alert, stale, and unavailable information are distinguishable without relying on color alone.
- Alerts cover both the North Carolina and South Carolina portions of the park, and expired alerts are never shown as active.
- Date selection and navigation cause no weather retrieval; startup, Passdown editing, autosave, PDF preview, printing, and navigation never wait for weather.
- A provider outage or failed refresh keeps last-known-good weather with an honest status and leaves the rest of the application usable.
- No weather data appears in Personal Sync, Passdown drafts, or finalized History snapshots; PDF output carries only the compact Passdown Weather Outlook of §6.6, never an alert.
- No weather information drives an operational decision automatically.

### 22.14 Morning Message (approved 2026-12-10; released in RC.16)

These criteria apply once the Morning Message (§24) is implemented:

- It shows the open date's passdown values, including unsaved edits, and never another date's.
- Opening it, editing its fields and copying never retrieve online data, save the passdown draft, change official data or change the date.
- Copy Formatted pastes into Microsoft Teams on the same Windows computer with bold labels and bullets; Copy Plain Text and the plain fallback carry the same words in the same order.
- The three existing Copy for Teams outputs are byte-identical to before.
- The weather line shows temperature, condition and rain chance without source, time or parentheses, and is left out when no forecast exists.
- Message-only text is kept per date on this computer, is never synchronized, and the retired Builder's files and sync folder are left untouched.

### 22.15 Admissions Placement (approved 2026-12-10; released in RC.16)

These criteria apply once Admissions Placement (§24A) is implemented:

- Placement is its own navigation section, after Passdown. It opens in Week view and offers Day, Week and Month views. (Superseded by Phase 40C, owner-approved 2026-12-11: it opens in Day view and offers Day, Week and Overview; see §24A.13.)
- Any date, past, today or future, can be opened and edited in Day or Week view; moving between dates never changes the Passdown date and never retrieves online data.
- Week and Month views show each date's park hours from saved official data; Week view marks unfilled spots on dates the park is open. (Superseded by Phase 40C: Day, Week and Overview show park hours from saved official data; unfilled tints and "spots to fill" counts are retired for factual counts.)
- Each date's placement is kept on this computer with no expiry, is never synchronized and is never written to logs.
- Copy from previous fills an empty or current date from the most recent earlier placement; Copy week to next week never overwrites a date that already has a placement.
- The same name in two locations on one shift is flagged without blocking.
- The placement picture lists every location that is not hidden (closed ones as Closed, unfilled ones with a dash) and pastes into Microsoft Teams on the same Windows computer. (Superseded by the Phase 40C board and then the Phase 40E adaptive list, §24A.6: one list of locations with names and the ones closed for the date, no separate Closed section, empty and automatically closed locations left out; it still pastes into Teams.)
- Phase 40C (approved 2026-12-11): each location's status follows its operating rule, the date's choices and the effective park operation from saved official data, with the reason in words; rules never fill in names, and empty locations are never reported as unfilled.
- Phase 40C: a location a rule closes takes no new names until opened for the date; names already there are kept and shown as a conflict.
- Phase 40C: Week hides confirmed park-closed dates with nothing placed (never buyout, manual-hours, unknown-hours or planned dates) and can show them again; Overview lists upcoming dates, saved history and search results, and opens a date in Day view without changing the Passdown date.
- Phase 40C: copies skip locations closed on the destination and confirmed park-closed dates, never carry Closed choices, and report what was skipped.
- Phase 40C: a placement file from Phase 40 opens unchanged with no rules file; rules live in their own file, so returning to an earlier build keeps every placement.
- With Include placement on, Copy Formatted carries the placement picture inside the Morning Message; Copy Picture copies the picture alone.
- Import reads the workbook without changing it, previews what it found, and never overwrites a date that already has a placement.

### 22.16 Guest Shows printing (approved 2026-12-11; released in RC.16)

These criteria apply once Print Shows (§12.1) is implemented:

- Print Shows prints and saves only the open date's guest show schedule, and the preview shows the same document Print and Save PDF use.
- Names, venues and every time match the verified official schedule for that exact date; nothing internal (ids, selection, notes, staffing, placement, prices, weather) appears.
- Dates without a verified schedule explain why and print nothing; a stale verified schedule prints only with an in-app caution.
- Opening, printing and saving never retrieve online data or change drafts, History, official data or the date; changing the date closes it.
- A typical schedule fits one US Letter page; longer ones paginate without split rows, lost headings or blank pages.
- Existing Passdown PDFs, templates and finalized History documents are unchanged.

---

## 23. Deferred Manager Passdown requirements

### 23.1 Status

**Deferred — not authorized for implementation.**

The Manager Passdown remains a potential future product capability.

The original detailed Manager requirements must be preserved in the archived greenfield specification.

### 23.2 Intended purpose

The original concept is an end-of-day Admissions communications and operational handoff document.

Potential future requirements include:

- Operating date and management information.
- Opening and closing managers.
- Staffing summaries.
- Operational success scores.
- Location status.
- Department notes.
- Priority issues.
- Operational actions.
- Carryover tasks.
- Training and recognition.
- Closing checklists.
- Management-only information.
- Separate Manager document generation.

These are historical deferred requirements, not authorization to implement them.

### 23.3 Unresolved decisions

Before the Manager workflow is authorized, confirm:

- Whether its audience is Admissions-only or broader park management.
- Required operational fields and privacy boundaries.
- Manager document orientation.
- Appropriate storage and synchronization behavior.
- Approved navigation and presentation.
- Current operational relevance of the historical requirements.

Do not automatically restore the original Phase 5 implementation plan.

---

## 24. Morning Message

### 24.1 Status and approval

Approved by the product owner on 2026-12-10 (`docs/phase39-morning-message.md`). Preconditions met before approval: a scripted HTML clipboard write was shown to paste with its formatting into Microsoft Teams (Mac host, 2026-12-10) and into a Chromium paste target on the Windows test machine (2026-12-10). Earlier "formatting lost" results came from copying in the Windows virtual machine and pasting on the Mac host, which carries plain text only.

Status: approved, implemented, owner-accepted on Windows overall and released in RC.16 (published 2026-12-12 UTC; §4.4).

### 24.2 Purpose and audience

The Morning Message is the daily Microsoft Teams post for team leads. It is assembled from the open date's passdown values and a few message-only fields, then copied to the clipboard for the user to paste and send in Teams. The application never posts to Teams itself.

### 24.3 Access

Since RC.19 (owner-approved plan, 2026-12-30; implemented, not released). Until RC.18 it was an overlay opened only from Associate Passdown.

- It is a page of its own, in the sidebar after Placement. Associate Passdown → Actions → Morning Message… opens the same page.
- It shows the message for the date open in Associate Passdown and says which date that is. Opening it never changes the date and never checks online. While that Passdown isn't loaded yet, the page says so and then shows the message by itself.
- Leaving the page saves what was typed.
- **Edit placement** (Stage 4, authorized 2026-12-31) opens the message's own date in Placement's Day view. **Back to Morning Message**, shown there only after that, saves the names and returns to the same date's message with the new names. Text or names that can't be saved keep their page open. The message page itself has no placement editor (owner, 2026-12-30).
- After copying, the page says when, and "changed since" if the message would read differently now. Nothing about this enters the copied text.
- The three existing Copy for Teams actions are unchanged: same entries, same plain-text output.

### 24.4 Content and order

1. Greeting — a remembered preference ("Good Morning!" by default).
2. Operations — park hours, Avenue and North Gate times, projected attendance, pre-solds and Early Ride Time, with the same wording and omission rules as Copy for Teams (§15.6), then a Weather line (§24.5).
3. DAP/Placement — a heading (on by default, can be switched off), an optional note and, when Include placement is on (the default) and the date has a placement, the placement picture (§24A.6) in Copy Formatted. Copy Plain Text cannot carry a picture and leaves the placement out; the preview says so. No other images are carried.
4. Prices — the Daily Admission and Fast Lane products selected for the PDF, with the PDF's names and effective prices. Prices that could not be re-verified today are shown as the last confirmed official prices. The message carries no note about it (product-owner decision, 2026-12-19, Phase 43B2; supersedes the earlier note); the application still says so beside the preview, and every other pricing warning, including the PDF's, is unchanged. Prices are never invented.
5. Tentative Break Plan — message-only text.
6. Reminders — message-only text. Lines starting with "- ", "* " or "• " become bullets; an indented bullet becomes a sub-bullet.
7. OD Notes — message-only text, same bullet rules, last.

A section with nothing to show is left out. Passdown values are read-only in the Morning Message; they are edited in Associate Passdown.

### 24.5 Weather line

- Uses the same NWS forecast summary as the PDF Weather Outlook (§6.6) for the open date and its park hours, read from the cached weather only (no retrieval).
- Shows temperature range, condition and rain chance where known, as plain text with no source or issue time and no parentheses (product-owner decision, 2026-12-10). The Morning Message's own weather choice is labelled as an NWS forecast in the application.
- Left out when no valid forecast exists; never invented; never an alert. Can be switched off (remembered).

### 24.6 Copying

- Copy Formatted places formatted text (coloured section headings, bullets, a blank line between sections) together with the same words as plain text. Copy Plain Text places plain text only.
- Emphasis (product-owner requests, 2026-12-19, Phases 43B and 43B2): bold is kept for the greeting, section headings, price categories, operations labels (hours, gates, attendance, pre-solds, Early Ride Time, weather), Tentative Break Plan locations (green) and break times (purple). Operations values, ticket names, prices, employee names and typed text are regular weight. Phase 43B had made the operations labels regular; the owner restored them in 43B2.
- A break time is a clock time typed on a Tentative Break Plan line that starts with a location, or one directly followed by "covered" on a line without a location. It is shown exactly as typed. Times anywhere else are not coloured.
- The preview shows the same bold over the plain words and colours the break times (a lighter purple in Dark). It does not show the copy's other colours or the greeting size.
- If formatted copy is unavailable or fails, the plain text is copied and the user is told.
- Copying never checks online, saves the passdown draft, finalizes or changes the date.

### 24.7 Storage and privacy

- Message-only text is saved per operating date on this computer, separately from the passdown draft, the PDF, History and official data. The most recent 60 dates are kept.
- It is never synchronized. Morning Message synchronization remains retired.
- It uses new local files. Files left by the retired Builder (`morning-message.json`, `morning-message-content.json`, `morning-message-sync-state.json`) and the retired `morning-message/` sync folder are never read, written or deleted.
- Message text is never written to logs.

### 24.8 Out of scope

Images inside the message (other than the placement picture, §24A.6), section re-ordering, Daily Feature in the message and Morning Message synchronization are not part of this approval. The placement grid was approved separately (§24A).

### 24.9 Retired Morning Message Builder (historical)

The Phase 29–30 Builder was retired on 2026-10-23. The following must not be reintroduced without explicit authorization:

- Its composer and production navigation.
- Its content-generation workflows and production dependencies.
- Morning Message synchronization.

Preserve required compatibility safeguards for historical local and synchronized files.

Retirement is not an instruction to delete historical user information.

---

## 24A. Admissions Placement

### 24A.1 Status and approval

Approved by the product owner on 2026-12-10 (`docs/phase40-admissions-placement.md`), to replace preparing the daily Admissions placement in an Excel workbook. Status: approved, implemented, owner-accepted on Windows overall and released in RC.16 (published 2026-12-12 UTC; §4.4). The owner may decide not to keep it; the branch `checkpoint/pre-admissions-placement` marks the source without it. The Phase 40C refinement (§24A.10–13, approved 2026-12-11) is implemented locally and awaits Windows validation and owner acceptance; `checkpoint/pre-placement-refinement` marks the source before it.

### 24A.2 Access, views and dates

Redesign approved by the product owner on 2026-12-10 after testing the first version on Windows ("i don't want to do it day by day i want like a zoomed out versions of it"; "move the placement next to passdown, calendar, history"). The first version (an overlay opened from Associate Passdown → Actions) is superseded and kept in commit `3378235`.

- Placement is a navigation section, after Passdown in the sidebar. Associate Passdown no longer has a Placement action.
- It opens in **Day** view on today (Phase 40C, owner-approved 2026-12-11; previously Week). A Day / Week / Overview / Insights switch changes the view (Month was retired in Phase 40C; Insights, §24A.15, was added in Phase 44B2); the section keeps its view and date while the user visits other sections.
- **Week view** (Monday–Sunday) shows one row per location and one column per date, with each date's park hours (or "Park closed") in its header. Open and Close names are typed directly into the grid; Breaker / Float AM 1–PM 2 are rows under the locations. Selecting a date's header opens it in Day view. Phase 40C (owner-approved 2026-12-11): confirmed park-closed dates with nothing placed are hidden, with "Park closed Mon 7, Tue 8 — hidden" and **Show closed days** (not remembered); private-buyout, manual-hours and unknown-hours dates and any date with names are never hidden, and a week that is closed every day still shows its dates. The shown dates share the width; below a readable minimum the grid scrolls sideways, and the location column and date headers stay in place while it scrolls. Empty cells are neutral (the unfilled tint is retired). The summary counts the week's dates by park operation — e.g. "2 operating days · 5 closed days", plus "N days not known" when hours are not known (Phase 40D polish, owner request 2026-12-11; supersedes the 40C count of assigned and closed locations): only a confirmed park closure counts as closed, a private buyout or manual-hours date is operating, unknown hours are never closed, all seven dates count whether or not closed days are hidden, and it never counts spots to fill. A cell for a location closed that date reads "Closed" (reason on hover); names on a location its rule closes are kept and shown as a conflict; each cell's menu offers Open / Closed / Follow its rule for this date and Clear names.
- **Day view** (Phase 40C) is the single-date editor. Its header shows the effective park hours (with Private buyout / Manual hours when they apply, or why the hours are not known) and, when known, the Avenue and North Gate opening times, plus **Edit hours in Passdown…**, which saves the placement and opens Passdown's Overview on that date — the one Placement action that changes the Passdown date, because the user chose it; hours, buyout and entrance overrides are edited only there. Each location row has Open and Close names and a **Status** in words: Assigned, the reason the location is open (e.g. "Open with the park"), the reason it is closed (e.g. "Closed — park closed", "Closed for this date"), a conflict ("Has names, but closed — …") or "—" for a manual location. Empty fields are neutral (no unfilled tint) and a closed location with no names shows a dash. Filters show All, Assigned, Unassigned or Closed locations; a row stays visible while it is being edited until the filter or date changes. A factual summary ("7 assigned · 4 closed · 2 open by rule") replaces counts of spots to fill. RC.19 Stage 7 (owner-approved 2026-12-31): the hours have their own line above the table, the table keeps a readable width instead of stretching across a wide window, and Copy Picture is in the page header beside Actions. Copy Picture is the primary action; Copy from previous date, Show / Hide picture preview, Import from Excel… and Edit locations and rules are in an **Actions** menu. The picture preview is hidden by default, shown under the table when the user turns it on, and that choice is remembered on this computer.
- **Overview** (Phase 40C, owner-approved 2026-12-11; replaces the retired Month view) is read-only and navigates by month. **Upcoming** lists every date of the shown month from today on with its park hours and a factual status — "Not started", "Park closed", or "Placement saved · 4 assigned · 1 closed" (counted as in Day view). **History** lists the shown month's saved placements before today, newest first. One search box finds saved placements by employee name, location or date across every saved date on the chosen side of today, and says what matched (e.g. "Synthetic Rivera — Admissions One, Close"). Selecting a date shows its park line, each location with names (Open / Close, a conflict when that location is closed that date), the closed locations and Breaker / Float; **Open placement** opens that date in Day view. The Overview never saves and never changes the Passdown date.
- Previous, next and today controls move by day, week or month (Overview) according to the view. Any date can be edited, including future dates.
- Moving between dates and views never changes the Passdown date, never retrieves online data and never saves the passdown draft. Edits are saved after a short pause and before changing date, view or section, and when the application closes.
- Park hours come from saved official data only (the Operations Calendar's local data). A date the park is closed is marked as closed; placement can still be entered.

### 24A.3 Content

- One row per location with an Open and a Close name, and a Closed choice for the location that day (since Phase 40C chosen from the row's status menu: Open for this date, Closed for this date, Follow its rule for this date, Set for a date range…, and Clear names on a conflict; see §24A.11).
- Breaker / Float: four slots, AM 1, AM 2, PM 1 and PM 2.
- Names are free text. Suggestions come from names already used in placements on this computer.
- The same name in two locations on the same shift is flagged; it does not block saving or copying.

### 24A.4 Locations

- The default locations are those of the Admissions placement workbook: Admissions One, Access Control (1220), Guest Services (1230), Waterpark Gate (1250), Toll Plaza (1260), Sales (1240), South Gate (1270), Guest Experience (1280), Lost & Found (1285), Training and Administration / Office.
- Locations can be added, renamed, reordered and hidden from the Placement section (Edit locations). Hiding a location keeps its past placements; a hidden location is not offered for new dates but still shows on a date that has names (or a saved Closed choice) for it. In Week view (Phase 40D polish, owner request 2026-12-11) a hidden location is a row only when one of the dates shown has names or a saved Closed choice for it; one whose only record is on a hidden park-closed date comes back with Show closed days. Hiding a location is separate from a seasonal or rule closure, and nothing is deleted or changed by it.

### 24A.5 Planning helpers

- Copy from previous (Day view) replaces the open date's placement with the most recent earlier date that has one. It says which date it copied.
- Copy week to next week (Week view) copies the shown Monday–Sunday week into the following week, only into dates with no placement. It says how many dates were filled and how many were left as they were.
- Phase 40C (owner-approved 2026-12-11, D7): both copies follow each destination date's park operation and location rules. Names are not copied to a location closed on the destination (the result names it and why); nothing is copied to a date the park is confirmed closed (Copy from previous says so and changes nothing; Copy week reports the skipped dates) — private-buyout, manual-hours and unknown-hours dates are eligible; per-date Closed choices are never copied (the destination's rules decide); Breaker / Float names are copied to eligible dates; existing placements on the following week are still kept.

### 24A.6 Output

- Copy Picture places a picture of the date's placement on the clipboard for pasting into Teams. **Phase 40E adaptive picture (owner-approved 2026-12-11 after reviewing real renders, `docs/phase40e-placement-picture-redesign.md`; supersedes the Phase 40C board described in the next paragraph, which is kept as history):**
  - A warm off-white picture (light whatever the application theme): two small gold and green accents, "Carowinds · Admissions Placement", the full date as the title ("Saturday, December 12, 2026" — never "Today's" / "Tomorrow's" / a weekday's placement, owner decision 2026-12-11 after reviewing the renders, so a picture read later still names its day), and on the right the effective park hours with whole hours shortened ("12 PM – 9 PM"; "Park closed" or why the hours are not known — never invented) and, only when they apply, Private buyout, Manual hours and changed Avenue / North Gate openings on one small line. No Morning Message content, gradients, shadows, icons, banners or badges.
  - One continuous list with a single Location | Opening | Closing heading row, in location order. Each row has a narrow accent in the location's stored colour, the location name with its number beneath (inline from eight rows), and the Opening and Closing names side by side, one line per person. Long names wrap and the row grows; names are never truncated.
  - Rows are the locations with at least one name in either field, plus the locations the user closed for that date (the date's Closed choice, shown as Closed | Closed in the normal row). Locations closed automatically — by their operating rule, a date-range exception or the park — and locations with no names are left out. **There is no separate Closed section.** A location with names that its rule closes still appears with its names. Text "Closed" typed into one field stays in that column as a status, the other field is unchanged; it is not an employee (not counted as assigned, no Admissions One check, no duplicate warning, never suggested).
  - Breakers appear in one softly tinted section headed "Breaker": every name from the four Breaker / Float fields, in field order, as equal names, with no AM / PM labels or empty placeholders; the section is left out when all four are empty. The four fields, their editor labels and saved data are unchanged.
  - The layout adapts by itself to the number of rows (spacious up to four, comfortable to seven, compact to eleven, high capacity beyond) and to the measured names: type, row spacing and column widths ease down as rows are added, with names never below 15 pt; the picture grows taller rather than shrinking content, with no limit on the number of locations. A quiet four-location day is a substantial landscape picture (about 3:2); one or two locations give a shorter picture. Preview, Copy Picture and the Morning Message use the same renderer. A date with no names and no breakers has no picture (closures alone are not a placement).
- (Superseded by Phase 40E above.) Phase 40C restyle (owner-approved 2026-12-11, `docs/phase40c-admissions-placement-refinement.md`; supersedes the 2026-12-10 "keep the current style" decision): a wide, landscape assignment board on a white background whatever the application theme — a compact navy header with "Admissions Placement", the full date and the effective park hours (or "Park closed" / why the hours are not known; hours are never invented), plus Private buyout, Manual hours and changed Avenue / North Gate opening times only when they apply; one softly tinted panel per location that has at least one name, in list order, with the location name and number and the Open and Close names side by side (names more prominent than labels; a missing side shows a dash); the locations closed that day — by the date's Closed choice, an exception or the location's operating rule — as a compact labelled "Closed" list; and the Breaker / Float slots that have names in one full-width footer. Locations with no names that are not closed are left out; a missing name is never shown as Closed. A location with names that its rule closes that day still shows as a panel with its names. Two columns of panels, three when there are more than eight; the picture grows taller as needed and never omits, truncates or shrinks content. A hidden location appears only on a date that has names (or its Closed choice) for it. No gradients, shadows, icons or decorative branding.
- When Include placement is on in the Morning Message (§24.4), Copy Formatted places the same picture (embedded 760 px wide since Phase 40C) inside the message under the DAP/Placement heading, and the Morning Message shows the picture beside its text preview. Copy Plain Text leaves the placement out. The Morning Message also offers Copy Picture, so the picture can be pasted separately if Teams drops a picture pasted inside formatted text.
- If the picture cannot be placed on the clipboard, the user is told; nothing else is copied in its place.

### 24A.7 Import from the workbook

- Reads one year's sheet (for example `2026`) of an `.xlsx` workbook the user chooses: dates in column A, each location's Open and Close names in the columns under its name, and Breaker / Float AM 1–PM 2.
- Reads only stored cell values; formulas are not evaluated. The workbook is never changed.
- Shows a summary before saving (dates found, dates that already have a placement, columns it could not match). It fills only dates with no placement, so running it again is safe.
- **RC.19 Stage 9 (owner's correction request of 2026-12-31, after an import brought in only one field):**
  - A heading matches with its number before, after or missing, and with "Admissions" in front. A location renamed here is still found by its original name or number. A heading that fits two locations matches neither.
  - A location's columns end where the next heading begins; one location's names never go into another's field. Without an Open/Close row the dates start directly under the headings.
  - The preview lists every location and Breaker / Float with the column each field comes from and on how many dates it has names, or "Not found in this sheet". Under "Not imported" it names every column with text that has no place here, rows with names but no date, and dates that are in the sheet twice (the lowest row is used).
  - A date typed as text without a year belongs to the sheet's year. A weekday that doesn't fit the date makes the row one without a date.
  - A date that already has anything saved is kept whole, also where a field is empty; the preview says so and names the dates when they are few.
- Phase 43D4A (owner brief 2026-12-20; released in RC.18): from today on, names Admissions One doesn't allow (§24A.14) are left out of the import and reported; the rest of the date is imported. Past dates are imported as written.

### 24A.8 Storage and privacy

- Placement is saved per date on this computer with no expiry, so earlier dates stay available to refer back to (product-owner decision, 2026-12-10).
- A save changes only the fields the user changed; every other name, location and date stays as it is saved. If a field's saved value changed after the screen read it, neither value is lost: the entry stays on screen unsaved, the message names both, and the user chooses **Keep My Entry** or **Use Saved Value**. Clearing a name is a change like any other. Copy from previous date is saved as a whole or not at all. An entry that can't be saved stays on screen and is tried again (Phase 43D1, owner brief 2026-12-19; owner-accepted on Windows 2026-12-19).
- **Phase 43D2A (owner brief 2026-12-19; accepted on Windows 2026-12-19, 20 of 20 checklist items):**
  - A change to the roster, the locations or the operating rules also saves only that change. If the same detail changed meanwhile, nothing is overwritten and the user is told. People with similar names are never merged.
  - An entry that could not be saved, is undecided, or is not allowed is kept on this computer when the app closes. The next time Placement is opened it is saved if the saved value is still the one it started from; otherwise the user chooses again. It never replaces a newer value. If it can't be kept either, closing is held back once with a warning.
  - A placement, roster or rules file that can't be read, or is from a newer version, is reported and left as it is; it is never shown as having nothing in it and never overwritten.
  - Ids of new locations can't repeat on another computer; existing ids don't change.
  - Two copies of the app open on one computer may be used; their saves take turns.
- It is not synchronized unless the user turns on Placement Sync (§24A.9A, off by default); its names are never written to logs.
- It is separate from the passdown draft, the PDF, History and official data. The PDF is unchanged.

### 24A.9 Out of scope

Staffing schedules and hours, employee scheduling, automatic assignment of names, labour forecasting or staffing optimization (location operating rules, §24A.10, decide only which locations operate), automatic detection of private events (only the existing Private Buyout override counts, owner decision D9 2026-12-11), a manager view, sharing placement with other people, import of years other than the chosen sheet, departments other than Admissions, and any synchronization other than the opt-in Placement Sync of §24A.9A.

**Placement synchronization (§24A.9A)** between the owner's own computers, as designed in `docs/phase43c-placement-personal-sync-architecture.md`, is no longer out of scope since Phase 43D4: it is a separate opt-in, off by default. (Until Phase 43D4 it was approved but not available: owner decision 2026-12-19; engine Phase 43D2B; first comparison, backup, restore and review Phase 43D3.)

Owner decisions of 2026-12-20 for that synchronization (Phase 43D3A, `docs/phase43d3a-placement-architecture-conformance-corrections.md`; where they differ from the Phase 43C document, these apply):

- Two locations with the same name stay separate by default. The owner may combine them after a preview of both histories and an explicit confirmation; never automatically. Every original location, assignment and rule history stays identifiable, differing entries become conflicts to review, and combining can't be taken back for all computers.
- Two roster entries with the same name both stay, with their own role and status, and are told apart by renaming one. Saying that they are one person is deferred to Placement Insights. Saved placements are never rewritten, and §24A.14 stays in force.
- A sync folder found in another place is used without asking only if it can be verified that it was moved. If the old place can't be checked, the owner compares and confirms first.
- The five newest usable backups and the newest damaged one are kept on each computer. A damaged one can't be restored.
- Placement synchronization can be on or off independently of Personal Sync.
- While a restore of Placement data is unfinished, Placement shows and saves nothing until it is finished.

Owner decisions of 2026-12-20 for Phase 43D4A (`docs/phase43d4a-placement-sync-integration-safety-corrections.md` §1):

- An unfinished restore without any usable backup may be ended with the data on this computer only after a copy was made and the files were shown to be one saved state. A confirmation alone is never enough.
- A person whose eligibility for Admissions One is contradictory between computers is refused there on every computer that knows of it, until it is decided.
- The Morning Message notice leaves out conflicts that are only about the roster.

### 24A.9A Placement Sync (Phases 43D4 and 43D4A; accepted on Windows 2026-12-21 with a local folder, never tested on a real OneDrive)

Authorized by the owner's Phase 43D4 brief of 2026-12-20 (owner decisions 1–4, `docs/phase43d4-placement-sync-production-integration.md` §1). Released in RC.18 (integration authorized by the owner 2026-12-29, `docs/placement-integration-rc18.md`); RC.17 shipped without it.

- **Off by default, its own choice.** Settings → Placement Sync has one switch. It is never turned on by itself: not for an upgrade from RC.16, not because Personal Sync, a sync folder, placement data or other computers' Placement files exist, and not after its saved choice became unreadable (that is off and is said). Turning Personal Sync on or off never changes Placement Sync, and the other way round. Both may use one folder; each keeps its own files.
- **Turning on** shares nothing by itself: it compares this computer with the chosen folder (also an empty one), shows the result, conflicts and same-named locations, and the privacy text, and only an explicit confirmation makes a backup, combines and starts. Cancelling changes nothing. The privacy text says: placements, the roster, locations, operating rules and colours are shared; the files hold employee names as readable text; the app doesn't encrypt them; anyone with access to the folder can read them; use an approved folder with restricted access; the local backups hold the same data.
- **Turning off** is saved at once, also while a synchronization is still finishing, and is off after a restart (Phase 43D4A). If it can't be saved, nothing synchronizes until the app closes, saving is tried again, and Settings says that it may be on after a restart. A choice that wasn't saved is never shown as on or complete. Turning off keeps everything: placements, open conflicts, changes not yet shared, backups and the folder. Turning on again for the same, confirmed folder goes on without another comparison; any other folder, or a changed one, is compared and confirmed first, and the folder in use stays in use until then.
- **While on**, saved changes are shared about 5 seconds after the last save, every 5 minutes, when Placement is opened (at most once a minute), with **Sync Now**, and once more when the app closes or installs an update (at most 2 seconds; what doesn't finish is continued at the next start). When an update is postponed and the app stays open, synchronization goes on (owner decision 2026-12-29). Only saved values are shared, never what is being typed. There are no timing settings.
- **Received changes** appear in Day, Week, Overview, the roster and the Morning Message picture without leaving the screen. A name being typed, its suggestion list, the keyboard focus, and any entry not saved yet are never replaced; if a newer value arrived for that field, saving asks as in §24A.8. New or removed locations are laid out once nothing is being entered.
- **Status** describes this computer only: Disabled, Turning off, Setup required, Ready, Synchronizing, Local synchronization complete, Changes waiting to synchronize, Destination unavailable, Confirmation required, Conflicts need review, Recovery required, Synchronization interrupted, Synchronization failed. It never says that other computers are up to date or that files were uploaded. When shared files were damaged or come from a newer version, and so were left out, the status says that some files couldn't be used or that an update is needed, never that synchronization is complete (owner decision 2026-12-29).
- **The folder's identity** (owner decision 2026-12-29, same rule as Personal Sync, §16.4): a folder that holds synchronized data but whose identity file is missing or unreadable never gets a new identity. Nothing is read, written or combined; Settings says so, saved changes wait, and synchronization goes on by itself once the file is back. A folder that was emptied completely must be compared and confirmed again.
- **After restoring older data** (operational backup, §19.6): a computer that shared newer values since that backup doesn't publish the old ones. Synchronization stops until the user has compared; values that differ become conflicts, and values only the other computers have come back. If nothing was shared from this computer since, synchronization goes on and takes in the newer values.
- **Conflicts** show as one quiet line in Placement ("2 synchronization conflicts need review.") with Review and Dismiss, and in Settings; nothing opens by itself, dismissing keeps them, and there is no default winner. The Morning Message screen mentions only what affects the placement of its own date (assignments, Breaker / Float, closures, and locations or rules that matter on that date), never a conflict about another date or only about the roster, and never copies that note (Phase 43D4A).
- **Locations combined** (owner decisions 2 and 3): decisions that locations are one place combine through each other (A = B and B = C make one location), are one row everywhere, keep every original history, and never choose between different values. Saying that two places are different is not remembered; they are separate until someone combines them.
- **Backups and restore** are reachable from Settings and Placement whether Placement Sync is on or off, the folder is away, or a restore note is damaged. A restore turns Placement Sync off (not Personal Sync); it isn't an undo for other computers.
- **An unfinished restore without a usable backup** (Phase 43D4A): Placement offers **Check current Placement data**. Everything is copied first, then checked. **Use this data and finish** appears only if every file can be read and together they are exactly one state saved before on this computer. Otherwise nothing changes and Placement stays closed with the reason. Placement Sync stays off afterwards until a new comparison is confirmed.
- **Leftover temporary files** of an interrupted write are removed only when they are surely the app's own and not in use (Phase 43D4A). This is ordinary deletion, not secure erasure.
- **Not part of it:** a real OneDrive validation (Phase 43E), Personal Sync's own repair (§16.4; validated together with Placement Sync in Phase 43S3 by automated tests), joining employee identities, dashboards and automatic staffing. Placement Insights is §24A.15.

### 24A.10 Location operating rules (Phase 40C)

Approved by the product owner on 2026-12-11 (`docs/phase40c-admissions-placement-refinement.md`, decisions D1–D9). The application decides when the park operates; Placement decides which locations operate; the user decides who works.

- **Effective park operation** comes from the Operations Calendar's existing classification (official hours with the date's saved manual-hours, private-buyout and Avenue / North Gate overrides applied by the single hours engine). Operating = open, open on manual hours, or private buyout (even when public hours are absent). Closed = confirmed closed with no buyout. Hours not checked, not published or unavailable = unknown: never treated as closed and never given invented hours. Placement does not interpret park hours itself and does not change how they are decided elsewhere. Overnight hours are not modelled anywhere in the application and are not added.
- Each location has one operating rule, set in **Edit locations and operating rules**: **Manual** (no automatic status), **Follows park operations**, **Selected weekdays**, **Seasonal** (one or more date ranges, each with its own weekdays; the last may have no last day yet), or **Closed until reopened** (no reopening date; different from hiding a location). Selected weekdays and Seasonal close the location on confirmed park-closed dates unless "Only when the park operates" is turned off. Outside every seasonal range the location is closed; a seasonal rule with no ranges behaves as Manual and says so.
- Initial rules: Access Control (1220), Guest Services (1230) and Toll Plaza (1260) follow the park; Waterpark Gate (1250) is Seasonal with no dates (the user enters each year's season; no dates are invented); every other location, and every new custom location, is Manual. Rules are matched by the stable location id, never by name.
- Rules decide availability only: an operating location is never given names automatically, an empty location is never treated as closed, and an empty location is never reported as a staffing failure.

### 24A.11 Manual exceptions (Phase 40C)

- A location can be set Open, Closed or "Follow its rule" for one date or a date range, without going to Settings.
- Precedence: (1) the date's own Closed choice saved with the placement, or a single-date exception; (2) a date-range exception — when several cover the date, the shortest range wins, then the most recently created; (3) the location's rule in effect on that date, using the effective park operation as an input. "Follow its rule" skips (1)–(2). The reason for an automatic status is shown in words.
- Exceptions are stored as dates and ranges, never as one record per day.

### 24A.12 History and storage of rules (Phase 40C)

- Rules are effective-dated: changing a rule applies from a chosen date (today by default) and earlier dates keep the status they had. Seasonal ranges are absolute dates, so a later season never changes an earlier one.
- Rules, rule versions, exceptions and each location's colour are kept in a separate local file beside the placements; the placement file's format is unchanged, so returning to an earlier build never loses rules or placements. Location colours are stored once and no longer change when locations are reordered. An unreadable rules file shows every location as manual, is never overwritten, and does not affect placements. Rules hold no names.

### 24A.13 Approved Phase 40C workspace changes — implemented

Approved on 2026-12-11. Day, Week and Overview are implemented (§24A.2); the Month view is retired.

- Month is retired and replaced by **Overview** (§24A.2).
- Day view, Week view, the Actions menu, date and range choices, the new-names block and rule-aware copies are implemented (§24A.2, §24A.3, §24A.5, §24A.11).
- A location an automatic rule closes cannot receive new names until it is opened for the date; names already there are never removed silently and are shown as a conflict to resolve. (Implemented in Day and Week.) Phase 42A (UX-05; owner-approved 2026-12-11, implemented, released in RC.16): in Week view such a cell also says "Closed · assigned" under the names (read by Narrator with the location, date and reason); amber remains a second cue, and a closed location without names shows no label.

### 24A.14 Admissions Roster (Phase 40D)

Approved by the product owner on 2026-12-11 ("Approve all", decisions R1–R10 in `docs/phase40d-placement-roster-week-performance.md`). Status: the roster and its Settings section (Milestone B) and suggestions with Admissions One eligibility (Milestone C) the side-by-side Week grid (Milestone D), the roster panel (Milestone E) and the performance work (Milestone F, no visible behaviour change) are **implemented**, as is the owner's post-implementation polish request of 2026-12-11 (roster panel Day-only, Week grid lines and widths, the operating-day week summary and hidden-location rows; marked "Phase 40D polish" below and in §24A.3–§24A.4) — local test package `RC16-Phase40D1-LOCALTEST` built 2026-12-11; Windows validation is pending.

- **Settings → Admissions Roster** (no new sidebar item) lists two groups: **Supervisor & Above** — may be placed at every location, including Admissions One, and Breaker / Float; **Team Leads** — every location except Admissions One, and Breaker / Float.
- A member has a stable id, a display name, a group and an active / inactive status; nothing else (no HR fields).
- The section can add one person, add several by pasting one name per line (a preview marks each line as new, already on the roster, listed twice, a possible duplicate, or needing attention; only new names are added, to the chosen group), search, rename, move between groups (promote), deactivate and reactivate, and show inactive members.
- Names are compared ignoring case and extra spaces and must be unique on the roster; a duplicate is never created silently. Two people with the same name are given distinguishing display names (for example a last initial) (R2). A name may not contain "/" or "," because placements use them to separate people.
- The roster is never filled automatically from past placements.
- Storage (R1): its own local file beside the placements, not synchronized unless Placement Sync is on (§24A.9A), names never logged. The placement file is unchanged. A roster file that cannot be read (or comes from a newer version) shows the roster as read-only and is never overwritten. Deactivating, renaming or moving someone never changes saved placements, and Overview search keeps finding past dates by the names saved then.
- **Typing names (implemented):** names are still typed freely. Suggestions come from the roster kept in memory, never from a disk read while typing: Admissions One suggests active Supervisor & Above only; every other location and Breaker / Float suggest the active roster (both groups) first, then names used before; inactive members are never suggested. In a field with several people ("A/B" or "A, B") the suggestion completes the person being typed and keeps the others. Arrow keys, Enter, Escape and Tab work as in any suggestion list. A name chosen from the suggestions — with the mouse or the keyboard — is the field's entry: leaving and returning to Placement, changing the date or view, a roster change, saving and restarting never put back the text typed to find it (Phase 43A correction of an owner-reported defect, 2026-12-18; the entry can still be edited, replaced or cleared).
- **Admissions One (implemented, R3, R4):** every name in the field must be an active Supervisor & Above member. The check happens when the field is left, never while typing, and the same rule applies in Day and Week. A new entry that fails stays on screen with the reason ("Admissions One needs Supervisor & Above: … Not saved."), is never saved and never appears in the picture; everything else on the date is still saved; changing the date or view, copies, import and Edit locations wait until it is corrected or cleared (the status line says so). Leaving the Placement section or closing the app saves everything else and drops only that entry. Until the roster has at least one active Supervisor & Above, Admissions One takes no new names and points to Settings → Admissions Roster.
- **Other locations (implemented, R5):** any text is allowed. Typing a known inactive member is allowed with a quiet note "Inactive on the roster: …"; nobody is added to the roster or reactivated automatically.
- **Existing records (implemented, R6):** saved and imported placements are never rewritten. An Admissions One entry saved before that today's rule would not allow is shown with "Saved earlier — …" on today and later dates (once the roster has a Supervisor & Above); past dates show it as it is. Excel import follows the rule from today on and keeps past dates as written (§24A.7, Phase 43D4A; until then import was not checked).
- **Unresolved eligibility and the check at the save (Phase 43D4A, owner decision 2026-12-20):** the rule is checked against the roster as it is saved at the moment of saving. If synchronization left contradictory details about a person's name, group or status open, and one of them would not allow Admissions One, new entries are refused on every computer that has received them ("… eligibility for Admissions One is unresolved. Review the roster conflict before assigning them.") until that is decided. Clearing is always possible, and saved entries stay.
- **Copies (implemented):** Copy from previous and Copy week to next week apply the same rule: Admissions One keeps only active Supervisor & Above names and inactive roster members are copied nowhere (Breaker / Float included). The result line reports what was copied, kept, skipped for a closed park or location, and "Left out by the roster: …".
- **Week grid (implemented, R7, R8):** one row per location; each shown date is a group of two subcolumns, Open and Close, under the date and its hours (the date still opens Day view). A location closed on a date shows one "Closed" across both. Cells show plain text until clicked or tabbed into, then become a field with the same suggestions and rule as Day; several people in one shift show one per line and the row grows so nobody is cut off; a long name is shortened with "…" and shown whole in the cell's tooltip. The status menu (⋯) appears on hover or keyboard focus and stays reachable with Tab. Breaker / Float is its own section below the locations, with AM 1, AM 2, PM 1, PM 2 one field per date. Dates share the width down to a readable minimum (two subcolumns of 100 px; 92 px before the Phase 40D polish) and the grid scrolls sideways below that; the location column and date headers stay in place. Phase 40D polish: a 2 px line between dates, a shorter hairline between Open and Close, and every other date lightly tinted so each date's two subcolumns read as one group; a long name is shown whole in the cell's tooltip and in its field while editing.
- **Roster panel (implemented, R9):** Day view only, shown at first since RC.19 Stage 7 (owner-approved 2026-12-31; hidden at first before; a computer that already saved a choice, or whose saved file is older than the panel, keeps it hidden), shown with the Roster button beside the day's summary or Actions → Show roster panel, and remembered on this computer. It lists the active roster in its two groups with where each person is placed that date (location and Open / Close, or Breaker / Float slot) or "Unassigned", a person placed at two locations on one shift marked, the summary "N of M roster members placed", a filter All / Placed / Unassigned and "Edit roster in Settings…" (saves the date first, then opens Settings at Admissions Roster). An entry Admissions One refuses is not counted. It is read-only: names are placed in the table. On a wide window it stands beside the table, with name and place on one line. On a narrow window it lies over the right edge of the table instead of squeezing it, opens only when asked for there, and that isn't remembered. Not in Week view, the picture or the Morning Message. Phase 40D polish (owner request 2026-12-11): Show / Hide roster panel is offered only in Day view — the Actions menu leaves it out in Week and Overview — and the Day choice is kept and restored on return; Week cells keep roster suggestions and the Admissions One rule. The placement picture never shows roster groups.

---

### 24A.15 Placement Insights (Phase 44B2; designs approved by the owner 2026-12-22; released in RC.18, owner's decision of 2026-12-29; accepted on Windows overall in the combined RC.18 check, 2026-12-30)

A fourth, read-only Placement view beside Day, Week and Overview: **People** and **Locations**, from one calculation. RC.19 Stage 7 (owner's decisions of 2026-12-31; design approved the same day, `docs/design/rc19-stage7-insights/`) redrew them and removed **Matrix** and **Gaps**, which the owner no longer wanted; **This year** and every other period stay. The counting rules are unchanged. Records: `docs/rc19-stage7-placement-insights.md`; earlier: `docs/phase44a-placement-insights-plan.md`, `docs/phase44b-placement-insights-visual-design.md`, `docs/phase44b2-placement-insights-implementation.md`.

- **What counts:** names in saved placements on dates before today. A **date** counts once, an **assignment** is one person in one field on one date; a name written twice in a field counts once. A location set to Closed for a date isn't counted, even with names. Everything says "placed"; every screen states that the numbers are planned placements, not attendance, hours, training or qualifications. There are no rankings, scores, targets, warnings, suggestions of who to place, or export; people are listed by name within their group.
- **Periods:** last 30 days, last 90 days (at first), this year, all saved dates. The dates of all four are shown side by side, the chosen one in bold; the choice decides "Most often", the bars, the summary and the listed dates. "Last placed" always looks at every saved date before today.
- **People:** Supervisor & Above, Team Lead and Inactive, each with the four counts, the location with the most dates in the chosen period ("72 of 120" of the person's dates, with a thin bar; the first in the list when equal), how many of the locations the person may be placed at were used, and when they were last placed. Someone's history is shown whatever their roster group or active status is today.
- **Locations:** the same by location, with the person placed there most often, how many of the active people it may take were placed, and "Closed for the whole period" where that applies.
- **The selected person or location:** this year so far, always, as a number and by month (a month to come, or before the first saved date, has no number rather than a zero); then every location, or every person, with the four counts and the last date. A line that can only be zero says why ("Supervisor & Above only", "Closed for the whole period"). At a location, active people come first, never placed and then longest ago, marked as an order by date and not a suggestion; inactive people follow where they have history. The selected line's opening and closing (AM and PM) counts and dates are below; a date opens in Day view.
- **Smaller windows** leave out "Most often", used locations and bars first, then the list's other periods; the chosen period, this year and the details' last date always stay.
- **Locations combined with §24A.9A** are one location and count once. Locations of the same name that nobody combined stay separate. Hidden locations appear, marked, only where they have history.
- **Names:** a name counts for a person only when it is exactly their roster name (ignoring case and extra spaces). Everything else counts for nobody, is said on each screen, and is listed with its dates in Actions → **Names to check**. Insights matches nothing by likeness and never changes a saved placement. Saying who such a name is, with undo, is approved in the plan but not implemented (Phase 44C, deferred by the owner until after RC.18; **Names to check** stays a read-only list); synchronizing those choices is deferred until the OneDrive checks of Phase 43E pass (Phase 44D).
- **Breaker and Float** are saved as one and are shown as one line, "Breaker and Float", said to be not separated, with AM and PM. Telling them apart needs a choice when a placement is entered: a possible later phase (44E), not approved for implementation.
- Nothing is saved or synchronized by Insights; the chosen view, period and person last until the application closes.

## 25. Product specification maintenance

This specification must remain aligned with explicitly approved product decisions.

Whenever an approved change affects:

- Product functionality.
- Business rules.
- Operational workflows.
- User-facing behavior.
- Product defaults.
- Product scope.
- Data ownership.
- Compatibility requirements.
- Privacy requirements.
- Acceptance criteria.

Update the affected specification in the same change set.

Identify the decision or approved phase record authorizing the change.

### 25.1 Requirements integrity

- Do not document accidental implementation behavior as intended functionality.
- Do not change approved requirements merely to make failing tests pass.
- Do not silently remove historical requirements.
- Explicitly supersede obsolete requirements.
- Preserve relevant historical decisions.
- Distinguish active, proposed, deferred, and retired functionality.
- Do not introduce new product functionality solely through a documentation update.

### 25.2 Architecture separation

Technical implementation details belong in the architecture documentation.

Development instructions belong in the tracked architecture documentation; local Claude Code instruction files (untracked since 2026-12-11, owner decision) may restate them but are not a repository requirement.

Historical implementation evidence belongs in phase and release records.

This specification should remain focused on product behavior and acceptance requirements.

### 25.3 Phase completion

Every completed phase or subphase must report:

- Product specification updated.
- Product specification reviewed, with no changes required.
- Or product specification discrepancy requiring approval.

Architecture documentation must be reviewed separately.

Do not declare a phase complete while relevant known specification conflicts remain unresolved.

### 25.4 Version-independent requirements

Do not hard-code temporary development information into this specification, including:

- Current Git branch.
- Current commit.
- Current development phase number.
- Current release version.
- Current database schema number.
- Current synchronization format number.
- Current test count.
- Current dependency versions.

Maintain these values in the appropriate current-state architecture, configuration, source, or release documentation.

---

## 26. Historical specification and supersession

This document supersedes the original greenfield Agent Build Specification as the active product specification.

Preserve the original document at:

`docs/archive/original-greenfield-build-spec.md`

The archived specification provides historical context, original operational requirements, and deferred Manager Passdown details.

It must not be treated as an active implementation plan.

In particular, the following historical requirements are superseded:

- Building the current application from scratch.
- Mandatory Manager Passdown implementation.
- Mandatory Manager navigation.
- Playwright browser fallback as a baseline dependency.
- Browser runtime distribution.
- Optional-only historical snapshots.
- Local-only operation without optional Personal Sync.
- The original sequential Phases 1 through 7 implementation plan.
- Original interface recommendations superseded by approved later designs.

Preserve enduring operational requirements unless explicitly superseded by approved later decisions.

When a historical requirement conflicts with this specification or a later approved product decision, investigate and document the applicable authority.

---

## 27. Final product principles

Carowinds Operations must remain:

- Accurate.
- Reliable.
- Responsive.
- Professional.
- Accessible.
- Local-first.
- Privacy-conscious.
- Maintainable.
- Compatible with existing user data.
- Suitable for everyday Carowinds operational use.

Operational correctness and user-data integrity take precedence over convenience, speculative improvements, and unnecessary architectural change.

Preserve what works. Improve deliberately. Implement only approved changes. Document accurately. Validate honestly.