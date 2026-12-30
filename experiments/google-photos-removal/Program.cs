using System.Text.Json;
using GooglePhotosRemovalProbe;
using Microsoft.Playwright;

const string Usage = "Usage: manifest <links.txt> <manifest.json> | check <manifest.json> | self-test";

try
{
    return args switch
    {
        ["manifest", var linksPath, var manifestPath] => Manifest.Build(linksPath, manifestPath),
        ["check", var manifestPath] => await PhotosPage.CheckAsync(manifestPath),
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
