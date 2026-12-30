# Google Photos Removal Experiment Implementation Plan

## Overview

Find out whether a program can move one exact Google Photos item to trash, using the link recorded in its Takeout metadata. The result answers PRD Open Question 1 (FR-007) and shapes roadmap slice S-06. The code is a throwaway probe, not product code.

## Current State Analysis

- The product code is an empty scaffold: `src/MediaArchive.CLI/Program.cs` only returns, and Core has no source files. Nothing in the solution is needed by, or changed by, this experiment.
- `scripts/build.ps1` builds `MediaArchive.sln` only, so a project outside the solution does not affect the product build or tests.
- Node 24 and .NET SDK 10 are installed. The repository has no browser automation code.
- FR-007 (`context/foundation/prd.md`, Open Question 1) is unproven: no general delete API was found, and removal by hand is the known route.

## Desired End State

An evidence record at `context/foundation/google-photos-removal-evidence.md` states whether FR-007 passed the success bar, what was observed, and what the user decided for S-06.

**Success bar:** 20 test items (photos and videos) are moved to trash by the script through their Takeout links, with no manual clicks after sign-in; each one is identified by file name and capture time before deletion; no other item is touched.

### Key Discoveries:

- Deleting a backed-up item in Google Photos also removes it from devices that have backup turned on. To keep the device copy, backup must be off on those devices first ([Google help](https://support.google.com/photos/answer/6128858?hl=en)).
- Since March 2025 the Library API manages only app-created content ([Google API updates](https://developers.google.com/photos/support/updates)).
- Google may reject sign-in from an automation-launched browser. Community reports suggest signing in by hand in a normally launched Chrome with its own profile, then attaching over the debugging protocol ([Playwright issue](https://github.com/microsoft/playwright/issues/19420)). Unverified.
- Google's terms restrict some automated access and bypassing protective measures, and allow account suspension ([terms](https://policies.google.com/terms)). Nothing specific to deleting one's own photos was found.
- Takeout metadata files carry `title`, `photoTakenTime.timestamp` and `url`; their file names vary and can be truncated, so match on content, not on the metadata file name.
- A previous probe's code was kept in `.tmp/` and is no longer in the repository (`context/foundation/samsung-s25-photo-20261111_222543-evidence.md`). This probe's source is kept.

## What We're NOT Doing

- No product code in `src/`, no change to `MediaArchive.sln`, no CLI contract.
- No year-based selection, storage report (FR-010) or integration with the archive.
- No permanent deletion and no emptying of trash.
- No scripting of the Google sign-in page, and no tricks to hide automation or get past a Google check.
- No headless mode and no large-volume (hundreds of items) run.
- No decision on the fallback before the results are in.

## Implementation Approach

A small .NET console project at `experiments/google-photos-removal/`, outside the solution, using the Microsoft.Playwright package to attach to a Chrome that the user started and signed in to. The work is ordered so that nothing is deleted until link reading and identity checking are proven.

The experiment runs on the real family account (user's choice). The guards are: a fixed manifest of the 20 test items, a hard cap of 20, move-to-trash only, and stop at the first mismatch or Google warning.

All personal data stays outside the repository, under `%LOCALAPPDATA%\MediaArchive\gp-experiment\`: the Chrome profile (it holds the signed-in session), the extracted Takeout, the manifest, run logs and screenshots.

## Critical Implementation Details

- **Ordering:** phone and tablet backup must be confirmed off before the first deletion. Test items must already be backed up before that.
- **Browser attach:** Chrome only allows remote debugging with a non-default `--user-data-dir`. Any local program can control the session while the debugging port is open, so close this Chrome after each session.
- **Fail closed:** if the file name or capture time cannot be read, treat the item as a mismatch. The info panel shows local time and the metadata is UTC, so compare in UTC.

## Phase 1: Test set and links

> **Decision update (2026-12-30):** the test set is **29 items**, not 20 (user's choice during implementation). Wherever this plan or a Progress title says 20, read 29: album and manifest size, success bar, `delete` cap, and the unattended run is 28 (`--limit 28`) after the single first item.
>
> **Decision update (2026-12-30): no Google Takeout** (user's choice). The manifest is built from a text file of the uploaded items' links: `manifest <links.txt> <manifest.json>`, entries `{ id, url }`. This replaces the Takeout export, the album requirement and the name/capture-time identity check in all phases. An item is verified when the opened page is exactly the requested link and the manifest is the user's own list of test items; name and time shown on the page are logged, not compared. The `self-test` covers that link-matching rule. The evidence record must state that links recorded by Takeout were not tested.

### Overview

Create the 20 test items and turn their Takeout metadata into a manifest.

### Changes Required:

#### 1. Probe project

**File**: `experiments/google-photos-removal/GooglePhotosRemovalProbe.csproj`, `Program.cs`, `README.md`

**Intent**: Create the throwaway console tool and document how to prepare the test set and run each command.

**Contract**: .NET 10 console app, not added to `MediaArchive.sln`, with the single package reference Microsoft.Playwright. Commands: `manifest <takeout-dir> <manifest.json>` and `self-test`; later phases add `check` and `delete`. `README.md` covers the Chrome launch command, the data folder and the test-set steps below.

#### 2. Manifest builder

**File**: `experiments/google-photos-removal/Manifest.cs`, `samples/`

**Intent**: Read every metadata file in the extracted Takeout and list the items that can be opened.

**Contract**: One entry per metadata file that has `title`, `photoTakenTime.timestamp` and `url`: `{ title, takenUtc, url }`. Files without all three are reported, not silently skipped. `samples/` holds invented metadata files (no real data), including one without a `url` and one non-item JSON.

#### 3. Test set

**File**: none (manual, described in `README.md`)

**Intent**: Give the experiment disposable items that are safe to delete.

**Contract**: One album containing exactly 20 new, disposable items: at least 5 taken with the phone and backed up, at least 3 videos, the rest uploaded from the PC. Export only that album with Google Takeout and extract it into the data folder.

### Success Criteria:

#### Automated Verification:

- Probe builds: `dotnet build experiments/google-photos-removal`
- `manifest` on `samples/` lists the valid entries and reports the invalid ones
- Product build is unaffected: `.\scripts\build.ps1`

#### Manual Verification:

- Test album holds exactly 20 disposable items in the required mix
- Manifest from the real export has 20 entries, each with a link

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful before proceeding to the next phase.

---

## Phase 2: Open and verify without deleting

### Overview

Prove that each link opens the intended item and that the script can tell.

### Changes Required:

#### 1. Browser attach and identity check

**File**: `experiments/google-photos-removal/PhotosPage.cs`, `Program.cs`

**Intent**: Attach to the signed-in Chrome, open each manifest link, read the item's details and compare them with the manifest. Locate the delete control without using it.

**Contract**: `check <manifest.json>` connects to `http://127.0.0.1:9222`. An item is verified only if the opened page is the requested item, the file name equals `title` exactly, and the capture time equals `takenUtc` to the minute. It reports per item `verified`, `mismatch` or `not found`, and saves a screenshot and a log line. A sign-in page, verification prompt or warning stops the run. `check` has no code path that can delete.

Page controls are discovered against the live UI. The UI language affects control names, so note the language used in `README.md`.

#### 2. Matching self-test

**File**: `experiments/google-photos-removal/Program.cs`

**Intent**: Test the matching rule without a browser, since a wrong match means deleting the wrong item.

**Contract**: `self-test` exits non-zero unless an exact match passes and these fail: different name, different minute, missing name, missing time. It also covers a time-zone conversion across midnight.

### Success Criteria:

#### Automated Verification:

- Probe builds: `dotnet build experiments/google-photos-removal`
- Matching self-test passes: `dotnet run --project experiments/google-photos-removal -- self-test`

#### Manual Verification:

- `check` reports 20 of 20 verified without any manual click after sign-in
- A deliberately altered manifest entry is reported as a mismatch
- Nothing in the account changed after the check run

**Implementation Note**: Do not start Phase 3 unless all 20 items verify. If links cannot open or identify items, skip to the evidence record and record FR-007 as failing by this route.

---

## Phase 3: Delete and decide

> **Decision update (2026-12-30):** the 29 items are also on the phone and the user accepts that they may be removed there. Device backup does not have to be off. `delete` takes the flag `--phone-copies-may-be-removed` in place of the typed backup confirmation. Progress 3.4 is waived, and 3.8 becomes "record what happened to the phone copies".
>
> **Decision update (2026-12-30): purge the test items** (user's request), replacing "no permanent deletion". After the trash run, `purge <manifest.json> --limit <n> --permanent` permanently deletes only the items the probe moved to trash, one by one, to free cloud storage. The trash is never emptied wholesale.

### Overview

Move one test item to trash, then the remaining 19 unattended, and record the outcome.

### Changes Required:

#### 1. Delete command

**File**: `experiments/google-photos-removal/PhotosPage.cs`, `Program.cs`

**Intent**: Move verified test items to trash, one at a time, confirming each removal.

**Contract**: `delete <manifest.json> --limit <n>`. Refuses a manifest with more than 20 entries. Requires the user to type a confirmation that device backup is off. For each entry: verify identity as in `check`, move to trash, confirm the item is gone from the library, log the result. Stops at the first mismatch, unexpected screen or Google warning, with no retry of the delete action. Skips items already logged as removed. The web viewer may offer a `#` shortcut for delete; verify before relying on it.

#### 2. Evidence record

**File**: `context/foundation/google-photos-removal-evidence.md`

**Intent**: Record what happened so S-06 can be planned without repeating the experiment.

**Contract**: Date, account type, UI language, item counts and mix, pass or fail against the success bar, how links and identity behaved, any Google challenges or warnings, effect on phone copies, trash retention as shown on screen, whether a restore worked, and the user's decision for S-06. No account details, links, file names of personal items or screenshots.

#### 3. Roadmap and PRD follow-up

**File**: `context/foundation/roadmap.md`, `context/foundation/prd.md`

**Intent**: Reflect the decision: update S-06's unknown, status and scope, and Open Question 1.

**Contract**: Edit only after the user states the decision. If phone copies are affected by cloud deletion, add that constraint to S-06 and note its interaction with S-04 and FR-018.

### Success Criteria:

#### Automated Verification:

- Probe builds: `dotnet build experiments/google-photos-removal`
- Matching self-test passes: `dotnet run --project experiments/google-photos-removal -- self-test`
- Evidence record exists: `context/foundation/google-photos-removal-evidence.md`

#### Manual Verification:

- Device backup confirmed off before the first deletion
- One item moved to trash and restored successfully, then removed again by the script
- Remaining 19 items moved to trash in one unattended run
- Trash shows only test items added by this experiment
- Phone copies of the phone-taken test items are still present
- User has decided what S-06 becomes

---

## Testing Strategy

### Unit Tests:

- The `self-test` command covers the matching rule; the probe gets no test project.

### Integration Tests:

- `check` against the live account is the end-to-end test with no side effects.

### Manual Testing Steps:

1. Note what is already in trash before the first deletion.
2. Run `check`, then alter one manifest time and confirm it is rejected.
3. Run `delete --limit 1`, restore the item from trash, and remove its line from the run log.
4. Run `delete --limit 1` again, then `delete --limit 19`.
5. Compare trash with the manifest and check the phone gallery.

## Performance Considerations

None for 20 items. Record the observed time per item in the evidence record; it indicates whether removing a whole year is practical.

## Migration Notes

None. Deleted items stay in trash for a limited period and can be restored there.

## References

- `context/foundation/prd.md`: FR-007, FR-010, FR-017, FR-018, Open Question 1
- `context/foundation/roadmap.md`: F-01, S-06
- `context/foundation/shape-notes.md`: Forward: technical-roadmap

## Progress

> Convention: `- [ ]` pending, `- [x]` done. Append ` — <commit sha>` when a step lands. Do not rename step titles.

### Phase 1: Test set and links

#### Automated

- [x] 1.1 Probe builds — 76e67ab
- [x] 1.2 `manifest` on samples lists valid entries and reports invalid ones — 76e67ab
- [x] 1.3 Product build is unaffected — 76e67ab

#### Manual

- [x] 1.4 Test album holds exactly 20 disposable items in the required mix — 76e67ab
- [x] 1.5 Manifest from the real export has 20 entries with links — 76e67ab

### Phase 2: Open and verify without deleting

#### Automated

- [x] 2.1 Probe builds — b9382fd
- [x] 2.2 Matching self-test passes — b9382fd

#### Manual

- [x] 2.3 `check` reports 20 of 20 verified — b9382fd
- [x] 2.4 Altered manifest entry is reported as a mismatch — b9382fd
- [x] 2.5 Nothing in the account changed after the check run — b9382fd

### Phase 3: Delete and decide

#### Automated

- [x] 3.1 Probe builds — 50a8ee6
- [x] 3.2 Matching self-test passes — 50a8ee6
- [x] 3.3 Evidence record exists — 50a8ee6

#### Manual

- [ ] 3.4 Device backup confirmed off before the first deletion
- [x] 3.5 One item trashed, restored and removed again — 50a8ee6
- [x] 3.6 Remaining 19 items trashed in one unattended run — 50a8ee6
- [x] 3.7 Trash shows only the test items — 50a8ee6
- [x] 3.8 Phone copies of phone-taken items are still present — 50a8ee6
- [x] 3.9 User has decided what S-06 becomes — 50a8ee6
