---
project: "Yet Another Media Archive"
context_type: greenfield
created: 2026-12-30
updated: 2026-12-30
checkpoint:
  current_phase: 8
  phases_completed: [1, 2, 3, 4, 5, 6, 7]
  gray_areas_resolved:
    - topic: product type
      decision: command-line tool, run from the PC terminal
    - topic: scale
      decision: small user count (single household or a handful); data volume hundreds of GB, millions of files
    - topic: deadline
      decision: no hard deadline
    - topic: context type
      decision: greenfield, built on the initialized project baseline (existing .NET solution scaffold)
    - topic: pain type
      decision: data stranded across devices; duplicates waste space and hide the real set; manual coordination overhead; unsafe cleanup
    - topic: primary persona scope
      decision: one person consolidating for a household
    - topic: why not already solved
      decision: existing tools don't handle multiple Android devices well
    - topic: access
      decision: local profile, data on the device, no server, no app accounts; Google sign-in for Google Photos cleanup
    - topic: roles
      decision: flat; one profile, no roles
    - topic: timeline
      decision: longer timeline chosen; 20-week MVP estimate
    - topic: guardrails
      decision: integrity verified for every archived file; metadata preserved; no original removed before archived copy is verified
    - topic: duplicate rule
      decision: duplicates are files with identical content, regardless of name or folder
    - topic: cleanup scope
      decision: removal limited to the years the user chooses; media from other years stays on device and in cloud
    - topic: challenge round
      decision: skipped by user; FR-001 to FR-013 confirmed without Socratic challenge notes
  frs_drafted: 19
  quality_check_status: accepted
product_type: cli
target_scale:
  users: small
  qps: low
  data_volume: "hundreds of GB, millions of files"
timeline_budget:
  mvp_weeks: 20
  hard_deadline: null
  after_hours_only: true
---

# Shape notes: MediaArchive

## Vision & Problem Statement

