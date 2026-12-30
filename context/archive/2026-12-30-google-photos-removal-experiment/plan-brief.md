# Google Photos Removal Experiment — Plan Brief

> Full plan: `context/changes/google-photos-removal-experiment/plan.md`

> **Update 2026-12-30:** the test set is 29 items, not 20; read 29 wherever this brief says 20.
> No Google Takeout: the list comes from the uploaded items' links, and an item is checked by its link instead of name and time. Takeout links stay untested.

## What & Why

Find out whether a program can move one exact Google Photos item to trash using the link in its Takeout metadata. FR-007 is the only requirement that may be impossible, and the answer decides what roadmap slice S-06 becomes.

## Starting Point

The product is an empty .NET scaffold with no browser automation. No general delete API was found; removal by hand is the known route.

## Desired End State

An evidence record says whether 20 test items were removed correctly by script, what was observed, and what you decided for S-06.

## Key Decisions Made

| Decision | Choice | Why (1 sentence) |
| --- | --- | --- |
| Account | Real family account only | Your choice; it tests real conditions, guarded by a fixed list of test items. |
| Success bar | 20 items, photos and videos, no manual clicks after sign-in, no other item touched | One success would not show that it repeats or picks the right item. |
| Identity check | File name exact and capture time to the minute | A link alone should not be trusted before an irreversible-looking action. |
| Tooling | .NET Playwright, attached to a Chrome you sign in to | Same language as the product. |
| Location | `experiments/google-photos-removal/`, outside the solution | Keeps the source without touching the product build. |
| Deletion | Move to trash only | Mistakes stay restorable for a limited period. |
| Fallback | Decide after the results | Your choice. |

## Scope

**In scope:** a throwaway tool that builds a list from Takeout metadata, verifies items, and trashes the 20 test items; an evidence record; roadmap and PRD follow-up.

**Out of scope:** product code, year selection, storage reporting, permanent deletion, scripted sign-in, hiding automation, headless or large-volume runs.

## Architecture / Approach

Takeout metadata → manifest (name, time, link) → attach to signed-in Chrome → verify item → move to trash → log. Personal data and the browser profile stay in `%LOCALAPPDATA%\MediaArchive\gp-experiment\`.

## Phases at a Glance

| Phase | What it delivers | Key risk |
| --- | --- | --- |
| 1. Test set and links | 20 disposable items and their manifest | Metadata may lack usable links |
| 2. Verify without deleting | Proof that each link opens the intended item | Google blocks the session, or details cannot be read |
| 3. Delete and decide | Verdict and S-06 decision | Wrong item, account warning, or phone copies removed |

**Prerequisites:** Chrome, your Google account, the phone, and a Takeout export of the test album (Google may take a while to prepare it).
**Estimated effort:** about 2 to 3 sessions across 3 phases.

## Open Risks & Assumptions

- Deleting in Google Photos also removes copies on devices with backup on, so backup must be off first.
- Google's terms restrict some automated access; an account warning or suspension is possible and would affect the real account.
- A passing result with 20 items does not show that thousands will work.
- The web page can change at any time and break the script.

## Success Criteria (Summary)

- You know whether FR-007 can be delivered this way.
- No item outside the test set is touched.
- S-06 has a decided direction.
