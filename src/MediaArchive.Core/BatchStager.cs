using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MediaArchive.Core;

public sealed record BatchInputResult(string InputPath, string StagedRoot, bool Succeeded, string? Error);

public sealed record BatchStagingResult(string StagingRoot, IReadOnlyList<BatchInputResult> Inputs)
{
    public bool IsComplete => Inputs.All(input => input.Succeeded);
}

/// <summary>Copies ZIP and directory inputs to isolated roots without modifying their sources.</summary>
public sealed class BatchStager
{
    public const string ManifestFileName = ".mediaarchive-batch.json";
    private const string ManifestJournalFileName = ".mediaarchive-batch-pending.jsonl";
    private const int ManifestVersion = 1;
    private readonly Action<string, string>? _beforeFileWrite;
    private readonly Action<string>? _beforeInitialManifestPublish;
    private readonly Action<string>? _afterTargetPublish;
    private readonly Action? _afterManifestSnapshotPublish;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public BatchStager() { }

    internal BatchStager(Action<string, string> beforeFileWrite) => _beforeFileWrite = beforeFileWrite;

    internal BatchStager(Action<string, string>? beforeFileWrite, Action<string>? beforeInitialManifestPublish, Action<string>? afterTargetPublish)
        : this(beforeFileWrite, beforeInitialManifestPublish, afterTargetPublish, null) { }

    internal BatchStager(Action<string, string>? beforeFileWrite, Action<string>? beforeInitialManifestPublish, Action<string>? afterTargetPublish, Action? afterManifestSnapshotPublish)
    {
        _beforeFileWrite = beforeFileWrite;
        _beforeInitialManifestPublish = beforeInitialManifestPublish;
        _afterTargetPublish = afterTargetPublish;
        _afterManifestSnapshotPublish = afterManifestSnapshotPublish;
    }