Pain (user's words): There are millions of files, with lots of duplication and nested folders. Media dumps keep arriving from multiple devices, and the result is a big mess. The goal is a clearly organised structure without duplicates.

Insight (user's answer): Existing tools do not handle multiple Android devices well.

Seed (README): a lightweight, local photo and video archiving tool that consolidates media from multiple Android devices, preserves metadata, detects duplicates, verifies file integrity, and safely cleans up originals from devices and from the cloud.

Moment and cost today (user's words): time, manual labor, and frustration spent managing millions of files.

## User & Persona

Primary persona: a computer-literate person in a household who manages the media archive for the family. They reach for the product when the family's devices are already choking because they are filled up with media.

## Access Control

Local profile; data lives on the device. No server, and the app has no accounts of its own. The user signs in with their Google account for Google Photos cleanup. Flat model: one profile, no roles.

## Success Criteria

### Primary
- The first-session flows work end to end: a phone dump is archived file by file, then the user is offered phone cleanup and cloud cleanup for the years they choose.

### Secondary
- After cleanup, the user sees how much space was freed and how many duplicates were removed.
- During import, the user sees progress as files done / total files, plus an ETA, so they know whether it takes 5 minutes or a week.

### Guardrails
- Integrity is verified for every archived file.
- Metadata from the original is preserved.
- No original is removed (on phone or in cloud) before the archived copy is verified.

## Sessions and flows (MVP)

Intake source (revised by user): media comes from Google Takeout archives (e.g., `takeout-20261112T090608Z-1-005.zip`), not from a live phone connection. Takeout also carries metadata, but not every photo has it, so metadata is preserved when it is available. The PC-to-phone connection is used only to remove media from the phone, not to import it.

Flow 1: The user obtains Google Takeout archives, which contain media from the phone plus metadata. The user runs the app on the PC. The app picks up the archives file by file and integrates each file into the media archive.

Flow 2: After archiving, the app offers to remove archived media from the phone to free space, for the years the user chooses. This uses the PC-to-phone connection.

Flow 3: After archiving, the app offers to clean up media in Google Photos, for the years the user chooses.

Scope note: Flows 2 and 3 depend on flow 1. Flow 3 adds Google Photos access. The user chose the longer timeline and estimates 20 weeks.

## Functional Requirements (draft, pending user confirmation)

- FR-001: User can provide Google Takeout archives as the source for an import. Priority: must-have
- FR-002: App can archive each media file from the Takeout archives one by one into the media archive, placing it into a year-based folder structure after the duplicate check. Priority: must-have
- FR-003: App can identify duplicates by identical content. Priority: must-have
- FR-004: App can verify the integrity of every archived file. Priority: must-have
- FR-005: App can preserve the original metadata from Takeout for each file where that metadata is available. Priority: must-have
- FR-006: User can choose years, and the app removes archived media from the phone for those years over a PC-to-phone connection. Priority: must-have
- FR-007: User can choose years, and the app removes archived media from Google Photos for those years, identifying each exact item by the Google Photos link recorded in its metadata. Priority: must-have
- FR-008: App can show import progress as files done / total, plus an ETA. Priority: must-have
- FR-009: After phone cleanup, App can show how much phone space was freed and how many duplicate media items were removed from the phone. Priority: nice-to-have
- FR-010: After Google Photos cleanup, App can show how much cloud storage was freed and how many duplicate media items were removed from Google Photos. Priority: nice-to-have
- FR-011: App can extract each Takeout zip into temporary storage, so the zip can be released once its media is archived. Priority: must-have
- FR-012: After archiving completes, App asks the user whether to remove each Takeout zip, and removes it only if the user chooses to. Priority: must-have
- FR-013: App stores each media file in the archive without any modification, and records its Takeout metadata in archive storage records when that metadata is available. Priority: must-have
- FR-014: App assigns a year to a file without metadata from the timestamp in its file name. Priority: must-have
- FR-015: App records the Google Photos link of every duplicate item, while storing the file only once. Priority: must-have
- FR-016: App lists archived items that have no Google Photos link, so the user can delete them by hand. Priority: must-have
- FR-017: App removes an original only if its content exactly matches a verified file in the archive. Priority: must-have
- FR-018: App keeps phone originals that differ from the Takeout copy and reports them to the user. Priority: must-have
- FR-019: App places files with no date in metadata or file name into an "unknown date" group and never removes them by year. Priority: must-have

## Timeline acknowledgment

Acknowledged on 2026-12-30: the 20-week MVP covering flows 1 to 3 requires sustained dedication over a longer timeline; user accepted.

## Business Logic

The app decides, without user intervention, which media in a given bulk is new to the archive and which is a duplicate, archives the new media, and then marks media from the user's chosen years in that bulk as safe to remove from the device and from Google Photos once it has been archived.

Inputs (user-facing): the bulk of media files and the path to the archive. Output: the archive grows with the new files, and the bulk becomes eligible for removal to free device and cloud storage. The user meets this rule in flows 1 to 3.

## Non-Functional Requirements

- Large imports (hundreds of GB, millions of files) keep showing progress (files done / total) and an ETA throughout the run. The ETA stays within 10% of the actual finish time.
- Nothing is removed from the device or from Google Photos unless its archive copy has been verified.
- Any operation longer than 2 seconds shows visible feedback that work is continuing.

## Non-Goals

- Similar-looking duplicates: only identical content counts as a duplicate. Visually similar photos and re-encoded videos are not matched.
- Live phone import: no direct phone-to-archive copy. Media enters only through Takeout archives.
- Editing or re-encoding media: files are stored exactly as received.
- Sharing or multi-user access: one local profile only, with no shared archive for other people.
- Backing up the archive: the user keeps a second copy of the entire archive on another disk, outside this product for now.

## Open Questions

1. Resolved: project name is "Yet Another Media Archive".
2. Resolved: moment and cost are time, manual labor, and frustration managing millions of files.
3. **What does "integrates into the archive" mean for a Takeout archive?** Resolved: each zip is extracted to temporary storage, and the user decides afterward whether to remove the zip (FR-011, FR-012). Media files are kept without any modification. Metadata is stored alongside them when available (FR-013). Exact storage form of the metadata is left to downstream design.
4. Resolved: first version estimated at 20 weeks (`mvp_weeks: 20`).

## Forward: technical-roadmap

- Google Photos removal (FR-007): experiment with a headless browser that replicates manual clicking, since manual removal is supported (user's plan). Feasibility is unproven. Takeout metadata holds a URL with the item's unique Google Photos id, so the exact item can be opened (user's observation). A regular (not headless) browser may be needed for Google sign-in and removal.

- Duplicate detection by identical content should use hashing to keep runs fast over hundreds of GB (user's note). The hashing method is a downstream decision.

## Forward: baseline

The repository already holds a .NET 10 solution scaffold (CLI, Core, Tests) and placeholder contracts. This is recorded for the downstream stack step. It is not a PRD decision.
