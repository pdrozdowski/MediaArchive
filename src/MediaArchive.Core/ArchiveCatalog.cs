using System.Text.Json;

namespace MediaArchive.Core;

public sealed record ArchiveCatalogEntry(string InputPath, string RelativePath, string FileName, string MediaType, string Year, string ArchivePath, JsonElement? OriginalMetadata, DateTimeOffset PreparedAtUtc, DateTimeOffset ArchivedAtUtc, long FileSize, string Sha256, MediaAttributes Attributes, IReadOnlyList<string> Unknowns);
public sealed record ArchiveCatalog(int SchemaVersion, IReadOnlyList<ArchiveCatalogEntry> Items);

public static class ArchiveCatalogStore
{
    public const string FileName = "media-archive.catalog.json";
    private const string PendingJournalFileName = ".mediaarchive-catalog-pending.jsonl";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions JournalOptions = new();

    public static ArchiveCatalog Read(string archiveRoot)
    {
        var root = Path.GetFullPath(archiveRoot);
        var path = Path.Combine(root, FileName);
        string? json;
        try { json = File.ReadAllText(path); }
        catch (FileNotFoundException) { json = null; }
        catch (DirectoryNotFoundException) { json = null; }
        var catalog = json is null ? new ArchiveCatalog(1, []) : DeserializeAndValidate(json, "Catalog");
        var pending = ReadPending(root);
        if (pending.Count == 0) return catalog;
        var items = catalog.Items.ToList();
        var index = BuildIdentityIndex(items);
        foreach (var entry in pending)
        {
            var identity = SourceIdentity(entry.InputPath, entry.RelativePath);
            if (index.TryGetValue(identity, out var matches))
            {
                if (matches.Any(existing => !SameSourceRecord(existing, entry)))
                    throw new InvalidDataException($"Pending catalog record conflicts with an existing source association: '{identity.InputPath}:{identity.RelativePath}'.");
                continue;
            }
            items.Add(entry);
            index[identity] = [entry];
        }
        return new(1, items);
    }

    public static void Save(string archiveRoot, IReadOnlyList<ArchiveCatalogEntry> additions)
    {
        var root = Path.GetFullPath(archiveRoot);
        Directory.CreateDirectory(root);
        var existing = Read(root);
        var items = existing.Items.ToList();
        var index = BuildIdentityIndex(items);
        foreach (var addition in additions)
        {
            var identity = SourceIdentity(addition.InputPath, addition.RelativePath);
            if (index.TryGetValue(identity, out var matches))
            {
                if (matches.Any(item => !SameSourceRecord(item, addition)))
                    throw new InvalidDataException($"Catalog source association conflicts with an existing record: '{identity.InputPath}:{identity.RelativePath}'.");
                continue;
            }
            items.Add(addition);
            index[identity] = [addition];
        }
        WriteSnapshot(root, new(1, items));
        ClearPending(root);
    }

