---
project: "Yet Another Media Archive"
version: 1
status: draft
created: 2026-12-30
updated: 2026-12-30
prd_version: 2
main_goal: quality
top_blocker: time  # import run time, not schedule: large data volume with the archive on an external USB drive
milestone_id: verified-archive-and-cleanup
milestone_seq: 1
milestone_status: open
---

# Roadmap: Yet Another Media Archive

> Derived from `context/foundation/prd.md` (v2) + auto-researched codebase baseline.
> Edit-in-place; archive when superseded.
> Slices below are listed in dependency order. The "At a glance" table is the index.

## Milestone

**M-1: Verified archive and safe cleanup** — Status: open

- **Intent:** Google Takeout archives become one verified, duplicate-free archive organised by year, and originals can then be removed from the phone and from Google Photos without risk of losing media.
- **Source materials:** `context/foundation/prd.md` (v2)
- **Done when:** every F-NN and S-NN below is `done`.
- **Scope anchors:** FR-001 to FR-020, the three Non-Functional Requirements, and Business Logic. The PRD has no user stories yet.

## Vision recap

A household has millions of media files, heavily duplicated and nested in folders, with new dumps arriving from several devices. The goal is a clearly organised archive without duplicates, so the family's devices and cloud storage can be freed safely.

## North star

**S-01: user can import a Takeout zip into a verified, duplicate-free archive** — every cleanup step is only safe if this works.

> "North star" here means the smallest end-to-end result that proves the product works. It is placed as early as its prerequisites allow, because everything else matters only if it succeeds.

## At a glance

| ID   | Change ID                       | Outcome (user can …)                                                          | Prerequisites | PRD refs                                                               | Status   |
| ---- | ------------------------------- | ----------------------------------------------------------------------------- | ------------- | ---------------------------------------------------------------------- | -------- |
| F-01 | google-photos-removal-experiment | (foundation) it is known whether one item can be removed through its link    | a test item in Google Photos with its link taken from Takeout metadata | FR-007, Open Question 1, Access Control (Google sign-in) | done |
| S-01 | verified-zip-import             | import a Takeout zip into year folders, without duplicates, every file verified | — | FR-001, FR-002, FR-003, FR-004, FR-011, FR-013, FR-014, FR-019, Business Logic | ready    |
| S-02 | large-import-run                | import a whole set of Takeout zips with progress and ETA, then release the zips | S-01 | FR-008, FR-011, FR-012, NFR (progress and ETA within 10%), NFR (feedback after 2 seconds) | proposed |
| S-03 | takeout-metadata-and-links      | keep each item's Takeout metadata and every Google Photos link                | S-01 | FR-005, FR-013, FR-015 | proposed |
| S-04 | phone-cleanup-by-year           | free phone space for chosen years, removing only exact verified matches       | S-01, phone connected over USB in File Transfer mode | FR-006, FR-009, FR-017, FR-018, FR-019, NFR (nothing removed unless verified) | proposed |
| S-05 | unlinked-items-list             | get a list of archived items to delete from Google Photos by hand             | S-03 | FR-016 | proposed |
| S-06 | google-photos-cleanup-by-year   | permanently remove archived media from Google Photos for chosen years, after device cleanup | F-01, S-03, S-04 | FR-007, FR-010, FR-017, FR-020, NFR (nothing removed unless verified) | proposed |

## Streams

Navigation aid — groups items that share a Prerequisites chain. Canonical ordering still lives in the dependency graph below; this table is the proposed reading order across parallel tracks.

| Stream | Theme                   | Chain           | Note                                                                 |
| ------ | ----------------------- | --------------- | -------------------------------------------------------------------- |
| A      | Import                  | `S-01` → `S-02` | Addresses the main risk, run time on large data, as early as possible. |
| B      | Metadata and manual list | `S-03` → `S-05` | Joins Stream A at `S-01`.                                            |
| C      | Phone cleanup           | `S-04`          | Joins Stream A at `S-01`.                                            |
| D      | Google Photos cleanup   | `F-01` → `S-06` | `S-06` also needs `S-03` from Stream B and `S-04` from Stream C.        |

## Baseline

What's already in place in the codebase as of `2026-12-30` (auto-researched + user-confirmed).
Items below assume these are present and do NOT re-scaffold them.

