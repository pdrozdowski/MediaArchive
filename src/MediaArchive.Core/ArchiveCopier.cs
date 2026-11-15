using System.Security.Cryptography;

namespace MediaArchive.Core;

public sealed record ArchiveCopyResult(IReadOnlyList<VerifiedArchiveCopy> VerifiedCopies, IReadOnlyList<InspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Diagnostics.Count == 0;
}

public sealed record VerifiedArchiveCopy(string InputPath, string RelativePath, string ArchivePath, string Sha256);

/// <summary>Copies inspected media into year folders without replacing existing archive files.</summary>
public sealed class ArchiveCopier
{
    private readonly Func<string, FileMode, FileAccess, FileShare, Stream> _open;
    private readonly Action<string>? _afterTargetVerification;
    private const string RecoveryManifestFileName = ".mediaarchive-archive.json";
    private const int RecoveryManifestVersion = 1;

    public ArchiveCopier() : this((path, mode, access, share) => new FileStream(path, mode, access, share), null) { }

    internal ArchiveCopier(Func<string, FileMode, FileAccess, FileShare, Stream> open) : this(open, null) { }

    internal ArchiveCopier(Func<string, FileMode, FileAccess, FileShare, Stream> open, Action<string>? afterTargetVerification)
    {
        _open = open;
        _afterTargetVerification = afterTargetVerification;
    }

    public ArchiveCopyResult Copy(BatchStagingResult staging, BatchInspectionResult inspection, string archiveRoot)
    {
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);

        var verified = new List<VerifiedArchiveCopy>();
        var diagnostics = new List<InspectionDiagnostic>();
        if (!staging.IsComplete)
        {
            diagnostics.Add(new("archive-staging-incomplete", "Archive was not started because one or more inputs failed staging.", null, null));
            return new(verified, diagnostics);
        }

        string root;
        ArchiveCatalog catalog;
        ArchiveRecoveryManifest recovery;
        try
        {
            root = Path.GetFullPath(archiveRoot);
            RejectReparseComponents(root);
            Directory.CreateDirectory(root);
            RejectReparseComponents(root);
            catalog = ArchiveCatalogStore.Read(root);
            recovery = ReadOrCreateRecoveryManifest(staging.StagingRoot, root);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            diagnostics.Add(new("archive-root-invalid", ex.Message, null, null));
            return new(verified, diagnostics);
        }

