using System.Text.Json;
using System.Text.RegularExpressions;

namespace GooglePhotosRemovalProbe;

public sealed record ManifestEntry(string Id, string Url);

public static partial class Manifest
{
    private const int MaxEntries = 29;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    [GeneratedRegex(@"\Ahttps://photos\.google\.com/photo/(?<id>[A-Za-z0-9_-]+)\z")]
    private static partial Regex PhotoLink();

    public static List<ManifestEntry> Load(string manifestPath) =>
        JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(manifestPath), JsonOptions) is
            { Count: > 0 and <= MaxEntries } entries
            ? entries
            : throw new JsonException($"Expected 1 to {MaxEntries} items in {manifestPath}.");

    public static int Build(string linksPath, string manifestPath)
    {
        var entries = new List<ManifestEntry>();
        var firstLineById = new Dictionary<string, int>(StringComparer.Ordinal);
        var lineNumber = 0;
        var invalid = 0;
        var duplicates = 0;

        foreach (var line in File.ReadLines(linksPath))
        {
            lineNumber++;
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#'))
            {
                continue;
            }

            var match = PhotoLink().Match(text);
            if (!match.Success)
            {
                invalid++;
                Console.WriteLine($"Invalid, line {lineNumber}: {text}");
                continue;
            }

            var id = match.Groups["id"].Value;
            if (!firstLineById.TryAdd(id, lineNumber))
            {
                duplicates++;
                Console.WriteLine($"Duplicate, line {lineNumber}: same item as line {firstLineById[id]}");
                continue;
            }

            entries.Add(new ManifestEntry(id, text));
        }

        Console.WriteLine($"Valid: {entries.Count}, invalid: {invalid}, duplicates: {duplicates}");

        if (entries.Count is 0 or > MaxEntries)
        {
            Console.Error.WriteLine(
                $"Manifest not written: expected 1 to {MaxEntries} items, found {entries.Count}.");
            return 1;
        }

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(entries, JsonOptions));
        Console.WriteLine($"Wrote {entries.Count} entries to {manifestPath}");
        return 0;
    }
}
