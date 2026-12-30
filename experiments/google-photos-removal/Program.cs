using GooglePhotosRemovalProbe;

const string Usage = "Usage: manifest <links.txt> <manifest.json>";

try
{
    return args switch
    {
        ["manifest", var linksPath, var manifestPath] => Manifest.Build(linksPath, manifestPath),
        _ => ShowUsage(),
    };
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static int ShowUsage()
{
    Console.Error.WriteLine(Usage);
    return 2;
}
