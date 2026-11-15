using System.Diagnostics;
using MediaArchive.Core;

namespace MediaArchive.Tests;

public sealed class ArchiveCatalogJournalTests
{
    [Fact]
    public void PerItemJournalKeepsSnapshotStableAndCompactsLargeBatchOnce()
    {
        using var temp = new TemporaryDirectory();
        const int count = 10_000;
        var started = Stopwatch.StartNew();
        var root = temp.Path;
        var prior = Entry("prior-input", "prior.jpg", "00");
        ArchiveCatalogStore.Save(root, [prior]);
        var snapshot = Path.Combine(root, ArchiveCatalogStore.FileName);
        var originalLength = new FileInfo(snapshot).Length;
        var journal = Path.Combine(root, ".mediaarchive-catalog-pending.jsonl");

        for (var index = 0; index < count; index++)
            ArchiveCatalogStore.AppendPending(root, Entry("takeout.zip", $"media/{index:D6}.jpg", index.ToString("x64")));

        Assert.Equal(originalLength, new FileInfo(snapshot).Length);
        Assert.True(new FileInfo(journal).Length > count);
        Assert.Equal(count + 1, ArchiveCatalogStore.Read(root).Items.Count);

        ArchiveCatalogStore.CompactPending(root);
        started.Stop();

        Assert.False(File.Exists(journal));
        Assert.Equal(count + 1, ArchiveCatalogStore.Read(root).Items.Count);
        Assert.Equal(1, ArchiveCatalogStore.Read(root).SchemaVersion);
        Console.WriteLine($"Catalog journal benchmark: {count:N0} associations, {started.Elapsed.TotalSeconds:F2}s, final snapshot {new FileInfo(snapshot).Length:N0} bytes.");
    }

    [Fact]
    public void InterruptedPendingPublishCanBeRetriedWithoutLosingThePriorCatalog()
    {
        using var temp = new TemporaryDirectory();
        var prior = Entry("prior-input", "prior.jpg", "00");
        var addition = Entry("takeout.zip", "media/photo.jpg", "01");
        ArchiveCatalogStore.Save(temp.Path, [prior]);

        Assert.Throws<IOException>(() => ArchiveCatalogStore.AppendPending(temp.Path, addition, () => throw new IOException("stop before publish")));
        Assert.Single(ArchiveCatalogStore.Read(temp.Path).Items);

        ArchiveCatalogStore.AppendPending(temp.Path, addition);
        Assert.Equal(2, ArchiveCatalogStore.Read(temp.Path).Items.Count);
        Assert.Equal("prior.jpg", ArchiveCatalogStore.Read(temp.Path).Items[0].FileName);

        ArchiveCatalogStore.CompactPending(temp.Path);

        var compacted = ArchiveCatalogStore.Read(temp.Path);
        Assert.Equal(2, compacted.Items.Count);
        Assert.Contains(compacted.Items, entry => entry.FileName == "photo.jpg");
    }

    [Fact]
    public void InterruptedAfterSnapshotPublishKeepsJournalReadableAndCompactionRetryable()
    {
        using var temp = new TemporaryDirectory();
        var prior = Entry("prior-input", "prior.jpg", "00");
        var addition = Entry("takeout.zip", "media/photo.jpg", "01");
        ArchiveCatalogStore.Save(temp.Path, [prior]);
        ArchiveCatalogStore.AppendPending(temp.Path, addition);

        Assert.Throws<IOException>(() => ArchiveCatalogStore.CompactPending(temp.Path, () => throw new IOException("stop after snapshot publish")));

        var recovered = ArchiveCatalogStore.Read(temp.Path);
        Assert.Equal(2, recovered.Items.Count);
        Assert.Single(recovered.Items, entry => entry.FileName == "photo.jpg");
        Assert.True(File.Exists(Path.Combine(temp.Path, ".mediaarchive-catalog-pending.jsonl")));

        ArchiveCatalogStore.CompactPending(temp.Path);

        Assert.False(File.Exists(Path.Combine(temp.Path, ".mediaarchive-catalog-pending.jsonl")));
        Assert.Equal(2, ArchiveCatalogStore.Read(temp.Path).Items.Count);
    }

    [Fact]
    public void PendingRecordConflictFailsClosedWithoutOverwritingEitherRecord()
    {
        using var temp = new TemporaryDirectory();
        var first = Entry("takeout.zip", "media/photo.jpg", "01");
        var conflict = Entry("takeout.zip", "media/./photo.jpg", "02");
        ArchiveCatalogStore.AppendPending(temp.Path, first);

        var journal = Path.Combine(temp.Path, ".mediaarchive-catalog-pending.jsonl");
        var originalBytes = File.ReadAllBytes(journal);

        ArchiveCatalogStore.AppendPending(temp.Path, conflict);

        Assert.Equal(originalBytes, File.ReadAllBytes(journal).Take(originalBytes.Length));
        Assert.Throws<InvalidDataException>(() => ArchiveCatalogStore.Read(temp.Path));
    }

    private static ArchiveCatalogEntry Entry(string input, string relative, string hash) =>
        new(input, relative, Path.GetFileName(relative), "photo", "2020", Path.Combine("archive", "2020", Path.GetFileName(relative)),
            null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, hash, new(null, null, null, null), []);

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
