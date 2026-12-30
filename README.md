# Yet-Another-Media-Archive

Yet-Another-Media-Archive is a lightweight, local photo and video archiving tool that turns years of accumulated media dumps into one organised, duplicate-free archive, and then helps you safely free up space on your phone and in Google Photos.

> **Status: early development.** This page describes the goal of the first version. The features are not implemented yet.

## The problem

Family devices fill up with photos and videos. Copying them off again and again leaves a huge pile of files in nested folders, many of them duplicates. Sorting it by hand takes a lot of time, and deleting originals feels risky when you can't be sure a good copy exists.

The tool is meant for the computer-literate person in a household who looks after the family's media.

## How it is meant to work

1. **Export.** You download your media with [Google Takeout](https://takeout.google.com/), which provides the files and, for many of them, their metadata.
2. **Archive.** You point the command-line tool at the Takeout zips and your archive folder. It adds new media to a year-based folder structure and skips duplicates.
3. **Clean up.** You choose which years to remove from your phone and from Google Photos.

## Goals

- **No duplicates.** Files with identical content are stored once, whatever their names or folders.
- **Untouched media.** Files are never edited or re-encoded.
- **Verified copies.** The integrity of every archived file is checked.
- **Metadata is kept** whenever Takeout provides it.
- **Organised by year**, using metadata or the timestamp in the file name. Files with neither go to an "unknown date" group.
- **Built for large collections**: hundreds of GB and millions of files, with progress and an estimated time remaining.
- **Local first.** The archive lives on your own machine, with no server and no account for the tool itself. You sign in to Google only for Google Photos cleanup.

## Safety rules

Deleting is the riskiest part, so the design is deliberately cautious:

- An original is removed only if it exactly matches a verified file in the archive.
- Phone files that differ from the Takeout copy are kept and reported to you.
- Files with an unknown date are never removed by year.
- Takeout zips are removed only if you choose to.

This tool does not back up your archive. 
Keep a *second copy* on another disk before you delete originals.

## Open challenge: Google Photos cleanup

Google's API does not offer a general way to delete items from your library. The plan is to experiment with browser automation that opens each archived item and removes it, as you would by hand. This has not been proven to work yet. Items without a Google Photos link will be listed for you to delete manually.

## Not in the first version

- Matching visually similar or re-encoded photos and videos
- Importing directly from a phone
- Editing or converting media
- Shared or multi-user archives

## Development

The project is a .NET 10 solution. Run these from the repository root in PowerShell:

```powershell
.\scripts\build.ps1      # build
.\scripts\test.ps1       # build and run tests
.\scripts\buildRun.ps1   # build and run the CLI
```