- **Frontend:** absent — not applicable; the product is a command-line tool.
- **Backend / API:** partial — .NET solution with CLI, Core and Tests projects; `src/MediaArchive.CLI/Program.cs` only returns, Core has no source files.
- **Data:** absent — no archive records or storage format; `context/contracts/data-model.md` is empty.
- **Auth:** absent — no Google sign-in; needed only for Google Photos cleanup.
- **Deploy / infra:** absent — no CI workflows; `tech-stack.md` plans GitHub Actions with manual releases. Local build and test scripts exist in `scripts/`.
- **Observability:** absent — `context/contracts/logging.md` is empty.

Also known: deleting one photo from a Samsung S25 over USB worked in a throwaway probe (`context/foundation/samsung-s25-photo-20261111_222543-evidence.md`). The probe code is not in the repository.

## Foundations

### F-01: Google Photos removal experiment

- **Outcome:** (foundation) it is known whether the app can remove one exact item from Google Photos through its recorded link, and the fallback is decided if it cannot.
- **Change ID:** google-photos-removal-experiment
- **PRD refs:** FR-007, Open Question 1, Access Control (Google sign-in)
- **Unlocks:** S-06; Open Roadmap Question 1
- **Prerequisites:** a test item in Google Photos with its link taken from Takeout metadata
- **Parallel with:** S-01, S-02, S-03, S-04, S-05
- **Blockers:** —
- **Unknowns:** —
- **Risk:** The only requirement that may be impossible; trying it early costs little and avoids building around a flow that cannot be delivered. Use a disposable item, since removal is destructive.
- **Status:** done

## Slices

### S-01: Verified Takeout import

- **Outcome:** user can point the app at a Takeout zip and get its media in year folders, stored unmodified, with identical content stored once and every archived copy verified.
- **Change ID:** verified-zip-import
- **PRD refs:** FR-001, FR-002, FR-003, FR-004, FR-011, FR-013, FR-014, FR-019, Business Logic
- **Prerequisites:** —
- **Parallel with:** F-01
- **Blockers:** —
- **Unknowns:**
  - Can a file's metadata sit in a different zip than the file itself? — Owner: team. Block: no.
  - How fast are writing and verifying on the external USB drive that will hold the archive? Measure on a representative batch. — Owner: team. Block: no.
- **Risk:** The archive's storage format is set here; if it needs rewriting as the archive grows, or cannot take the metadata added in S-03, large imports will suffer and early archives may need re-importing.
- **Status:** ready

### S-02: Large import run

- **Outcome:** user can import a whole set of Takeout zips, hundreds of GB, seeing files done / total and an ETA throughout, and then choose which zips to remove.
- **Change ID:** large-import-run
- **PRD refs:** FR-008, FR-011, FR-012, NFR (progress and ETA within 10%), NFR (feedback after 2 seconds)
- **Prerequisites:** S-01
- **Parallel with:** F-01, S-03, S-04, S-05, S-06
- **Blockers:** —
- **Unknowns:**
  - Where should temporary storage live: on the PC's own disk or on the external drive? It affects speed and free space. — Owner: user. Block: no.
  - Is an ETA within 10% achievable from the start of a run on a USB drive with mixed photo and video sizes? — Owner: team. Block: no.
- **Risk:** The main risk of this milestone: run time on a USB drive may be far longer than expected, so it is tested right after the first import works.
- **Status:** proposed

### S-03: Takeout metadata and Google Photos links

- **Outcome:** user can find each archived item's original Takeout metadata in the archive records, including the Google Photos link of every duplicate.
- **Change ID:** takeout-metadata-and-links
- **PRD refs:** FR-005, FR-013, FR-015
- **Prerequisites:** S-01
- **Parallel with:** F-01, S-02, S-04
- **Blockers:** —
- **Unknowns:** —
- **Risk:** Import the real collection, and remove its zips, only once this is in place; otherwise metadata and links may have to be recovered by exporting from Google again.
- **Status:** proposed

### S-04: Phone cleanup by year

- **Outcome:** user can choose years and have the app remove from the phone only originals that exactly match a verified archive file, see which differing files were kept, and see how much space was freed.
- **Change ID:** phone-cleanup-by-year
- **PRD refs:** FR-006, FR-009, FR-017, FR-018, FR-019, FR-020, NFR (nothing removed unless verified)
- **Prerequisites:** S-01, phone connected over USB in File Transfer mode
- **Parallel with:** F-01, S-02, S-03, S-05
- **Blockers:** —
- **Unknowns:**
  - Are Takeout copies byte-identical to the originals on the phone? If not, little space can be freed under FR-017. Check with a few real files before planning. — Owner: user. Block: no.
  - How long does reading phone files over USB to compare their content take for a full library? — Owner: team. Block: no.