    /// <summary>Persists one verified association without rewriting the accumulated JSON snapshot.</summary>
    internal static void AppendPending(string archiveRoot, ArchiveCatalogEntry addition, Action? beforePublish = null)
    {
        var root = Path.GetFullPath(archiveRoot);
        Directory.CreateDirectory(root);
        var identity = SourceIdentity(addition.InputPath, addition.RelativePath);
        var normalized = addition with { InputPath = identity.InputPath, RelativePath = identity.RelativePath };
        var journal = Path.Combine(root, PendingJournalFileName);
        RejectReparseComponents(journal);
        using var stream = new FileStream(journal, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var completeLength = FindCompleteJournalLength(stream);
        if (completeLength != stream.Length) stream.SetLength(completeLength);
        stream.Position = completeLength;
        var offset = completeLength;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(normalized, JournalOptions);
        stream.Write(bytes);
        beforePublish?.Invoke();
        stream.WriteByte((byte)'\n');
        stream.Flush();

        stream.Position = offset;
        var persistedBytes = new byte[bytes.Length];
        stream.ReadExactly(persistedBytes);
        var persisted = DeserializeEntryAndValidate(persistedBytes, "Pending catalog record");
        if (!SameSourceRecord(persisted, normalized))
            throw new IOException($"Pending catalog publication could not be verified for '{identity.InputPath}:{identity.RelativePath}'.");
    }

    /// <summary>Compacts durable per-item journal records into the version 1 JSON snapshot.</summary>
    internal static void CompactPending(string archiveRoot, Action? afterSnapshotPublish = null)
    {
        var root = Path.GetFullPath(archiveRoot);
        var journal = Path.Combine(root, PendingJournalFileName);
        if (!File.Exists(journal)) return;
        RejectReparseComponents(journal);
        var catalog = Read(root);
        WriteSnapshot(root, catalog);
        afterSnapshotPublish?.Invoke();
        ClearPending(root);
    }

    private static ArchiveCatalog DeserializeAndValidate(string json, string label)
    {
        var catalog = JsonSerializer.Deserialize<ArchiveCatalog>(json);
        if (catalog is null || catalog.SchemaVersion != 1 || catalog.Items is null ||
            catalog.Items.Any(item => item is null || item.InputPath is null || item.RelativePath is null ||
                item.FileName is null || item.MediaType is null || item.Year is null || item.ArchivePath is null ||
                item.Sha256 is null || item.Attributes is null || item.Unknowns is null || item.Unknowns.Any(value => value is null)))
            throw new InvalidDataException($"{label} is malformed or has an unsupported schema version.");
        return catalog;
    }

    private static Dictionary<(string InputPath, string RelativePath), List<ArchiveCatalogEntry>> BuildIdentityIndex(IEnumerable<ArchiveCatalogEntry> entries)
    {
        var result = new Dictionary<(string InputPath, string RelativePath), List<ArchiveCatalogEntry>>(SourceIdentityComparer.Instance);
        foreach (var entry in entries)
        {
            var identity = SourceIdentity(entry.InputPath, entry.RelativePath);
            if (!result.TryGetValue(identity, out var matches)) result[identity] = matches = [];
            matches.Add(entry);
        }
        return result;
    }

    private static List<ArchiveCatalogEntry> ReadPending(string root)
    {
        var journal = Path.Combine(root, PendingJournalFileName);
        if (!File.Exists(journal)) return [];
        RejectReparseComponents(journal);
        var result = new List<ArchiveCatalogEntry>();
        using var stream = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var completeLength = FindCompleteJournalLength(stream);
        stream.Position = 0;
        using var line = new MemoryStream();
        while (stream.Position < completeLength)
        {
            var value = stream.ReadByte();
            if (value == -1) break;
            if (value == '\n')
            {
                result.Add(DeserializeEntryAndValidate(line.ToArray(), "Pending catalog record"));
                line.SetLength(0);
            }
            else if (value != '\r') line.WriteByte((byte)value);
        }
        return result;
    }

    private static long FindCompleteJournalLength(FileStream stream)
    {
        if (stream.Length == 0) return 0;
        stream.Position = stream.Length - 1;
        if (stream.ReadByte() == '\n') return stream.Length;
        for (var position = stream.Length - 2; position >= 0; position--)
        {
            stream.Position = position;
            if (stream.ReadByte() == '\n') return position + 1;
        }
        return 0;
    }

    private static ArchiveCatalogEntry DeserializeEntryAndValidate(byte[] json, string label)
    {
        var entry = JsonSerializer.Deserialize<ArchiveCatalogEntry>(json);
        if (entry is null || entry.InputPath is null || entry.RelativePath is null || entry.FileName is null ||
            entry.MediaType is null || entry.Year is null || entry.ArchivePath is null || entry.Sha256 is null ||
            entry.Attributes is null || entry.Unknowns is null || entry.Unknowns.Any(value => value is null))
            throw new InvalidDataException($"{label} is malformed.");
        _ = SourceIdentity(entry.InputPath, entry.RelativePath);
        return entry;
    }

    private static void WriteSnapshot(string root, ArchiveCatalog catalog)
    {
        var target = Path.Combine(root, FileName);
        var temporary = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, catalog, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void ClearPending(string root)
    {
        var journal = Path.Combine(root, PendingJournalFileName);
        if (!File.Exists(journal)) return;
        RejectReparseComponents(journal);
        File.Delete(journal);
    }

    private static void RejectReparseComponents(string path)
    {
        var full = Path.GetFullPath(path);
        var current = new DirectoryInfo(full);
        while (current is not null)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Link or reparse point in path: {current.FullName}");
            current = current.Parent;
        }
        var file = new FileInfo(full);
        if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Link or reparse point in path: {file.FullName}");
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

    internal static IEqualityComparer<(string InputPath, string RelativePath)> SourceIdentityEqualityComparer => SourceIdentityComparer.Instance;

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
