---
project: "Yet Another Media Archive"
version: 2
status: draft
created: 2026-12-30
context_type: greenfield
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

## Vision & Problem Statement

There are millions of files, with lots of duplication and nested folders. Media dumps keep arriving from multiple devices, and the result is a big mess. The goal is a clearly organised structure without duplicates. The cost today is time, manual labor, and frustration spent managing millions of files.

Existing tools do not handle multiple Android devices well.

## User & Persona

Primary persona: a computer-literate person in a household who manages the media archive for the family. They reach for the product when the family's devices are already choking because they are filled up with media.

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

## User Stories

# TODO: User Stories — see Open Questions

## Functional Requirements

### Import and archive
- FR-001: User can provide Google Takeout archives as the source for an import. Priority: must-have
- FR-002: App can archive each media file from the Takeout archives one by one into the media archive, placing it into a year-based folder structure after the duplicate check. Priority: must-have
- FR-003: App can identify duplicates by identical content. Priority: must-have
- FR-004: App can verify the integrity of every archived file. Priority: must-have
- FR-005: App can preserve the original metadata from Takeout for each file where that metadata is available. Priority: must-have

### Cleanup
- FR-006: User can choose years, and the app removes archived media from the phone for those years over a PC-to-phone connection. Priority: must-have
- FR-007: User can choose years, and the app removes archived media from Google Photos for those years, identifying each exact item by the Google Photos link recorded in its metadata. Priority: must-have
- FR-020: App can propose what to clean up first, comparing the space gained with the time required. Priority: must-have

### Progress and reporting
- FR-008: App can show import progress as files done / total, plus an ETA. Priority: must-have
- FR-009: After phone cleanup, App can show how much phone space was freed and how many duplicate media items were removed from the phone. Priority: nice-to-have
- FR-010: After Google Photos cleanup, App can show how much cloud storage was freed and how many duplicate media items were removed from Google Photos. Priority: nice-to-have

### Takeout handling and storage
- FR-011: App can extract each Takeout zip into temporary storage, so the zip can be released once its media is archived. Priority: must-have
- FR-012: After archiving completes, App asks the user whether to remove each Takeout zip, and removes it only if the user chooses to. Priority: must-have
- FR-013: App stores each media file in the archive without any modification, and records its Takeout metadata in archive storage records when that metadata is available. Priority: must-have
- FR-014: App assigns a year to a file without metadata from the timestamp in its file name. Priority: must-have
- FR-015: App records the Google Photos link of every duplicate item, while storing the file only once. Priority: must-have
- FR-016: App lists archived items that have no Google Photos link, so the user can delete them by hand. Priority: must-have
- FR-017: App removes an original only if its content exactly matches a verified file in the archive. Priority: must-have
- FR-018: App keeps phone originals that differ from the Takeout copy and reports them to the user. Priority: must-have
- FR-019: App places files with no date in metadata or file name into an "unknown date" group and never removes them by year. Priority: must-have

## Non-Functional Requirements

- Large imports (hundreds of GB, millions of files) keep showing progress (files done / total) and an ETA throughout the run. The ETA stays within 10% of the actual finish time.
- Nothing is removed from the device or from Google Photos unless its archive copy has been verified.
- Any operation longer than 2 seconds shows visible feedback that work is continuing.

## Business Logic

The app decides, without user intervention, which media in a given bulk is new to the archive and which is a duplicate, archives the new media, and then marks media from the user's chosen years in that bulk as safe to remove from the device and from Google Photos once it has been archived.

Inputs (user-facing): the bulk of media files and the path to the archive. Output: the archive grows with the new files, and the bulk becomes eligible for removal to free device and cloud storage. The user meets this rule in flows 1 to 3:

1. The user obtains Google Takeout archives, which contain media from the phone plus metadata, and runs the app on the PC. The app picks up the archives file by file and integrates each file into the media archive.
2. After archiving, the app offers to remove archived media from the phone to free space, for the years the user chooses.
3. After archiving, the app offers to clean up media in Google Photos, for the years the user chooses.

Cleanup order: devices first, Google Photos last, because a device that still holds an item can upload it again. In Google Photos, removed items are permanently deleted soon afterwards rather than left in trash.

## Access Control

Local profile; data lives on the device. No server, and the app has no accounts of its own. The user signs in with their Google account for Google Photos cleanup. Flat model: one profile, no roles.

## Non-Goals

- Similar-looking duplicates: only identical content counts as a duplicate. Visually similar photos and re-encoded videos are not matched.
- Live phone import: no direct phone-to-archive copy. Media enters only through Takeout archives.
- Editing or re-encoding media: files are stored exactly as received.
- Sharing or multi-user access: one local profile only, with no shared archive for other people.
- Backing up the archive: the user keeps a second copy of the entire archive on another disk, outside this product for now.

## Open Questions

1. Resolved (2026-12-30): **Can FR-007 be delivered?** Yes, by browser automation, shown on 29 test items (`google-photos-removal-evidence.md`). Still untested: whether links from a Takeout export open the right item, and large volumes.
2. **What are the user stories and their acceptance criteria?** None were captured; at least the main import-to-cleanup path needs a Given/When/Then story. Owner: user. Block: no.
