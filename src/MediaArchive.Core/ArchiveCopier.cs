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
    private readonly Action? _afterRecoverySnapshotPublish;
    private const string RecoveryManifestFileName = ".mediaarchive-archive.json";
    private const string RecoveryJournalFileName = ".mediaarchive-archive-pending.jsonl";
    private const int RecoveryManifestVersion = 1;

    public ArchiveCopier() : this((path, mode, access, share) => new FileStream(path, mode, access, share), null, null) { }

    internal ArchiveCopier(Func<string, FileMode, FileAccess, FileShare, Stream> open) : this(open, null, null) { }

    internal ArchiveCopier(Func<string, FileMode, FileAccess, FileShare, Stream> open, Action<string>? afterTargetVerification) : this(open, afterTargetVerification, null) { }

    internal ArchiveCopier(Func<string, FileMode, FileAccess, FileShare, Stream> open, Action<string>? afterTargetVerification, Action? afterRecoverySnapshotPublish)
    {
        _open = open;
        _afterTargetVerification = afterTargetVerification;
        _afterRecoverySnapshotPublish = afterRecoverySnapshotPublish;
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
        var candidates = new ArchiveCandidateIndex();
        foreach (var entry in catalog.Items)
            candidates.Add(new(entry.ArchivePath, entry.FileSize, entry.Sha256));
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
                var matches = candidates.Find(sourceSize, sourceHash);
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
                            AppendRecoveryIntent(staging.StagingRoot, recovery, intent);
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
                        recovery.ByIdentity.Add(ArchiveCatalogStore.SourceIdentity(intent.InputPath, intent.RelativePath), intent);
                        AppendRecoveryIntent(staging.StagingRoot, recovery, intent);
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
        try { CompactRecoveryManifest(staging.StagingRoot, recovery, _afterRecoverySnapshotPublish); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            diagnostics.Add(new("archive-recovery-state-failed", $"Archive recovery state remains pending: {ex.Message}", null, null));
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
        AppendRecoveryIntent(stagingRoot, recovery, intent);
    }

    private static string ResolveArchiveTarget(string root, InspectedMediaItem item)
    {
        var target = Path.GetFullPath(Path.Combine(root, item.Year, Path.GetFileName(item.RelativePath)));
        return target;
    }

    private static ArchiveRecoveryIntent? FindIntent(ArchiveRecoveryManifest manifest, string inputPath, string relativePath) =>
        manifest.ByIdentity.TryGetValue(ArchiveCatalogStore.SourceIdentity(inputPath, relativePath), out var intent) ? intent : null;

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
            if (manifest.Version != RecoveryManifestVersion || !PathComparer().Equals(Path.GetFullPath(manifest.ArchiveRoot), archiveRoot) || manifest.Intents is null || manifest.JournalSequence < 0)
                throw new InvalidDataException("Archive recovery manifest has invalid version, root, or intent list.");
            manifest.ByIdentity = new(ArchiveCatalogStore.SourceIdentityEqualityComparer);
            foreach (var intent in manifest.Intents)
            {
                ValidateIntent(intent, archiveRoot);
                if (!manifest.ByIdentity.TryAdd(ArchiveCatalogStore.SourceIdentity(intent.InputPath, intent.RelativePath), intent))
                    throw new InvalidDataException("Archive recovery manifest contains a duplicate source identity.");
            }
            ReplayRecoveryJournal(stagingRoot, archiveRoot, manifest);
            return manifest;
        }

        manifest = new ArchiveRecoveryManifest { Version = RecoveryManifestVersion, ArchiveRoot = archiveRoot, Intents = [], ByIdentity = new(ArchiveCatalogStore.SourceIdentityEqualityComparer) };
        SaveRecoveryManifest(stagingRoot, manifest);
        return manifest;
    }

    private static void ValidateIntent(ArchiveRecoveryIntent intent, string archiveRoot)
    {
        if (intent is null || string.IsNullOrWhiteSpace(intent.InputPath) || !Path.IsPathRooted(intent.InputPath) || string.IsNullOrWhiteSpace(intent.RelativePath) || Path.IsPathRooted(intent.RelativePath) ||
            intent.State is not ("in_progress" or "verified") || intent.Sha256 is null || intent.Sha256.Length != 64 || !intent.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Archive recovery manifest contains an invalid intent.");
        intent.InputPath = ArchiveCatalogStore.NormalizeInputPath(intent.InputPath);
        intent.RelativePath = NormalizeRelativePath(intent.RelativePath);
        intent.TargetPath = Path.GetFullPath(intent.TargetPath ?? string.Empty);
        if (intent.FileSize < 0 || !IsWithin(archiveRoot, intent.TargetPath) || PathComparer().Equals(archiveRoot, intent.TargetPath))
            throw new InvalidDataException("Archive recovery manifest contains an unsafe target.");
    }

    private static void ReplayRecoveryJournal(string stagingRoot, string archiveRoot, ArchiveRecoveryManifest manifest)
    {
        var journal = Path.Combine(stagingRoot, RecoveryJournalFileName);
        if (!File.Exists(journal)) return;
        RejectReparseComponents(journal);
        using var stream = new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var completeLength = FindCompleteJournalLength(stream);
        stream.Position = 0;
        using var line = new MemoryStream();
        var expectedSequence = manifest.JournalSequence + 1;
        while (stream.Position < completeLength)
        {
            var value = stream.ReadByte();
            if (value == -1) break;
            if (value == '\n')
            {
                var entry = System.Text.Json.JsonSerializer.Deserialize<ArchiveRecoveryJournalEntry>(line.ToArray())
                    ?? throw new InvalidDataException("Archive recovery journal contains an empty record.");
                if (entry.Sequence > manifest.JournalSequence)
                {
                    if (entry.Sequence != expectedSequence++) throw new InvalidDataException("Archive recovery journal sequence is inconsistent.");
                    ValidateIntent(entry.Intent, archiveRoot);
                    var identity = ArchiveCatalogStore.SourceIdentity(entry.Intent.InputPath, entry.Intent.RelativePath);
                    if (manifest.ByIdentity.TryGetValue(identity, out var existing))
                    {
                        if (!SameIntentIdentity(existing, entry.Intent)) throw new InvalidDataException("Archive recovery journal conflicts with an existing intent.");
                        existing.State = entry.Intent.State;
                    }
                    else
                    {
                        manifest.Intents.Add(entry.Intent);
                        manifest.ByIdentity.Add(identity, entry.Intent);
                    }
                    manifest.JournalSequence = entry.Sequence;
                }
                line.SetLength(0);
            }
            else if (value != '\r') line.WriteByte((byte)value);
        }
        if (stream.Length != completeLength)
        {
            stream.SetLength(completeLength);
            stream.Flush();
        }
    }

    private static bool SameIntentIdentity(ArchiveRecoveryIntent left, ArchiveRecoveryIntent right) =>
        PathComparer().Equals(left.TargetPath, right.TargetPath) && left.FileSize == right.FileSize &&
        string.Equals(left.Sha256, right.Sha256, StringComparison.OrdinalIgnoreCase);

    private static void AppendRecoveryIntent(string stagingRoot, ArchiveRecoveryManifest manifest, ArchiveRecoveryIntent intent)
    {
        var journal = Path.Combine(stagingRoot, RecoveryJournalFileName);
        RejectReparseComponents(journal);
        using var stream = new FileStream(journal, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        // ReadOrCreateRecoveryManifest truncates an incomplete tail once on startup. Appends
        // during this Copy call are newline terminated and use the current end directly.
        var offset = stream.Length;
        stream.Position = offset;
        var sequence = manifest.JournalSequence + 1;
        var entry = new ArchiveRecoveryJournalEntry(sequence, CopyIntent(intent));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entry);
        stream.Write(bytes);
        stream.WriteByte((byte)'\n');
        stream.Flush();
        manifest.JournalSequence = sequence;
        stream.Position = offset;
        var persistedBytes = new byte[bytes.Length];
        stream.ReadExactly(persistedBytes);
        var persisted = System.Text.Json.JsonSerializer.Deserialize<ArchiveRecoveryJournalEntry>(persistedBytes)
            ?? throw new InvalidDataException("Archive recovery journal publication could not be verified.");
        if (persisted.Sequence != sequence || !SameIntentIdentity(persisted.Intent, intent) || persisted.Intent.State != intent.State)
            throw new IOException("Archive recovery journal publication could not be verified.");
    }

    private static ArchiveRecoveryIntent CopyIntent(ArchiveRecoveryIntent intent) => new()
    {
        InputPath = intent.InputPath,
        RelativePath = intent.RelativePath,
        TargetPath = intent.TargetPath,
        FileSize = intent.FileSize,
        Sha256 = intent.Sha256,
        State = intent.State
    };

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

    private static void CompactRecoveryManifest(string stagingRoot, ArchiveRecoveryManifest manifest, Action? afterSnapshotPublish)
    {
        var journal = Path.Combine(stagingRoot, RecoveryJournalFileName);
        if (!File.Exists(journal)) return;
        SaveRecoveryManifest(stagingRoot, manifest);
        afterSnapshotPublish?.Invoke();
        RejectReparseComponents(journal);
        File.Delete(journal);
    }

    private static void SaveRecoveryManifest(string stagingRoot, ArchiveRecoveryManifest manifest)
    {
        var path = Path.Combine(stagingRoot, RecoveryManifestFileName);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(stream, manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string NormalizeRelativePath(string path)
    {
        return ArchiveCatalogStore.NormalizeRelativePath(path);
    }

    private sealed class ArchiveRecoveryManifest
    {
        public int Version { get; set; }
        public string ArchiveRoot { get; set; } = "";
        public List<ArchiveRecoveryIntent> Intents { get; set; } = [];
        public long JournalSequence { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public Dictionary<(string InputPath, string RelativePath), ArchiveRecoveryIntent> ByIdentity { get; set; } = new(ArchiveCatalogStore.SourceIdentityEqualityComparer);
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
    private sealed record ArchiveRecoveryJournalEntry(long Sequence, ArchiveRecoveryIntent Intent);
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

internal sealed record ArchiveCandidate(string Path, long Size, string Sha256);

/// <summary>Indexes duplicate candidates by the only values used to identify a possible content match.</summary>
internal sealed class ArchiveCandidateIndex
{
    private readonly Dictionary<CandidateKey, List<ArchiveCandidate>> _byContent = [];

    public void Add(ArchiveCandidate candidate)
    {
        var key = new CandidateKey(candidate.Size, NormalizeHash(candidate.Sha256));
        if (!_byContent.TryGetValue(key, out var candidates))
            _byContent.Add(key, candidates = []);
        candidates.Add(candidate);
    }

    public IReadOnlyList<ArchiveCandidate> Find(long size, string sha256) =>
        _byContent.TryGetValue(new CandidateKey(size, NormalizeHash(sha256)), out var candidates)
            ? candidates
            : Array.Empty<ArchiveCandidate>();

    private static string NormalizeHash(string sha256) => sha256.ToUpperInvariant();

    private readonly record struct CandidateKey(long Size, string Sha256);
}