        var inputRoots = staging.Inputs.ToDictionary(input => ArchiveCatalogStore.NormalizeInputPath(input.InputPath), input => Path.GetFullPath(input.StagedRoot), PathComparer());
        var candidates = catalog.Items.Select(entry => new Candidate(entry.ArchivePath, entry.FileSize, entry.Sha256)).ToList();
        var targets = new HashSet<string>(PathComparer());
        foreach (var item in inspection.Items)
        {
            string? target = null;
            try
            {
                if (!inputRoots.TryGetValue(ArchiveCatalogStore.NormalizeInputPath(item.InputPath), out var stagedRoot))
                    throw new IOException("Inspected item does not belong to a successfully staged input.");
                var source = Path.GetFullPath(Path.Combine(stagedRoot, item.RelativePath));
                if (!IsWithin(stagedRoot, source)) throw new IOException("Inspected source path escapes its staged input.");
                RejectReparseComponents(source);
                if (!File.Exists(source)) throw new FileNotFoundException("Staged media file is missing.", source);

                using var sourceStream = _open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                var sourceSize = sourceStream.Length;
                var sourceHashBytes = SHA256.HashData(sourceStream);
                var sourceHash = Convert.ToHexString(sourceHashBytes).ToLowerInvariant();
                var matches = candidates.Where(c => c.Size == sourceSize && string.Equals(c.Sha256, sourceHash, StringComparison.OrdinalIgnoreCase)).ToArray();
                var candidateFailure = false;
                foreach (var candidate in matches)
                {
                    try
                    {
                        var candidatePath = Path.GetFullPath(Path.IsPathRooted(candidate.Path) ? candidate.Path : Path.Combine(root, candidate.Path));
                        if (!IsWithin(root, candidatePath)) throw new IOException("Duplicate candidate escapes the archive root.");
                        RejectReparseComponents(candidatePath);
                        if (!File.Exists(candidatePath)) throw new FileNotFoundException("Duplicate candidate is missing.", candidatePath);
                        using var candidateStream = _open(candidatePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (candidateStream.Length != sourceSize) throw new IOException("Duplicate candidate size changed.");
                        var candidateHash = SHA256.HashData(candidateStream);
                        if (!CryptographicOperations.FixedTimeEquals(sourceHashBytes, candidateHash)) throw new IOException("Duplicate candidate content changed.");
                        target = candidatePath;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        candidateFailure = true;
                    }
                }

                if (target is null && candidateFailure)
                    throw new IOException("Matching catalog candidate could not be freshly verified; no duplicate association was created.");

                if (target is null)
                {
                    target = ResolveArchiveTarget(root, item);
                    if (!IsWithin(root, target)) throw new IOException("Archive destination escapes the archive root.");
                    if (!targets.Add(target)) throw new IOException("Multiple distinct media items target the same archive path.");
                    if (item.IntendedPathCollision) throw new IOException("Multiple media items target the same archive path.");

                    var intent = FindIntent(recovery, item.InputPath, item.RelativePath);
                    if (intent is not null)
                    {
                        if (!PathComparer().Equals(Path.GetFullPath(intent.TargetPath), target) || intent.FileSize != sourceSize || !string.Equals(intent.Sha256, sourceHash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Recorded archive intent conflicts with the current source or destination.");
                        target = Path.GetFullPath(intent.TargetPath);
                        if (File.Exists(target) || Directory.Exists(target))
                        {
                            RejectReparseComponents(target);
                            using var existingTarget = _open(target, FileMode.Open, FileAccess.Read, FileShare.Read);
                            var existingHash = SHA256.HashData(existingTarget);
                            if (existingTarget.Length != sourceSize || !CryptographicOperations.FixedTimeEquals(sourceHashBytes, existingHash))
                                throw new IOException("Recorded archive target is partial or has changed; manual correction is required.");
                            intent.State = "verified";
                            SaveRecoveryManifest(staging.StagingRoot, recovery);
                        }
                        else
                        {
                            WriteArchiveTarget(source, target, root, sourceHashBytes, sourceSize, intent, recovery, staging.StagingRoot);
                        }
                    }
                    else
                    {
                        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Archive destination is occupied by an unowned file; manual correction is required.");
                        var directory = Path.GetDirectoryName(target)!;
                        RejectReparseComponents(directory);
                        Directory.CreateDirectory(directory);
                        RejectReparseComponents(directory);
                        intent = new ArchiveRecoveryIntent
                        {
                            InputPath = ArchiveCatalogStore.NormalizeInputPath(item.InputPath),
                            RelativePath = NormalizeRelativePath(item.RelativePath),
                            TargetPath = target,
                            Sha256 = sourceHash,
                            FileSize = sourceSize,
                            State = "in_progress"
                        };
                        recovery.Intents.Add(intent);
                        SaveRecoveryManifest(staging.StagingRoot, recovery);
                        WriteArchiveTarget(source, target, root, sourceHashBytes, sourceSize, intent, recovery, staging.StagingRoot);
                    }
                }

                verified.Add(new(item.InputPath, item.RelativePath, target, sourceHash));
                candidates.Add(new(target, sourceSize, sourceHash));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                var message = target is null ? ex.Message : $"{ex.Message} Archive destination: {target}";
                diagnostics.Add(new("archive-copy-failed", message, item.InputPath, item.RelativePath));
            }
        }
        return new(verified, diagnostics);
    }

    private void WriteArchiveTarget(string source, string target, string root, byte[] sourceHash, long sourceSize, ArchiveRecoveryIntent intent, ArchiveRecoveryManifest recovery, string stagingRoot)
    {
        if (!IsWithin(root, target)) throw new IOException("Archive destination escapes the archive root.");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Archive destination is occupied by an unowned file; manual correction is required.");
        var directory = Path.GetDirectoryName(target)!;
        RejectReparseComponents(directory);
        Directory.CreateDirectory(directory);
        RejectReparseComponents(directory);
        using (var input = _open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = _open(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            input.CopyTo(output);

        RejectReparseComponents(target);
        using var destinationStream = _open(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var destinationHash = SHA256.HashData(destinationStream);
        if (destinationStream.Length != sourceSize || !CryptographicOperations.FixedTimeEquals(sourceHash, destinationHash))
            throw new IOException($"SHA-256 verification failed for archive file '{target}'.");
        _afterTargetVerification?.Invoke(target);
        intent.State = "verified";
        SaveRecoveryManifest(stagingRoot, recovery);
    }

    private static string ResolveArchiveTarget(string root, InspectedMediaItem item)
    {
        var target = Path.GetFullPath(Path.Combine(root, item.Year, Path.GetFileName(item.RelativePath)));
        return target;
    }

    private static ArchiveRecoveryIntent? FindIntent(ArchiveRecoveryManifest manifest, string inputPath, string relativePath) =>
        manifest.Intents.SingleOrDefault(intent => ArchiveCatalogStore.SameSourceIdentity(intent.InputPath, intent.RelativePath, inputPath, relativePath));

    private static ArchiveRecoveryManifest ReadOrCreateRecoveryManifest(string stagingRoot, string archiveRoot)
    {
        if (!Directory.Exists(stagingRoot)) throw new IOException("Staging root does not exist for archive recovery state.");
        RejectReparseComponents(stagingRoot);
        var path = Path.Combine(stagingRoot, RecoveryManifestFileName);
        RejectReparseComponents(path);
        ArchiveRecoveryManifest manifest;
        if (File.Exists(path))
        {
            try
            {
                manifest = System.Text.Json.JsonSerializer.Deserialize<ArchiveRecoveryManifest>(File.ReadAllText(path))
                    ?? throw new InvalidDataException("Archive recovery manifest is empty.");
            }
            catch (System.Text.Json.JsonException ex) { throw new InvalidDataException($"Archive recovery manifest is malformed: {ex.Message}", ex); }
            if (manifest.Version != RecoveryManifestVersion || !PathComparer().Equals(Path.GetFullPath(manifest.ArchiveRoot), archiveRoot) || manifest.Intents is null)
                throw new InvalidDataException("Archive recovery manifest has invalid version, root, or intent list.");
            var identities = new HashSet<string>(PathComparer());
            foreach (var intent in manifest.Intents)
            {
                if (intent is null || string.IsNullOrWhiteSpace(intent.InputPath) || !Path.IsPathRooted(intent.InputPath) || string.IsNullOrWhiteSpace(intent.RelativePath) || Path.IsPathRooted(intent.RelativePath) ||
                    intent.State is not ("in_progress" or "verified") || intent.Sha256 is null || intent.Sha256.Length != 64 || !intent.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Archive recovery manifest contains an invalid intent.");
                intent.InputPath = ArchiveCatalogStore.NormalizeInputPath(intent.InputPath);
                intent.RelativePath = NormalizeRelativePath(intent.RelativePath);
                intent.TargetPath = Path.GetFullPath(intent.TargetPath ?? string.Empty);
                if (intent.FileSize < 0 || !IsWithin(archiveRoot, intent.TargetPath) || PathComparer().Equals(archiveRoot, intent.TargetPath) || !identities.Add(intent.InputPath + "\0" + intent.RelativePath))
                    throw new InvalidDataException("Archive recovery manifest contains an unsafe target or duplicate source identity.");
            }
            return manifest;
        }

        manifest = new ArchiveRecoveryManifest { Version = RecoveryManifestVersion, ArchiveRoot = archiveRoot, Intents = [] };
        SaveRecoveryManifest(stagingRoot, manifest);
        return manifest;
    }

    private static void SaveRecoveryManifest(string stagingRoot, ArchiveRecoveryManifest manifest)
    {
        var path = Path.Combine(stagingRoot, RecoveryManifestFileName);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                System.Text.Json.JsonSerializer.Serialize(stream, manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string NormalizeRelativePath(string path)
    {
        return ArchiveCatalogStore.NormalizeRelativePath(path);
    }

    private sealed record Candidate(string Path, long Size, string Sha256);
    private sealed class ArchiveRecoveryManifest
    {
        public int Version { get; set; }
        public string ArchiveRoot { get; set; } = "";
        public List<ArchiveRecoveryIntent> Intents { get; set; } = [];
    }
    private sealed class ArchiveRecoveryIntent
    {
        public string InputPath { get; set; } = "";
        public string RelativePath { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public long FileSize { get; set; }
        public string Sha256 { get; set; } = "";
        public string State { get; set; } = "in_progress";
    }
    private static StringComparer PathComparer() => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool IsWithin(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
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
}
