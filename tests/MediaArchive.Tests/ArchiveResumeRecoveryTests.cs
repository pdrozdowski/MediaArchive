using MediaArchive.Core;
using System.Security.Cryptography;

namespace MediaArchive.Tests;

public sealed class ArchiveResumeRecoveryTests
{
    [Fact]
    public void ResumeReconcilesIntentPersistedBeforeTargetCreation()
    {
        using var batch = TestBatch.Create("photo.jpg", [1, 2, 3, 4]);
        var first = new ArchiveCopier((path, mode, access, share) =>
        {
            if (path == batch.Target && mode == FileMode.CreateNew) throw new IOException("interrupted before copy");
            return new FileStream(path, mode, access, share);
        }).Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.Empty(first.VerifiedCopies);
        Assert.Contains("interrupted before copy", Assert.Single(first.Diagnostics).Message);
        Assert.False(File.Exists(batch.Target));
        Assert.True(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive.json")));

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.Equal(Hash(batch.Bytes), Assert.Single(resumed.VerifiedCopies).Sha256);
    }

    [Fact]
    public void ResumeReplaysRecoveryJournalWhenStoppedBeforeTargetCreation()
    {
        using var batch = TestBatch.Create("photo.jpg", [1, 2, 3, 4]);
        var interrupted = new ArchiveCopier((path, mode, access, share) =>
        {
            if (path == batch.Target && mode == FileMode.CreateNew) throw new OperationCanceledException();
            return new FileStream(path, mode, access, share);
        });
        Assert.Throws<OperationCanceledException>(() => interrupted.Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot));
        Assert.True(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));
        Assert.False(File.Exists(batch.Target));

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.False(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));
    }

    [Fact]
    public void ResumeTruncatesOnlyIncompleteTrailingArchiveJournalBytes()
    {
        using var batch = TestBatch.Create("photo.jpg", [1, 2, 3, 4]);
        var interrupted = new ArchiveCopier((path, mode, access, share) =>
        {
            if (path == batch.Target && mode == FileMode.CreateNew) throw new OperationCanceledException();
            return new FileStream(path, mode, access, share);
        });
        Assert.Throws<OperationCanceledException>(() => interrupted.Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot));
        var journal = Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl");
        using (var stream = new FileStream(journal, FileMode.Append, FileAccess.Write)) stream.Write("{incomplete"u8);

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void ResumeRehashesTargetWhenStoppedAfterVerificationBeforeJournalState()
    {
        using var batch = TestBatch.Create("photo.jpg", [5, 6, 7]);
        var interrupted = new ArchiveCopier((path, mode, access, share) => new FileStream(path, mode, access, share),
            _ => throw new OperationCanceledException());
        Assert.Throws<OperationCanceledException>(() => interrupted.Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot));
        Assert.True(File.Exists(batch.Target));
        Assert.True(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(Hash(batch.Bytes), Assert.Single(resumed.VerifiedCopies).Sha256);
        Assert.False(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));
    }

    [Fact]
    public void ResumeIsIdempotentWhenStoppedAfterRecoverySnapshotPublish()
    {
        using var batch = TestBatch.Create("photo.jpg", [8, 9]);
        var interrupted = new ArchiveCopier((path, mode, access, share) => new FileStream(path, mode, access, share), null,
            () => throw new OperationCanceledException());
        Assert.Throws<OperationCanceledException>(() => interrupted.Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot));
        Assert.True(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive.json")));
        Assert.True(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.False(File.Exists(Path.Combine(batch.StagingRoot, ".mediaarchive-archive-pending.jsonl")));
    }

    [Fact]
    public void PartialOwnedTargetIsPreservedUntilManualCorrectionThenResumed()
    {
        using var batch = TestBatch.Create("photo.jpg", [1, 2, 3, 4]);
        var failed = new ArchiveCopier((path, mode, access, share) =>
        {
            var stream = new FileStream(path, mode, access, share);
            return mode == FileMode.CreateNew ? new FailingWriteStream(stream) : stream;
        }).Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);
        Assert.Empty(failed.VerifiedCopies);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(batch.Target));

        var unresolved = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.Empty(unresolved.VerifiedCopies);
        Assert.Contains("manual correction", Assert.Single(unresolved.Diagnostics).Message);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(batch.Target));

        // Simulates the operator's manual correction of the partial destination.
        File.Delete(batch.Target);
        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Source));
    }

    [Fact]
    public void ResumeRehashesTargetAfterInterruptionFollowingVerification()
    {
        using var batch = TestBatch.Create("photo.jpg", [5, 6, 7]);
        var interrupted = new ArchiveCopier((path, mode, access, share) => new FileStream(path, mode, access, share), _ => throw new IOException("stop after verification"))
            .Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.Empty(interrupted.VerifiedCopies);
        Assert.Contains("stop after verification", Assert.Single(interrupted.Diagnostics).Message);
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));

        var resumed = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.True(resumed.Succeeded, string.Join(" | ", resumed.Diagnostics.Select(d => d.Message)));
        Assert.Equal(Hash(batch.Bytes), Assert.Single(resumed.VerifiedCopies).Sha256);
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
    }

    [Fact]
    public void MatchingUnownedArchiveTargetIsNotAdoptedOrOverwritten()
    {
        using var batch = TestBatch.Create("photo.jpg", [8, 9]);
        Directory.CreateDirectory(Path.GetDirectoryName(batch.Target)!);
        File.WriteAllBytes(batch.Target, batch.Bytes);

        var result = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);

        Assert.Empty(result.VerifiedCopies);
        Assert.Contains("unowned", Assert.Single(result.Diagnostics).Message);
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Source));
    }

    [Fact]
    public void CatalogPublishesEachAssociationAndKeepsPriorRecordsAcrossSaveInterruption()
    {
        using var batch = TestBatch.CreateTwo();
        var copies = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);
        Assert.True(copies.Succeeded, string.Join(" | ", copies.Diagnostics.Select(d => d.Message)));
        var prior = new ArchiveCatalogEntry("old-input", "old.jpg", "old.jpg", "photo", "2020", "old.jpg", null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "00", new(null, null, null, null), ["width"]);
        ArchiveCatalogStore.Save(batch.ArchiveRoot, [prior]);
        var saveCount = 0;
        var integrator = new ArchiveCatalogIntegrator(new MediaProbe(_ => "{}"), (root, additions) =>
        {
            saveCount++;
            if (saveCount == 2) throw new IOException("interrupted before second catalog save");
            ArchiveCatalogStore.Save(root, additions);
        });

        var result = integrator.Integrate(batch.Staging, batch.Inspection, copies, batch.ArchiveRoot);

        Assert.Contains(result.Diagnostics, d => d.Code == "catalog-write-failed" && d.RelativePath == "second.jpg");
        var persisted = ArchiveCatalogStore.Read(batch.ArchiveRoot).Items;
        Assert.Contains(persisted, entry => entry.InputPath == "old-input" && entry.FileName == "old.jpg");
        Assert.Contains(persisted, entry => entry.InputPath == batch.InputPath && entry.RelativePath == "first.jpg");
        Assert.DoesNotContain(persisted, entry => entry.InputPath == batch.InputPath && entry.RelativePath == "second.jpg");
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.FirstTarget));
        Assert.Equal(batch.SecondBytes, File.ReadAllBytes(batch.SecondTarget));
    }

    [Fact]
    public void CatalogRecordWrittenBeforeInterruptionRemainsAvailableWithEarlierRecords()
    {
        using var batch = TestBatch.Create("photo.jpg", [3, 1, 4]);
        var copies = new ArchiveCopier().Copy(batch.Staging, batch.Inspection, batch.ArchiveRoot);
        Assert.True(copies.Succeeded, string.Join(" | ", copies.Diagnostics.Select(d => d.Message)));
        var prior = new ArchiveCatalogEntry("old-input", "old.jpg", "old.jpg", "photo", "2020", "old.jpg", null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "00", new(null, null, null, null), ["width"]);
        ArchiveCatalogStore.Save(batch.ArchiveRoot, [prior]);
        var integrator = new ArchiveCatalogIntegrator(new MediaProbe(_ => "{}"), (root, additions) =>
        {
            ArchiveCatalogStore.Save(root, additions);
            throw new IOException("interrupted immediately after catalog replace");
        });

        var result = integrator.Integrate(batch.Staging, batch.Inspection, copies, batch.ArchiveRoot);

        Assert.Contains(result.Diagnostics, d => d.Code == "catalog-write-failed" && d.RelativePath == "photo.jpg");
        var persisted = ArchiveCatalogStore.Read(batch.ArchiveRoot).Items;
        Assert.Contains(persisted, entry => entry.InputPath == "old-input" && entry.FileName == "old.jpg");
        Assert.Contains(persisted, entry => entry.InputPath == batch.InputPath && entry.RelativePath == "photo.jpg");
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Source));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class TestBatch : IDisposable
    {
        private readonly string _root;
        public string StagingRoot { get; }
        public string ArchiveRoot { get; }
        public string InputPath { get; }
        public string Source { get; }
        public string Target { get; }
        public string FirstTarget { get; }
        public string SecondTarget { get; }
        public byte[] Bytes { get; }
        public byte[] SecondBytes { get; }
        public BatchStagingResult Staging { get; }
        public BatchInspectionResult Inspection { get; }

        private TestBatch(string root, string[] names, byte[][] contents)
        {
            _root = root;
            StagingRoot = Path.Combine(root, "stage");
            ArchiveRoot = Path.Combine(root, "archive");
            InputPath = Path.Combine(root, "input");
            Directory.CreateDirectory(StagingRoot);
            var staged = Path.Combine(StagingRoot, "input-0001");
            Directory.CreateDirectory(staged);
            Directory.CreateDirectory(InputPath);
            Bytes = contents[0];
            SecondBytes = contents.Length > 1 ? contents[1] : [];
            Source = Path.Combine(staged, names[0]);
            File.WriteAllBytes(Source, contents[0]);
            Target = Path.Combine(ArchiveRoot, "2020", names[0]);
            FirstTarget = Path.Combine(ArchiveRoot, "2020", names[0]);
            SecondTarget = names.Length > 1 ? Path.Combine(ArchiveRoot, "2021", names[1]) : "";
            if (names.Length > 1) File.WriteAllBytes(Path.Combine(staged, names[1]), contents[1]);
            Staging = new(StagingRoot, [new(InputPath, staged, true, null)]);
            Inspection = new(names.Select((name, index) => new InspectedMediaItem(InputPath, name, "photo", null, [], index == 0 ? "2020" : "2021",
                Path.Combine(ArchiveRoot, index == 0 ? "2020" : "2021", name), DateTimeOffset.UtcNow, false)).ToArray(), [], [], DateTimeOffset.UtcNow);
        }

        public static TestBatch Create(string name, byte[] bytes) => new(TempRoot(), [name], [bytes]);
        public static TestBatch CreateTwo() => new(TempRoot(), ["first.jpg", "second.jpg"], [[7, 8, 9], [3, 4, 5]]);
        private static string TempRoot() { var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class FailingWriteStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, Math.Min(1, count));
            throw new IOException("injected partial archive copy");
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
