namespace MediaArchive.Core;

public sealed record CatalogIntegrationResult(ArchiveCatalog Catalog, IReadOnlyList<InspectionDiagnostic> Diagnostics, IReadOnlyList<InspectionDiagnostic> Warnings);

public sealed class ArchiveCatalogIntegrator
{
    private readonly MediaProbe _probe;
    private readonly Action<string, IReadOnlyList<ArchiveCatalogEntry>>? _saveOverride;
    public ArchiveCatalogIntegrator(MediaProbe? probe = null, Action<string, IReadOnlyList<ArchiveCatalogEntry>>? save = null)
    {
        _probe = probe ?? new MediaProbe();
        _saveOverride = save;
    }

    public CatalogIntegrationResult Integrate(BatchStagingResult staging, BatchInspectionResult inspection, ArchiveCopyResult copies, string archiveRoot)
    {
        var warnings = new List<InspectionDiagnostic>();
        var failures = new List<InspectionDiagnostic>();
        ArchiveCatalog existing;
        try { existing = ArchiveCatalogStore.Read(archiveRoot); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            failures.Add(new("catalog-read-failed", ex.Message, null, null));
            foreach (var copy in copies.VerifiedCopies)
                failures.Add(new("catalog-read-failed", $"Verified copy remains uncataloged: {copy.ArchivePath}", copy.InputPath, copy.RelativePath));
            return new(new(1, []), failures, warnings);
        }
        var known = BuildIdentityIndex(existing.Items);
        var inputRoots = staging.Inputs.ToDictionary(i => ArchiveCatalogStore.NormalizeInputPath(i.InputPath), i => Path.GetFullPath(i.StagedRoot), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var copy in copies.VerifiedCopies)
        {
            try
            {
                var sourceIdentity = ArchiveCatalogStore.SourceIdentity(copy.InputPath, copy.RelativePath);
                var inspected = inspection.Items.Single(i => ArchiveCatalogStore.SameSourceIdentity(i.InputPath, i.RelativePath, sourceIdentity.InputPath, sourceIdentity.RelativePath));
                var source = Path.GetFullPath(Path.Combine(inputRoots[sourceIdentity.InputPath], sourceIdentity.RelativePath));
                var probe = _probe.Probe(source, inspected.MediaKind);
                foreach (var message in probe.Diagnostics) warnings.Add(new("media-attribute-unknown", message, copy.InputPath, copy.RelativePath));
                var attributes = probe.Attributes;
                var unknowns = inspected.Unknowns.Concat(attributes.Unknowns(inspected.MediaKind)).Distinct().ToList();
                var record = new ArchiveCatalogEntry(sourceIdentity.InputPath, sourceIdentity.RelativePath, Path.GetFileName(sourceIdentity.RelativePath), inspected.MediaKind, inspected.Year, Path.GetFullPath(copy.ArchivePath), inspected.Sidecar?.Clone(), inspected.PreparedAtUtc, DateTimeOffset.UtcNow, new FileInfo(source).Length, copy.Sha256, attributes, unknowns);
                try
                {
                    var identity = ArchiveCatalogStore.SourceIdentity(record.InputPath, record.RelativePath);
                    if (known.TryGetValue(identity, out var matches))
                    {
                        if (matches.Any(existingRecord => !ArchiveCatalogStore.SameSourceRecord(existingRecord, record)))
                            throw new InvalidDataException($"Catalog source association conflicts with an existing record: '{record.InputPath}:{record.RelativePath}'.");
                    }
                    else
                    {
                        if (_saveOverride is null)
                        {
                            ArchiveCatalogStore.AppendPending(archiveRoot, record);
                        }
                        else
                        {
                            _saveOverride(archiveRoot, [record]);
                            var persisted = ArchiveCatalogStore.Read(archiveRoot);
                            var savedRecord = ArchiveCatalogStore.FindSource(persisted, record.InputPath, record.RelativePath);
                            if (savedRecord is null || !ArchiveCatalogStore.SameSourceRecord(savedRecord, record))
                                throw new IOException($"Catalog publication could not be verified for '{record.InputPath}:{record.RelativePath}'.");
                        }
                        known[identity] = [record];
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    failures.Add(new("catalog-write-failed", $"Verified copy remains uncataloged: {ex.Message}", copy.InputPath, copy.RelativePath));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                failures.Add(new("catalog-item-failed", $"Verified copy remains uncataloged: {ex.Message}", copy.InputPath, copy.RelativePath));
            }
        }
        if (_saveOverride is null)
        {
            try { ArchiveCatalogStore.CompactPending(archiveRoot); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                warnings.Add(new("catalog-compaction-deferred", $"Catalog associations remain recoverable in the pending journal: {ex.Message}", null, null));
            }
        }
        ArchiveCatalog catalog;
        try { catalog = ArchiveCatalogStore.Read(archiveRoot); }
        catch { catalog = new(1, existing.Items); }
        return new(catalog, failures, warnings);
    }

    private static Dictionary<(string InputPath, string RelativePath), List<ArchiveCatalogEntry>> BuildIdentityIndex(IEnumerable<ArchiveCatalogEntry> entries)
    {
        var result = new Dictionary<(string InputPath, string RelativePath), List<ArchiveCatalogEntry>>(ArchiveCatalogStore.SourceIdentityEqualityComparer);
        foreach (var entry in entries)
        {
            var identity = ArchiveCatalogStore.SourceIdentity(entry.InputPath, entry.RelativePath);
            if (!result.TryGetValue(identity, out var matches)) result[identity] = matches = [];
            matches.Add(entry);
        }
        return result;
    }
}
