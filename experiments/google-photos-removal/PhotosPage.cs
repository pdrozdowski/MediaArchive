using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

namespace GooglePhotosRemovalProbe;

/// <summary>Works in the signed-in Chrome. Only <see cref="DeleteAsync"/> and <see cref="PurgeAsync"/> click anything.</summary>
public static class PhotosPage
{
    private const string DebuggingEndpoint = "http://127.0.0.1:9222";


    // Every page is opened in English, so the button names below work whatever the account language is.
    private const string Language = "?hl=en";
    private const string MoveToTrash = "Move to trash";

    public static async Task<int> CheckAsync(string manifestPath)
    {
        var entries = Manifest.Load(manifestPath);
        var runFolder = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,
            $"check-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(runFolder);

        using var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.ConnectOverCDPAsync(DebuggingEndpoint);
        var page = await browser.Contexts[0].NewPageAsync();
        var verifiedCount = 0;

        try
        {
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                await page.GotoAsync(entry.Url + Language);
                var shown = await WaitForMediaAsync(page, entry.Id);

                if (PhotoLinks.IsBlockedPage(page.Url))
                {
                    Console.Error.WriteLine("Stopped: Google asks for sign-in or verification.");
                    return 1;
                }

                var verified = shown && PhotoLinks.IsSameItem(page.Url, entry.Id);
                verifiedCount += verified ? 1 : 0;
                var result = verified ? "verified" : shown ? "mismatch" : "not found";
                var number = index + 1;

                await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, $"{number:00}.png") });
                await File.WriteAllTextAsync(
                    Path.Combine(runFolder, $"{number:00}-controls.json"),
                    await ReadControlsAsync(page));
                await File.AppendAllTextAsync(
                    Path.Combine(runFolder, "log.txt"),
                    $"{number:00} {result} {entry.Id} -> {page.Url} | {await page.TitleAsync()}{Environment.NewLine}");
                Console.WriteLine($"{number:00}/{entries.Count} {result}");
            }
        }
        finally
        {
            await page.CloseAsync();
        }

        Console.WriteLine($"Verified {verifiedCount} of {entries.Count}. Details: {runFolder}");
        return verifiedCount == entries.Count ? 0 : 1;
    }

    /// <summary>
    /// Moves up to <paramref name="limit"/> verified items to trash. Stops at the first thing it does
    /// not expect and never repeats a delete. Items already in removed.txt are skipped.
    /// </summary>
    public static async Task<int> DeleteAsync(string manifestPath, int limit)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        var removedPath = Path.Combine(folder, "removed.txt");
        var removed = File.Exists(removedPath) ? File.ReadAllLines(removedPath).ToHashSet() : [];
        var pending = Manifest.Load(manifestPath).Where(e => !removed.Contains(e.Id)).Take(limit).ToList();
        var runFolder = Path.Combine(folder, $"delete-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(runFolder);

        using var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.ConnectOverCDPAsync(DebuggingEndpoint);
        var page = await browser.Contexts[0].NewPageAsync();

        try
        {
            Console.WriteLine($"Items in trash before: {await CountTrashAsync(page)}");

            for (var index = 0; index < pending.Count; index++)
            {
                var entry = pending[index];
                var number = index + 1;
                var watch = Stopwatch.StartNew();

                await page.GotoAsync(entry.Url + Language);
                if (!await WaitForMediaAsync(page, entry.Id)
                    || !PhotoLinks.IsSameItem(page.Url, entry.Id))
                {
                    Console.Error.WriteLine($"Stopped at {number}: the item was not verified.");
                    return 1;
                }

                await page.GetByRole(AriaRole.Button, new() { Name = MoveToTrash, Exact = true })
                    .Filter(new() { Visible = true })
                    .ClickAsync();
                var dialog = page.GetByRole(AriaRole.Dialog)
                    .Or(page.GetByRole(AriaRole.Alertdialog))
                    .Filter(new() { Visible = true });
                await dialog.WaitForAsync(new() { Timeout = 10_000 });
                await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, $"{number:00}-dialog.png") });
                await dialog.GetByRole(AriaRole.Button, new() { Name = MoveToTrash, Exact = true })
                    .ClickAsync(new() { Timeout = 10_000 });
                await dialog.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 15_000 });
                await page.WaitForTimeoutAsync(2000);

                // Proof of removal: the item now opens from the trash.
                await page.GotoAsync($"https://photos.google.com/trash/{entry.Id}{Language}");
                var inTrash = await WaitForMediaAsync(page, entry.Id) && page.Url.Contains($"/trash/{entry.Id}");
                await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, $"{number:00}-after.png") });
                if (!inTrash)
                {
                    Console.Error.WriteLine($"Stopped at {number}: delete clicked but not confirmed in trash.");
                    return 1;
                }

                await File.AppendAllTextAsync(removedPath, entry.Id + Environment.NewLine);
                Console.WriteLine($"{number:00}/{pending.Count} removed in {watch.Elapsed.TotalSeconds:0.0} s");
            }

            Console.WriteLine($"Items in trash after: {await CountTrashAsync(page)}");
            return 0;
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, "stopped.png") });
            Console.Error.WriteLine($"Stopped, see {runFolder}: {exception.Message}");
            return 1;
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    /// <summary>
    /// Permanently deletes, one by one, up to <paramref name="limit"/> items this probe moved to
    /// trash. It never empties the trash, so anything else in there stays. This cannot be undone.
    /// </summary>
    public static async Task<int> PurgeAsync(string manifestPath, int limit)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        var removed = File.ReadAllLines(Path.Combine(folder, "removed.txt")).ToHashSet();
        var purgedPath = Path.Combine(folder, "purged.txt");
        var purged = File.Exists(purgedPath) ? File.ReadAllLines(purgedPath).ToHashSet() : [];
        var pending = Manifest.Load(manifestPath)
            .Where(e => removed.Contains(e.Id) && !purged.Contains(e.Id))
            .Take(limit)
            .ToList();
        var runFolder = Path.Combine(folder, $"purge-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(runFolder);

        using var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.ConnectOverCDPAsync(DebuggingEndpoint);
        var page = await browser.Contexts[0].NewPageAsync();

        try
        {
            Console.WriteLine($"Items in trash before: {await CountTrashAsync(page)}");

            for (var index = 0; index < pending.Count; index++)
            {
                var entry = pending[index];
                var number = index + 1;
                var trashUrl = $"https://photos.google.com/trash/{entry.Id}{Language}";

                await page.GotoAsync(trashUrl);
                if (!await WaitForMediaAsync(page, entry.Id) || !page.Url.Contains($"/trash/{entry.Id}"))
                {
                    Console.Error.WriteLine($"Stopped at {number}: the item was not found in trash.");
                    return 1;
                }

                await page.GetByRole(AriaRole.Button, new() { Name = "Delete permanently", Exact = true })
                    .Filter(new() { Visible = true })
                    .ClickAsync();
                var dialog = page.GetByRole(AriaRole.Dialog)
                    .Or(page.GetByRole(AriaRole.Alertdialog))
                    .Filter(new() { Visible = true });
                await dialog.WaitForAsync(new() { Timeout = 10_000 });
                await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, $"{number:00}-dialog.png") });
                await dialog.GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true })
                    .ClickAsync(new() { Timeout = 10_000 });
                await dialog.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 15_000 });
                await page.WaitForTimeoutAsync(2000);

                await page.GotoAsync(trashUrl);
                if (await WaitForMediaAsync(page, entry.Id))
                {
                    Console.Error.WriteLine($"Stopped at {number}: the item is still in trash.");
                    return 1;
                }

                await File.AppendAllTextAsync(purgedPath, entry.Id + Environment.NewLine);
                Console.WriteLine($"{number:00}/{pending.Count} permanently deleted");
            }

            Console.WriteLine($"Items in trash after: {await CountTrashAsync(page)}");
            return 0;
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(runFolder, "stopped.png") });
            Console.Error.WriteLine($"Stopped, see {runFolder}: {exception.Message}");
            return 1;
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private static async Task<int> CountTrashAsync(IPage page)
    {
        await page.GotoAsync("https://photos.google.com/trash" + Language);
        await page.WaitForTimeoutAsync(4000);
        return await page.EvaluateAsync<int>(
            """
            () => new Set([...document.querySelectorAll('a[href*="/trash/"]')].map(a => a.href)).size
            """);
    }

    /// <summary>
    /// The address alone proves nothing: a missing item keeps its link and still shows the delete
    /// button. Require the media itself. A photo is the one large visible labelled image (neighbours
    /// are preloaded but hidden); a video plays in a visible frame whose address carries the item id.
    /// </summary>
    private static async Task<bool> WaitForMediaAsync(IPage page, string id)
    {
        try
        {
            await page.WaitForFunctionAsync(
                """
                id => {
                    const visible = e => e.getBoundingClientRect().width > 200
                        && e.checkVisibility({ visibilityProperty: true, opacityProperty: true });
                    const photos = [...document.querySelectorAll('img[aria-label]')]
                        .filter(e => visible(e) && e.complete && e.naturalWidth > 0);
                    const players = [...document.querySelectorAll('iframe')]
                        .filter(e => visible(e) && e.src.includes(id));
                    return photos.length + players.length === 1;
                }
                """,
                id,
                new() { Timeout = 10_000 });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Lists the labelled controls on the page, to find the names the live UI uses.</summary>
    private static async Task<string> ReadControlsAsync(IPage page)
    {
        var controls = await page.EvaluateAsync<JsonElement>(
            """
            () => [...document.querySelectorAll('[aria-label]')]
                .filter(element => element.checkVisibility({ visibilityProperty: true, opacityProperty: false }))
                .map(element => ({
                    tag: element.tagName.toLowerCase(),
                    role: element.getAttribute('role'),
                    label: element.getAttribute('aria-label'),
                }))
            """);
        return JsonSerializer.Serialize(controls, new JsonSerializerOptions { WriteIndented = true });
    }
}