    public BatchStagingResult Stage(IEnumerable<string> inputs, string stagingParent, string archiveRoot, string stagingDirectoryName)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var supplied = inputs.ToArray();
        try
        {
            var paths = NormalizeInputs(supplied);
            var parent = Path.GetFullPath(stagingParent);
            var archive = Path.GetFullPath(archiveRoot);
            ValidateConfiguration(paths, parent, archive, stagingDirectoryName);
            var staging = Path.Combine(parent, stagingDirectoryName);
            if (Directory.Exists(staging) || File.Exists(staging))
            {
                if (!Directory.Exists(staging)) throw new IOException($"Staging path is not a directory: {staging}");
                var manifestPath = Path.Combine(staging, ManifestFileName);
                if (!File.Exists(manifestPath))
                {
                    if (Directory.EnumerateFileSystemEntries(staging).Any()) throw new IOException($"Staging directory already exists and is nonempty; no valid manifest: {staging}");
                    var manifest = NewManifest(paths, archive);
                    _beforeInitialManifestPublish?.Invoke(staging);
                    SaveManifest(staging, manifest);
                    return Process(staging, paths, archive, manifest);
                }
                var existing = ReadManifest(staging);
                ValidateResume(existing, paths, archive);
                return Process(staging, paths, archive, existing);
            }

            Directory.CreateDirectory(parent);
            RejectReparseComponents(parent);
            Directory.CreateDirectory(staging);
            RejectReparseComponents(staging);
            var initial = NewManifest(paths, archive);
            _beforeInitialManifestPublish?.Invoke(staging);
            SaveManifest(staging, initial);
            return Process(staging, paths, archive, initial);
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return FailureResult(SafeFullPath(stagingParent, stagingDirectoryName), supplied, ex.Message);
        }
    }

    /// <summary>Resumes the fixed input order recorded in a staging manifest.</summary>
    public BatchStagingResult Resume(IEnumerable<string> inputs, string stagingRoot, string archiveRoot)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var supplied = inputs.ToArray();
        try
        {
            var paths = NormalizeInputs(supplied);
            var staging = Path.GetFullPath(stagingRoot);
            var archive = Path.GetFullPath(archiveRoot);
            RejectReparseComponents(staging);
            RejectReparseComponents(archive);
            if (!Directory.Exists(staging)) throw new DirectoryNotFoundException($"Staging root does not exist: {staging}");
            var manifest = ReadManifest(staging);
            ValidateResume(manifest, paths, archive);
            return Process(staging, paths, archive, manifest);
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return FailureResult(SafeFullPath(stagingRoot), supplied, ex.Message);
        }
    }

    private BatchStagingResult Process(string staging, string[] paths, string archive, BatchManifest manifest)
    {
        ValidatePreviouslyVerifiedFiles(staging, paths, manifest);
        var results = new List<BatchInputResult>(paths.Length);
        for (var index = 0; index < paths.Length; index++)
        {
            var input = paths[index];
            var rootRelative = $"input-{index + 1:D4}";
            var destination = Path.Combine(staging, rootRelative);
            var record = manifest.Inputs[index];
            record.StagedRoot = rootRelative;
            record.Error = null;
            try
            {
                ValidateInputDestination(input, destination, staging, archive);
                Directory.CreateDirectory(destination);
                if (Directory.Exists(input)) ProcessFolder(input, destination, record, staging, index);
                else if (string.Equals(Path.GetExtension(input), ".zip", StringComparison.OrdinalIgnoreCase)) ProcessZip(input, destination, record, staging, index);
                else throw new IOException("Input must be a ZIP file or extracted folder.");
                record.Completed = true;
                record.Error = null;
                AppendInputResult(staging, manifest, index, completed: true, error: null);
                results.Add(new(input, destination, true, null));
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                record.Completed = false;
                record.Error = ex.Message;
                AppendInputResult(staging, manifest, index, completed: false, error: ex.Message);
                results.Add(new(input, destination, false, ex.Message));
            }
        }
        CompactManifest(staging, manifest, _afterManifestSnapshotPublish);
        return new(staging, results);
    }

    private void ProcessFolder(string source, string destination, BatchInputManifest input, string staging, int inputIndex)
    {
        var seen = new HashSet<string>(PathComparer);
        ProcessFolderDirectory(source, source, destination, input, staging, inputIndex, seen);
        EnsureCompletedFilesUnchanged(input, seen);
    }

    private void ProcessFolderDirectory(string sourceRoot, string current, string destination, BatchInputManifest input, string staging, int inputIndex, HashSet<string> seen)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(current))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException($"Link or reparse point rejected: {path}");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                ProcessFolderDirectory(sourceRoot, path, destination, input, staging, inputIndex, seen);
                continue;
            }
            var relative = Path.GetRelativePath(sourceRoot, path);
            seen.Add(relative);
            var hash = HashFile(path);
            StageOneFile(path, relative, destination, input, inputIndex, staging, hash, copy => File.Copy(path, copy, overwrite: false));
        }
    }

    private void ProcessZip(string source, string destination, BatchInputManifest input, string staging, int inputIndex)
    {
        using var archive = ZipFile.OpenRead(source);
        var destinations = new HashSet<string>(PathComparer);
        var seen = new HashSet<string>(PathComparer);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            ValidateZipEntry(entry, name, destination, destinations);
            var isDirectory = name.EndsWith('/') || string.IsNullOrEmpty(entry.Name);
            if (isDirectory)
            {
                Directory.CreateDirectory(Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar)));
                continue;
            }
            var relative = name.Replace('/', Path.DirectorySeparatorChar);
            seen.Add(relative);
            string hash;
            using (var entryStream = entry.Open()) hash = Convert.ToHexString(SHA256.HashData(entryStream));
            StageOneFile(source, relative, destination, input, inputIndex, staging, hash, copy =>
            {
                using var entryStream = entry.Open();
                using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                entryStream.CopyTo(output);
            });
        }
        EnsureCompletedFilesUnchanged(input, seen);
    }

    private void StageOneFile(string sourcePath, string relative, string destination, BatchInputManifest input, int inputIndex, string staging, string expectedHash, Action<string> writeTemp)
    {
        var target = Path.GetFullPath(Path.Combine(destination, relative));
        if (!IsWithin(destination, target)) throw new IOException($"Unsafe staging path rejected: {relative}");
        RejectReparseComponents(Path.GetDirectoryName(target)!);
        RejectReparseComponents(target);
        input.FilesByRelativePath.TryGetValue(relative, out var existing);
        if (existing is { State: "verified" })
        {
            if (!string.Equals(existing.Sha256, expectedHash, StringComparison.Ordinal)) throw new IOException($"Completed input changed: {relative}");
            if (!File.Exists(target) || !string.Equals(HashFile(target), existing.Sha256, StringComparison.Ordinal)) throw new IOException($"Completed staged file changed or is missing: {relative}");
            return;
        }
        if (File.Exists(target))
        {
            if (existing is null || !string.Equals(existing.Sha256, expectedHash, StringComparison.Ordinal) || !string.Equals(HashFile(target), expectedHash, StringComparison.Ordinal))
                throw new IOException($"Unowned or mismatching staged target collision: {target}");
            existing.State = "verified";
            AppendFileState(staging, input.Owner!, inputIndex, existing);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        existing ??= new StagedFileManifest { RelativePath = relative };
        existing.Sha256 = expectedHash;
        existing.State = "in_progress";
        existing.TemporaryPath ??= Path.GetRelativePath(staging, Path.Combine(Path.GetDirectoryName(target)!, $".ma-{inputIndex + 1:D4}-{Guid.NewGuid():N}.tmp"));
        if (!input.FilesByRelativePath.ContainsKey(relative)) input.Files.Add(existing);
        input.FilesByRelativePath[relative] = existing;
        var manifest = input.Owner ?? throw new InvalidDataException("Input manifest owner is missing.");
        AppendFileState(staging, manifest, inputIndex, existing);
        var temporary = Path.Combine(staging, existing.TemporaryPath);
        try
        {
            if (File.Exists(temporary))
            {
                RejectReparseComponents(temporary);
                if (!string.Equals(HashFile(temporary), expectedHash, StringComparison.Ordinal)) File.Delete(temporary);
            }
            if (!File.Exists(temporary))
            {
                _beforeFileWrite?.Invoke(sourcePath, target);
                writeTemp(temporary);
            }
            if (!string.Equals(HashFile(temporary), expectedHash, StringComparison.Ordinal)) throw new IOException($"Staged bytes failed verification: {relative}");
            File.Move(temporary, target, overwrite: false);
            _afterTargetPublish?.Invoke(target);
            existing.State = "verified";
            existing.TemporaryPath = null;
            AppendFileState(staging, manifest, inputIndex, existing);
        }
        catch
        {
            // Manifest-owned temporary data is retained and can be safely reconciled on resume.
            throw;
        }
    }

    private static void EnsureCompletedFilesUnchanged(BatchInputManifest input, HashSet<string> seen)
    {
        foreach (var file in input.Files)
            if (!seen.Contains(file.RelativePath)) throw new IOException($"Previously recorded input file is missing: {file.RelativePath}");
    }

    private static void ValidatePreviouslyVerifiedFiles(string staging, string[] paths, BatchManifest manifest)
    {
        for (var inputIndex = 0; inputIndex < manifest.Inputs.Count; inputIndex++)
        {
            var input = manifest.Inputs[inputIndex];
            var source = paths[inputIndex];
            foreach (var file in input.Files.Where(file => file.State == "verified"))
            {
                var stagedRoot = Path.Combine(staging, input.StagedRoot);
                var stagedPath = Path.GetFullPath(Path.Combine(stagedRoot, file.RelativePath));
                if (!IsWithin(stagedRoot, stagedPath) || PathComparer.Equals(stagedRoot, stagedPath)) throw new InvalidDataException("Manifest verified file resolves outside its staged input.");
                RejectReparseComponents(stagedPath);
                if (!File.Exists(stagedPath) || !string.Equals(HashFile(stagedPath), file.Sha256, StringComparison.Ordinal))
                    throw new IOException($"Completed staged file changed or is missing: {file.RelativePath}");

                var sourceHash = HashInputFile(source, file.RelativePath);
                if (!string.Equals(sourceHash, file.Sha256, StringComparison.Ordinal))
                    throw new IOException($"Completed input changed: {file.RelativePath}");
            }
        }
    }

    private static string HashInputFile(string input, string relative)
    {
        RejectReparseComponents(input);
        if (Directory.Exists(input))
        {
            var sourcePath = Path.GetFullPath(Path.Combine(input, relative));
            if (!IsWithin(input, sourcePath) || !File.Exists(sourcePath)) throw new IOException($"Completed input file is missing: {relative}");
            RejectReparseComponents(sourcePath);
            return HashFile(sourcePath);
        }

        if (!File.Exists(input) || !string.Equals(Path.GetExtension(input), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Completed input is missing or is no longer a ZIP: {input}");
        using var archive = ZipFile.OpenRead(input);
        var expectedName = relative.Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/');
        var matches = archive.Entries.Where(entry => string.Equals(entry.FullName.Replace('\\', '/'), expectedName, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1) throw new IOException($"Completed ZIP input entry is missing or ambiguous: {relative}");
        using var stream = matches[0].Open();
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void ValidateZipEntry(ZipArchiveEntry entry, string name, string destination, HashSet<string> destinations)
    {
        if (name.StartsWith('/') || Path.IsPathRooted(name) || name.Split('/').Any(part => part == ".." || part.Contains(':')))
            throw new IOException($"Unsafe ZIP path rejected: {entry.FullName}");
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            throw new IOException($"ZIP link rejected: {entry.FullName}");
        var target = Path.GetFullPath(Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(destination, target)) throw new IOException($"Unsafe ZIP path rejected: {entry.FullName}");
        if (!destinations.Add(target)) throw new IOException($"Duplicate ZIP destination rejected: {entry.FullName}");
        var ancestor = Path.GetDirectoryName(target);
        while (ancestor is not null && IsWithin(destination, ancestor) && ancestor != destination)
        {
            if (File.Exists(ancestor)) throw new IOException($"ZIP file/directory collision rejected: {entry.FullName}");
            ancestor = Path.GetDirectoryName(ancestor);
        }
        var isDirectory = name.EndsWith('/') || string.IsNullOrEmpty(entry.Name);
        if (isDirectory && File.Exists(target) || !isDirectory && Directory.Exists(target)) throw new IOException($"ZIP file/directory collision rejected: {entry.FullName}");
    }

    private static void ValidateInputDestination(string input, string destination, string staging, string archive)
    {
        if (!File.Exists(input) && !Directory.Exists(input)) throw new DirectoryNotFoundException($"Path does not exist: {input}");
        RejectReparseComponents(input);
        RejectReparseComponents(destination);
        foreach (var root in new[] { input, archive })
            if (Overlaps(root, staging)) throw new IOException($"Input and destination paths overlap: {root} and {staging}");
    }

    private static void ValidateConfiguration(string[] paths, string parent, string archive, string name)
    {
        if (paths.Length == 0) throw new ArgumentException("At least one input is required.", nameof(paths));
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("A simple staging directory name is required.", nameof(name));
        RejectReparseComponents(parent);
        RejectReparseComponents(archive);
        var staging = Path.Combine(parent, name);
        foreach (var root in paths.Append(archive).Append(staging)) RejectReparseComponents(root);
        var allRoots = paths.Append(archive).Append(staging).ToArray();
        for (var i = 0; i < allRoots.Length; i++)
            for (var j = i + 1; j < allRoots.Length; j++)
                if (Overlaps(allRoots[i], allRoots[j])) throw new IOException($"Input and destination paths overlap: {allRoots[i]} and {allRoots[j]}");
    }

    private static void ValidateResume(BatchManifest manifest, string[] paths, string archive)
    {
        if (manifest.Version != ManifestVersion) throw new InvalidDataException("Unsupported staging manifest version.");
        if (!PathComparer.Equals(manifest.ArchiveRoot, archive)) throw new IOException("Archive root does not match the staging manifest.");
        if (manifest.Inputs.Count != paths.Length) throw new IOException("Input count does not match the staging manifest.");
        for (var i = 0; i < paths.Length; i++)
        {
            if (!PathComparer.Equals(manifest.Inputs[i].InputPath, paths[i])) throw new IOException("Input order or identity does not match the staging manifest.");
            manifest.Inputs[i].Owner = manifest;
        }
    }

    private static BatchManifest NewManifest(string[] paths, string archive)
    {
        var manifest = new BatchManifest
        {
            Version = ManifestVersion,
            ArchiveRoot = archive,
            Inputs = paths.Select((path, index) => new BatchInputManifest { InputPath = path, StagedRoot = $"input-{index + 1:D4}" }).ToList()
        };
        InitializeManifestIndexes(manifest);
        return manifest;
    }

    private static BatchManifest ReadManifest(string staging)
    {
        var path = Path.Combine(staging, ManifestFileName);
        try
        {
            var manifest = JsonSerializer.Deserialize<BatchManifest>(File.ReadAllText(path)) ?? throw new InvalidDataException("Staging manifest is empty.");
            if (manifest.Inputs is null || manifest.Inputs.Any(input => input is null || input.Files is null || string.IsNullOrWhiteSpace(input.InputPath))) throw new InvalidDataException("Staging manifest is malformed.");
            InitializeManifestIndexes(manifest);
            ValidateManifestContents(manifest, staging);
            ReplayManifestJournal(staging, manifest);
            ValidateManifestContents(manifest, staging);
            return manifest;
        }
        catch (JsonException ex) { throw new InvalidDataException($"Staging manifest is malformed: {ex.Message}", ex); }
    }

    private static void ValidateManifestContents(BatchManifest manifest, string staging)
    {
        if (manifest.ArchiveRoot is null || !Path.IsPathRooted(manifest.ArchiveRoot)) throw new InvalidDataException("Staging manifest has an invalid archive root.");
        for (var index = 0; index < manifest.Inputs.Count; index++)
        {
            var input = manifest.Inputs[index];
            var expectedRoot = $"input-{index + 1:D4}";
            if (!PathComparer.Equals(input.StagedRoot, expectedRoot) || !Path.IsPathRooted(input.InputPath)) throw new InvalidDataException("Staging manifest has an invalid input identity.");
            var inputRoot = Path.GetFullPath(Path.Combine(staging, expectedRoot));
            var known = new HashSet<string>(PathComparer);
            input.FilesByRelativePath.Clear();
            foreach (var file in input.Files)
            {
                if (file is null || string.IsNullOrWhiteSpace(file.RelativePath) || Path.IsPathRooted(file.RelativePath) || !known.Add(file.RelativePath))
                    throw new InvalidDataException("Staging manifest contains an invalid or duplicate file identity.");
                if (file.State is not ("pending" or "in_progress" or "verified") || string.IsNullOrEmpty(file.Sha256) || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Staging manifest contains an invalid file state or hash.");
                var target = Path.GetFullPath(Path.Combine(inputRoot, file.RelativePath));
                if (!IsWithin(inputRoot, target) || PathComparer.Equals(inputRoot, target)) throw new InvalidDataException("Staging manifest contains an unsafe target path.");
                if (file.TemporaryPath is not null)
                {
                    if (Path.IsPathRooted(file.TemporaryPath)) throw new InvalidDataException("Staging manifest contains an unsafe temporary path.");
                    var temporary = Path.GetFullPath(Path.Combine(staging, file.TemporaryPath));
                    if (!IsWithin(staging, temporary) || !PathComparer.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(temporary)) || !Path.GetFileName(temporary).StartsWith(".ma-", StringComparison.Ordinal) || !Path.GetFileName(temporary).EndsWith(".tmp", StringComparison.Ordinal))
                        throw new InvalidDataException("Staging manifest contains an invalid owned temporary path.");
                }
                if (file.State == "in_progress" && file.TemporaryPath is null) throw new InvalidDataException("In-progress staging record has no owned temporary path.");
                if (file.State == "verified" && file.TemporaryPath is not null) throw new InvalidDataException("Verified staging record has an unexpected temporary path.");
                input.FilesByRelativePath.Add(file.RelativePath, file);
            }
        }
    }

    private static void InitializeManifestIndexes(BatchManifest manifest)
    {
        foreach (var input in manifest.Inputs)
        {
            input.Owner = manifest;
            input.FilesByRelativePath = new(PathComparer);
            foreach (var file in input.Files) input.FilesByRelativePath.TryAdd(file.RelativePath, file);
        }
    }

    private static void ReplayManifestJournal(string staging, BatchManifest manifest)
    {
        var journal = Path.Combine(staging, ManifestJournalFileName);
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
                var entry = JsonSerializer.Deserialize<BatchManifestJournalEntry>(line.ToArray())
                    ?? throw new InvalidDataException("Staging manifest journal contains an empty record.");
                if (entry.Sequence > manifest.JournalSequence)
                {
                    if (entry.Sequence != expectedSequence++) throw new InvalidDataException("Staging manifest journal sequence is inconsistent.");
                    ApplyManifestEvent(manifest, entry);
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

    private static void ApplyManifestEvent(BatchManifest manifest, BatchManifestJournalEntry entry)
    {
        if (entry.InputIndex < 0 || entry.InputIndex >= manifest.Inputs.Count)
            throw new InvalidDataException("Staging manifest journal references an unknown input.");
        var input = manifest.Inputs[entry.InputIndex];
        if (entry.File is not null)
        {
            if (entry.Completed.HasValue) throw new InvalidDataException("Staging manifest journal file event has invalid completion state.");
            var file = entry.File;
            if (string.IsNullOrWhiteSpace(file.RelativePath) || Path.IsPathRooted(file.RelativePath))
                throw new InvalidDataException("Staging manifest journal contains an invalid file path.");
            if (input.FilesByRelativePath.TryGetValue(file.RelativePath, out var existing))
            {
                if (existing.State == "verified" && (file.State != "verified" || !string.Equals(existing.Sha256, file.Sha256, StringComparison.Ordinal)))
                    throw new InvalidDataException("Staging manifest journal attempts to change a completed file.");
                existing.Sha256 = file.Sha256;
                existing.State = file.State;
                existing.TemporaryPath = file.TemporaryPath;
            }
            else
            {
                input.Files.Add(file);
            }
            input.FilesByRelativePath[file.RelativePath] = file;
            return;
        }
        if (!entry.Completed.HasValue) throw new InvalidDataException("Staging manifest journal contains an empty event.");
        input.Completed = entry.Completed.Value;
        input.Error = entry.Error;
    }

    private static void AppendFileState(string staging, BatchManifest manifest, int inputIndex, StagedFileManifest file) =>
        AppendManifestEvent(staging, manifest, new(0, inputIndex, CopyFile(file), null, null));

    private static void AppendInputResult(string staging, BatchManifest manifest, int inputIndex, bool completed, string? error) =>
        AppendManifestEvent(staging, manifest, new(0, inputIndex, null, completed, error));

    private static void AppendManifestEvent(string staging, BatchManifest manifest, BatchManifestJournalEntry entry)
    {
        var journal = Path.Combine(staging, ManifestJournalFileName);
        RejectReparseComponents(journal);
        using var stream = new FileStream(journal, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        // ReadManifest truncates an incomplete tail once on startup. During this call each
        // append is newline terminated, so locating the end must remain O(1) per item.
        var offset = stream.Length;
        stream.Position = offset;
        entry = entry with { Sequence = manifest.JournalSequence + 1 };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
        stream.Write(bytes);
        stream.WriteByte((byte)'\n');
        stream.Flush();
        manifest.JournalSequence = entry.Sequence;
        stream.Position = offset;
        var persistedBytes = new byte[bytes.Length];
        stream.ReadExactly(persistedBytes);
        var persisted = JsonSerializer.Deserialize<BatchManifestJournalEntry>(persistedBytes)
            ?? throw new InvalidDataException("Staging manifest journal publication could not be verified.");
        if (persisted.Sequence != entry.Sequence || persisted.InputIndex != entry.InputIndex || persisted.File?.RelativePath != entry.File?.RelativePath || persisted.Completed != entry.Completed)
            throw new IOException("Staging manifest journal publication could not be verified.");
    }

    private static StagedFileManifest CopyFile(StagedFileManifest file) => new()
    {
        RelativePath = file.RelativePath,
        Sha256 = file.Sha256,
        State = file.State,
        TemporaryPath = file.TemporaryPath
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

    private static void CompactManifest(string staging, BatchManifest manifest, Action? afterSnapshotPublish)
    {
        var journal = Path.Combine(staging, ManifestJournalFileName);
        if (!File.Exists(journal)) return;
        SaveManifest(staging, manifest);
        afterSnapshotPublish?.Invoke();
        RejectReparseComponents(journal);
        File.Delete(journal);
    }

    private static void SaveManifest(string staging, BatchManifest manifest)
    {
        var path = Path.Combine(staging, ManifestFileName);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(manifest, JsonOptions));
        File.Move(temporary, path, overwrite: true);
    }

    private static string[] NormalizeInputs(IEnumerable<string> inputs) => inputs.Select(path => Path.GetFullPath(path ?? throw new ArgumentException("Input path cannot be null."))).ToArray();
    private static string HashFile(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static bool IsExpectedFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or JsonException;
    private static BatchStagingResult FailureResult(string staging, string[] supplied, string error) => new(staging, supplied.Select(input => new BatchInputResult(input ?? "", "", false, error)).DefaultIfEmpty(new("", "", false, error)).ToArray());
    private static string SafeFullPath(string parent, string name) { try { return Path.GetFullPath(Path.Combine(parent, name)); } catch { return ""; } }
    private static string SafeFullPath(string path) { try { return Path.GetFullPath(path); } catch { return ""; } }

    private static void RejectReparseComponents(string path)
    {
        var full = Path.GetFullPath(path);
        var current = new DirectoryInfo(full);
        while (current is not null)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException($"Link or reparse point in path: {current.FullName}");
            current = current.Parent;
        }
        var file = new FileInfo(full);
        if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException($"Link or reparse point in path: {file.FullName}");
    }

    private static bool Overlaps(string left, string right) => IsWithin(left, right) || IsWithin(right, left);
    private static bool IsWithin(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class BatchManifest
    {
        public int Version { get; set; }
        public string ArchiveRoot { get; set; } = "";
        public List<BatchInputManifest> Inputs { get; set; } = [];
        public long JournalSequence { get; set; }
    }
    private sealed class BatchInputManifest
    {
        [System.Text.Json.Serialization.JsonIgnore] public BatchManifest? Owner { get; set; }
        public string InputPath { get; set; } = "";
        public string StagedRoot { get; set; } = "";
        public bool Completed { get; set; }
        public string? Error { get; set; }
        public List<StagedFileManifest> Files { get; set; } = [];
        [System.Text.Json.Serialization.JsonIgnore] public Dictionary<string, StagedFileManifest> FilesByRelativePath { get; set; } = new(PathComparer);
    }
    private sealed class StagedFileManifest
    {
        public string RelativePath { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string State { get; set; } = "pending";
        public string? TemporaryPath { get; set; }
    }
    private sealed record BatchManifestJournalEntry(long Sequence, int InputIndex, StagedFileManifest? File, bool? Completed, string? Error);
}
