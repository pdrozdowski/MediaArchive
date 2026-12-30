using System.Text.Json;
using Microsoft.Playwright;

namespace GooglePhotosRemovalProbe;

/// <summary>Read-only checks against the signed-in Chrome. Nothing here clicks or presses keys.</summary>
public static class PhotosPage
{
    private const string DebuggingEndpoint = "http://127.0.0.1:9222";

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
                await page.GotoAsync(entry.Url);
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
