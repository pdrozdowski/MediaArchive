using System.Text.RegularExpressions;

namespace GooglePhotosRemovalProbe;

/// <summary>Decides whether the page on screen is the requested item. A wrong "yes" deletes the wrong item.</summary>
public static class PhotoLinks
{
    public static bool IsSameItem(string pageUrl, string id) =>
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host == "photos.google.com"
        // Google adds /u/<n> when several accounts are signed in.
        && Regex.IsMatch(uri.AbsolutePath, $@"\A(/u/\d+)?/photo/{Regex.Escape(id)}\z");

    public static bool IsBlockedPage(string pageUrl) =>
        !Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri)
        || uri.Host == "accounts.google.com"
        || uri.AbsolutePath.StartsWith("/sorry", StringComparison.Ordinal);

    public static int SelfTest()
    {
        const string Id = "INVENTED-id_1";
        (string Url, bool Expected)[] cases =
        [
            ($"https://photos.google.com/photo/{Id}", true),
            ($"https://photos.google.com/u/1/photo/{Id}", true),
            ($"https://photos.google.com/photo/{Id}?key=value", true),
            ($"https://photos.google.com/photo/{Id}2", false),
            ("https://photos.google.com/photo/INVENTED-id_", false),
            ($"https://photos.google.com/photo/{Id.ToLowerInvariant()}", false),
            ($"https://photos.google.com/album/{Id}", false),
            ($"https://photos.google.com/trash/{Id}", false),
            ($"http://photos.google.com/photo/{Id}", false),
            ($"https://example.com/photo/{Id}", false),
            ("https://photos.google.com/", false),
            ("about:blank", false),
        ];

        var failed = cases.Where(c => IsSameItem(c.Url, Id) != c.Expected).ToList();
        foreach (var (url, expected) in failed)
        {
            Console.Error.WriteLine($"FAIL: expected {expected} for {url}");
        }

        Console.WriteLine($"Self-test: {cases.Length - failed.Count} of {cases.Length} passed");
        return failed.Count == 0 ? 0 : 1;
    }
}
