# Google Photos removal probe

A throwaway experiment: can a program move one exact Google Photos item to trash using the item's
link? It is not part of `MediaArchive.sln`.

## Data folder

Real links, the manifest, the browser profile and logs stay outside the repository, in
`%LOCALAPPDATA%\MediaArchive\gp-experiment\`. Never copy real links, file names or personal data
into the repository.

| Path in the data folder | Content |
|---|---|
| `uploaded-links.txt` | Input: one item link per line |
| `manifest.json` | Output of `manifest` |
| `chrome-profile\` | Profile of the Chrome used for the experiment |

## Test set

Use only new, disposable items that are safe to delete: at most 29, including at
least 3 videos and at least 5 taken with the phone and backed up from it. Put each item's link
(`https://photos.google.com/photo/<id>`) on its own line in `uploaded-links.txt`. Blank lines and
lines starting with `#` are ignored.

## Chrome

Start a separate Chrome with remote debugging and sign in by hand:

```powershell
& "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" --remote-debugging-port=9222 --user-data-dir="$env:LOCALAPPDATA\MediaArchive\gp-experiment\chrome-profile"
```

Close this Chrome after each session: while the port is open, any local program can control it.

## Commands

Run from the repository root.

### manifest

```powershell
$data = "$env:LOCALAPPDATA\MediaArchive\gp-experiment"
dotnet run --project experiments/google-photos-removal -- manifest "$data\uploaded-links.txt" "$data\manifest.json"
```

Writes one `{ id, url }` entry per item. Invalid lines and duplicate items are reported with their
line numbers and left out. No manifest is written, and the exit code is 1, when there are no valid
items or more than 29. An existing manifest file is then left unchanged.

To try the command on invented data:

```powershell
dotnet run --project experiments/google-photos-removal -- manifest experiments/google-photos-removal/samples/links.txt "$env:TEMP\gp-sample-manifest.json"
```

### check

Opens every manifest link in the signed-in Chrome and reports `verified` when the address is the
requested item and its photo or video has loaded. A missing item keeps its address and still shows
the delete button, so the address alone is not enough. All pages are opened with `?hl=en`, so the account language does not matter. It only reads: nothing is clicked. Screenshots, the labels of the page controls and a log
are written to a `check-<time>` folder next to the manifest. It stops at a sign-in or verification
page.

```powershell
dotnet run --project experiments/google-photos-removal -- check "$data\manifest.json"
```

### self-test

Tests the rule that decides whether the page on screen is the requested item.

```powershell
dotnet run --project experiments/google-photos-removal -- self-test
```

### delete

Moves up to `n` verified items to trash, one at a time, and confirms each by opening it from the
trash. It stops at the first unexpected screen and does not repeat a delete. Removed items are
listed in `removed.txt` next to the manifest and skipped next time; delete a line to process a
restored item again. With backup on, the phone copies are removed too. Items go to trash only; see `purge`.

```powershell
dotnet run --project experiments/google-photos-removal -- delete "$data\manifest.json" --limit 1 --phone-copies-may-be-removed
```

### purge

Permanently deletes, one by one, up to `n` items listed in `removed.txt`, to free cloud storage.
**This cannot be undone.** It never empties the trash, so other items in it are left alone. Deleted
items are listed in `purged.txt`.

```powershell
dotnet run --project experiments/google-photos-removal -- purge "$data\manifest.json" --limit 1 --permanent
```
