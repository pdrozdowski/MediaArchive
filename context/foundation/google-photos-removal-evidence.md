# Google Photos removal experiment — evidence

Date: 2026-12-30. Probe: `experiments/google-photos-removal/`. Plan: `context/changes/google-photos-removal-experiment/plan.md`.

## Verdict

**FR-007 can be delivered by browser automation**, for items identified by their Google Photos link. All 29 test items were moved to trash by the script with no manual clicks after sign-in, and the trash held only those items (it was empty before).

## Setup

- Real personal Google account, not a spare one.
- 29 new test items (26 photos, 3 videos), taken with the phone and backed up.
- Links were supplied by hand. **No Google Takeout export was used.**
- A separate Chrome profile, signed in by hand, with remote debugging; the script attached to it.
- Account language is Polish. The script opens every page with `?hl=en` and uses English button names.

## Results

| Step | Result |
|---|---|
| Open each link and confirm the item loaded | 29 of 29 |
| Invented link | Rejected as not found |
| Move to trash, single item | Passed, confirmed by opening it from trash |
| Move to trash, 28 items unattended | 28 of 28, about 5 to 8 seconds each |
| Restore from trash (by hand) | Worked, and the item returned to the phone |
| Permanent delete from trash, one by one | 29 of 29, trash empty afterwards |
| Sign-in blocks, verification prompts or warnings from Google | None seen |

## Observations that affect the product

- **Do not rely on cloud deletion to clean devices.** User's amendment after the experiment: removal in the cloud does not remove the items from devices, and a device can later upload them to the cloud again. Earlier in the same session the user saw the phone copy disappear when the item was trashed and return when it was restored, and the confirmation box names "devices with backup on". The difference was not investigated; it may depend on each device's backup setting. **Workflow: clean up devices first, cloud last**, which is safe in either case.
- **Storage.** The permanent-delete confirmation says items in trash do not count towards Google Account storage. Moving to trash is therefore enough to free space; permanent deletion only removes the ability to restore.
- **Trash retention** shown on screen: 30 days.
- **A missing item looks almost normal.** It keeps its address and still shows the delete button, with a spinner and a "not found" message. Any implementation must confirm the media itself has loaded.
- **Speed.** At about 6 seconds per item, 1,000 items take under 2 hours and 100,000 take about a week.

## How removal works, step by step

Recipe for implementing S-06. Working code: `experiments/google-photos-removal/PhotosPage.cs`. Verified with Microsoft.Playwright 1.66.1 for .NET on .NET 10 and Chrome 159, on 2026-12-30. Google can change the page at any time, so treat names and selectors as facts about that date.

### 1. Start Chrome and sign in by hand

```powershell
& "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" --remote-debugging-port=9222 --user-data-dir="$env:LOCALAPPDATA\MediaArchive\gp-experiment\chrome-profile"
```

- `--user-data-dir` must be a separate folder; Chrome does not allow remote debugging on the default profile.
- The user signs in in that window. The script never touches the sign-in page. The session stays in the profile for later runs.
- Any local program can control this Chrome while the port is open, so close it afterwards.

### 2. Attach to it

```csharp
using var playwright = await Playwright.CreateAsync();
var browser = await playwright.Chromium.ConnectOverCDPAsync("http://127.0.0.1:9222");
var page = await browser.Contexts[0].NewPageAsync();   // close the page when done, not the browser
```

No Playwright browser download is needed when attaching to an installed Chrome.

### 3. Addresses and language

| Purpose | Address |
|---|---|
| Item in the library | `https://photos.google.com/photo/<id>?hl=en` |
| Same item in trash | `https://photos.google.com/trash/<id>?hl=en` |
| Trash overview | `https://photos.google.com/trash?hl=en` |

Always add `?hl=en`: button names are then English whatever the account language is. Google may add `/u/<n>` to the path when several accounts are signed in.

### 4. Confirm the right item is on screen

Do this before every click. Wait up to 10 seconds for **all** of the following:

1. The address is still the requested item (`PhotoLinks.IsSameItem`). A redirect to `accounts.google.com` or `/sorry` means stop.
2. The media has loaded: exactly one of these, counting only elements wider than 200 px and visible (including opacity):
   - photo: an `img[aria-label]` that is `complete` with `naturalWidth > 0` (neighbouring items are preloaded but hidden);
   - video: an `iframe` whose `src` contains the item id.

The address and the delete button are **not** proof: a missing item keeps both and only adds a spinner and a "not found" message.

### 5. Move to trash

1. Open the library address and confirm the item (step 4).
2. Click the visible button named exactly `Move to trash`.
3. Wait for a visible `dialog` or `alertdialog`.
4. Inside it, click the button named exactly `Move to trash`.
5. Wait for the dialog to disappear, then 2 more seconds.
6. Proof: open the trash address for the same id and confirm the media loads there.
7. Record the id, so a later run skips it.

```csharp
await page.GetByRole(AriaRole.Button, new() { Name = "Move to trash", Exact = true })
    .Filter(new() { Visible = true }).ClickAsync();
var dialog = page.GetByRole(AriaRole.Dialog).Or(page.GetByRole(AriaRole.Alertdialog))
    .Filter(new() { Visible = true });
await dialog.WaitForAsync();
await dialog.GetByRole(AriaRole.Button, new() { Name = "Move to trash", Exact = true }).ClickAsync();
await dialog.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
```

### 6. Delete permanently (cannot be undone)

1. Open the trash address and confirm the item (media loaded, path contains `/trash/<id>`).
2. Click the visible button named exactly `Delete permanently`.
3. In the dialog, click the button named exactly `Delete`.
4. Wait for the dialog to disappear, then 2 more seconds.
5. Proof: open the trash address again; the media must **not** load.

Delete item by item. Do not use "Empty trash": it also destroys items the app did not put there.

### 7. Restore

On the trash address, click `Restore`. Restoring by hand was verified, and so was a scripted click on the button.

### 8. Stop rules

- Stop at the first unverified item, missing button or dialog, failed proof, sign-in page or Google warning.
- Never repeat a delete click automatically.
- Keep screenshots and a log of each run; they were how problems were diagnosed.

### If the English names stop working

Markers that were identical in Polish and English: the confirm button in a dialog has `data-mdc-dialog-button-default="true"`; the trash-view icons start with `M15 4V3H9v1H4v2h1v13` (delete permanently) and `M13 3c-4.76` (restore). The script does not use them.

## Not tested

- Whether the `url` recorded in a Takeout metadata file opens the right item. FR-007 depends on this.
- Matching an item to an archived file by name and capture time.
- Hundreds or thousands of items: throttling, blocks or account warnings.
- Old items, shared items, items in shared libraries, and items not backed up from this phone.
- Google's terms restrict some automated access; not seeing a warning here does not show the use is permitted.

## Decision for S-06

- Automate removal in Google Photos.
- Run it as the last step, after device cleanup.
- Delete permanently soon after moving to trash, without waiting for the 30-day retention.
- Order cleanup by space gained against time required, starting with the easy wins such as a few large videos (FR-020). Time per item was measured on small items only; whether large videos take longer to delete is untested.
