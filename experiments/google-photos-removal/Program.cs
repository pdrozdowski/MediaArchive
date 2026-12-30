using System.Text.Json;
using GooglePhotosRemovalProbe;
using Microsoft.Playwright;

const string Usage = "Usage: manifest <links.txt> <manifest.json> | check <manifest.json> | self-test"
    + " | delete <manifest.json> --limit <n> --phone-copies-may-be-removed"
    + " | purge <manifest.json> --limit <n> --permanent";

try
{
    return args switch
    {
        ["manifest", var linksPath, var manifestPath] => Manifest.Build(linksPath, manifestPath),
        ["check", var manifestPath] => await PhotosPage.CheckAsync(manifestPath),
        ["delete", var manifestPath, "--limit", var limit, "--phone-copies-may-be-removed"]
            when int.TryParse(limit, out var count) && count > 0 => await PhotosPage.DeleteAsync(manifestPath, count),
        ["purge", var manifestPath, "--limit", var limit, "--permanent"]
            when int.TryParse(limit, out var count) && count > 0 => await PhotosPage.PurgeAsync(manifestPath, count),
        ["self-test"] => PhotoLinks.SelfTest(),
        _ => ShowUsage(),
    };
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
    or JsonException or PlaywrightException or TimeoutException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static int ShowUsage()
{
    Console.Error.WriteLine(Usage);
    return 2;
}