- **Risk:** Comes before any Google Photos cleanup, so a device cannot upload removed items again. Deletion cannot be undone, so it follows verified import. Keep a second copy of the archive before running it on real data.
- **Status:** proposed

### S-05: List of items to delete by hand

- **Outcome:** user can get a list of archived items that have no Google Photos link and delete them by hand.
- **Change ID:** unlinked-items-list
- **PRD refs:** FR-016
- **Prerequisites:** S-03
- **Parallel with:** F-01, S-02, S-04, S-06
- **Blockers:** —
- **Unknowns:** —
- **Risk:** Small and safe; it depends only on recorded links and stays useful whatever F-01 finds.
- **Status:** proposed

### S-06: Google Photos cleanup by year

- **Outcome:** user can choose years, have the app permanently remove archived media from Google Photos after the devices are cleaned, starting with what frees most space for the time, and see how much cloud storage was freed.
- **Change ID:** google-photos-cleanup-by-year
- **PRD refs:** FR-007, FR-010, FR-017, FR-020, NFR (nothing removed unless verified)
- **Prerequisites:** F-01, S-03, S-04
- **Parallel with:** S-02, S-05
- **Blockers:** —
- **Unknowns:**
  - Do links from a Takeout export open the right item? F-01 used links copied by hand. — Owner: team. Block: no.
  - How does removal behave with thousands of items, and do large videos take longer? About 6 seconds per small item was observed. — Owner: team. Block: no.
- **Risk:** Permanent deletion leaves no way back in Google Photos, so it relies on the verified archive and the user's second copy.
- **Status:** proposed

## Backlog Handoff

| Roadmap ID | Change ID                        | Suggested issue title                                  | Ready for `/10x-plan` | Notes |
| ---------- | -------------------------------- | ------------------------------------------------------ | --------------------- | ----- |
| F-01       | google-photos-removal-experiment | Test removing one Google Photos item through its link  | yes                   | Run `/10x-plan google-photos-removal-experiment` |
| S-01       | verified-zip-import              | Import a Takeout zip into a verified, duplicate-free archive | yes             | Run `/10x-plan verified-zip-import` |
| S-02       | large-import-run                 | Run large imports with progress, ETA and zip removal   | no                    | Needs S-01 |
| S-03       | takeout-metadata-and-links       | Keep Takeout metadata and Google Photos links          | no                    | Needs S-01 |
| S-04       | phone-cleanup-by-year            | Remove verified media from the phone by year           | no                    | Needs S-01 |
| S-05       | unlinked-items-list              | List items without a Google Photos link                | no                    | Needs S-03 |
| S-06       | google-photos-cleanup-by-year    | Remove verified media from Google Photos by year       | no                    | Needs F-01, S-03 and S-04 |

## Open Roadmap Questions

1. Resolved (2026-12-30): **Can FR-007 be delivered?** Yes, by browser automation; see `google-photos-removal-evidence.md`.
2. **What are the user stories and their acceptance criteria?** None were captured; at least the main import-to-cleanup path needs a Given/When/Then story. — Owner: user. Block: none.
3. **What should happen when a long import is interrupted (cable pulled, PC sleeps, app stopped)?** The PRD does not say whether the run resumes. This matters given the data volume and the USB drive. — Owner: user. Block: none, but answer before planning S-01.

## Parked

- **Similar-looking duplicates** — Why parked: PRD §Non-Goals; only identical content counts.
- **Live phone import** — Why parked: PRD §Non-Goals; media enters only through Takeout archives.
- **Editing or re-encoding media** — Why parked: PRD §Non-Goals; files are stored as received.
- **Sharing or multi-user access** — Why parked: PRD §Non-Goals; one local profile only.
- **Backing up the archive** — Why parked: PRD §Non-Goals; the user keeps a second copy outside this product.
- **CI checks and release automation** — Why parked: no PRD requirement and no item depends on it; tests run locally. `tech-stack.md` plans it, so add it when wanted.

## Milestone History

## Done
- **F-01: (foundation) it is known whether the app can remove one exact item from Google Photos through its recorded link** — Archived 2026-12-30 → `context/archive/2026-12-30-google-photos-removal-experiment/`. Lesson: —.
