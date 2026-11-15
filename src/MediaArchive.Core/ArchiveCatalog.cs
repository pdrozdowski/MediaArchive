using System.Text.Json;

namespace MediaArchive.Core;

public sealed record ArchiveCatalogEntry(string InputPath, string RelativePath, string FileName, string MediaType, string Year, string ArchivePath, JsonElement? OriginalMetadata, DateTimeOffset PreparedAtUtc, DateTimeOffset ArchivedAtUtc, long FileSize, string Sha256, MediaAttributes Attributes, IReadOnlyList<string> Unknowns);
public sealed record ArchiveCatalog(int SchemaVersion, IReadOnlyList<ArchiveCatalogEntry> Items);

public static class ArchiveCatalogStore
{
    public const string FileName = "media-archive.catalog.json";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ArchiveCatalog Read(string archiveRoot)
    {
        var path = Path.Combine(Path.GetFullPath(archiveRoot), FileName);
        string json;
        try { json = File.ReadAllText(path); }
        catch (FileNotFoundException) { return new(1, []); }
        catch (DirectoryNotFoundException) { return new(1, []); }
        var catalog = JsonSerializer.Deserialize<ArchiveCatalog>(json);
        if (catalog is null || catalog.SchemaVersion != 1 || catalog.Items is null ||
            catalog.Items.Any(item => item is null || item.InputPath is null || item.RelativePath is null ||
                item.FileName is null || item.MediaType is null || item.Year is null || item.ArchivePath is null ||
                item.Sha256 is null || item.Attributes is null || item.Unknowns is null || item.Unknowns.Any(value => value is null)))
            throw new InvalidDataException("Catalog is malformed or has an unsupported schema version.");
        return catalog;
    }

    public static void Save(string archiveRoot, IReadOnlyList<ArchiveCatalogEntry> additions)
    {
        var root = Path.GetFullPath(archiveRoot);
        Directory.CreateDirectory(root);
        var existing = Read(root);
        var items = existing.Items.ToList();
        foreach (var addition in additions)
        {
            var identity = SourceIdentity(addition.InputPath, addition.RelativePath);
            var matches = items.Where(item => SourceIdentityComparer.Instance.Equals(SourceIdentity(item.InputPath, item.RelativePath), identity)).ToArray();
            if (matches.Length > 0)
            {
                if (matches.Any(item => !SameSourceRecord(item, addition)))
                    throw new InvalidDataException($"Catalog source association conflicts with an existing record: '{identity.InputPath}:{identity.RelativePath}'.");
                continue;
            }
            items.Add(addition);
        }
        var updated = new ArchiveCatalog(1, items);
        var target = Path.Combine(root, FileName);
        var temporary = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, updated, Options);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static string NormalizeInputPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static string NormalizeRelativePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized)) throw new InvalidDataException("Source-relative path must not be rooted.");
        var parts = new List<string>();
        foreach (var part in normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw new InvalidDataException("Source-relative path escapes its input.");
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            if (OperatingSystem.IsWindows() && part.Contains(':')) throw new InvalidDataException("Source-relative path contains a drive separator.");
            parts.Add(part);
        }
        if (parts.Count == 0) throw new InvalidDataException("Source-relative path is empty.");
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    internal static (string InputPath, string RelativePath) SourceIdentity(string inputPath, string relativePath) =>
        (NormalizeInputPath(inputPath), NormalizeRelativePath(relativePath));

    internal static bool SameSourceIdentity(ArchiveCatalogEntry left, ArchiveCatalogEntry right) =>
        SourceIdentityComparer.Instance.Equals(SourceIdentity(left.InputPath, left.RelativePath), SourceIdentity(right.InputPath, right.RelativePath));

    internal static bool SameSourceIdentity(string leftInputPath, string leftRelativePath, string rightInputPath, string rightRelativePath) =>
        SourceIdentityComparer.Instance.Equals(SourceIdentity(leftInputPath, leftRelativePath), SourceIdentity(rightInputPath, rightRelativePath));

    internal static ArchiveCatalogEntry? FindSource(ArchiveCatalog catalog, string inputPath, string relativePath) =>
        catalog.Items.FirstOrDefault(item => SameSourceIdentity(item.InputPath, item.RelativePath, inputPath, relativePath));

    internal static bool SameSourceRecord(ArchiveCatalogEntry left, ArchiveCatalogEntry right) =>
        SameSourceIdentity(left, right) &&
        PathComparer.Equals(left.ArchivePath, right.ArchivePath) &&
        PathComparer.Equals(left.FileName, right.FileName) &&
        string.Equals(left.MediaType, right.MediaType, StringComparison.Ordinal) &&
        string.Equals(left.Year, right.Year, StringComparison.Ordinal) &&
        left.FileSize == right.FileSize &&
        string.Equals(left.Sha256, right.Sha256, StringComparison.OrdinalIgnoreCase) &&
        JsonEquals(left.OriginalMetadata, right.OriginalMetadata) &&
        left.Attributes == right.Attributes &&
        left.Unknowns.SequenceEqual(right.Unknowns, StringComparer.Ordinal);

    private static bool JsonEquals(JsonElement? left, JsonElement? right)
    {
        if (left.HasValue != right.HasValue) return false;
        if (!left.HasValue) return true;
        return JsonValueEquals(left.Value, right!.Value);
    }

    private static bool JsonValueEquals(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind) return false;
        if (left.ValueKind == JsonValueKind.Number)
        {
            if (left.TryGetDecimal(out var leftDecimal) && right.TryGetDecimal(out var rightDecimal)) return leftDecimal == rightDecimal;
            return string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
        }
        return left.ValueKind switch
        {
            JsonValueKind.Object => ObjectEquals(left, right),
            JsonValueKind.Array => left.EnumerateArray().SequenceEqual(right.EnumerateArray(), JsonElementStructuralComparer.Instance),
            JsonValueKind.String => string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined => true,
            _ => false
        };
    }

    private static bool ObjectEquals(JsonElement left, JsonElement right)
    {
        var properties = left.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal).ToArray();
        var other = right.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal).ToArray();
        return properties.Length == other.Length && properties.Zip(other).All(pair =>
            string.Equals(pair.First.Name, pair.Second.Name, StringComparison.Ordinal) && JsonValueEquals(pair.First.Value, pair.Second.Value));
    }

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class SourceIdentityComparer : IEqualityComparer<(string InputPath, string RelativePath)>
    {
        public static SourceIdentityComparer Instance { get; } = new();
        public bool Equals((string InputPath, string RelativePath) x, (string InputPath, string RelativePath) y) =>
            PathComparer.Equals(x.InputPath, y.InputPath) && PathComparer.Equals(x.RelativePath, y.RelativePath);
        public int GetHashCode((string InputPath, string RelativePath) value) => HashCode.Combine(PathComparer.GetHashCode(value.InputPath), PathComparer.GetHashCode(value.RelativePath));
    }

    private sealed class JsonElementStructuralComparer : IEqualityComparer<JsonElement>
    {
        public static JsonElementStructuralComparer Instance { get; } = new();
        public bool Equals(JsonElement x, JsonElement y) => JsonValueEquals(x, y);
        public int GetHashCode(JsonElement obj) => 0;
    }
}
