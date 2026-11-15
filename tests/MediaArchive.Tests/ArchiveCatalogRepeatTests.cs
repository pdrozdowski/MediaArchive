using System.Security.Cryptography;
using System.Text.Json;
using MediaArchive.Core;

namespace MediaArchive.Tests;

public sealed class ArchiveCatalogRepeatTests
{
    [Fact]
    public void RepeatedNormalizedSourceAssociationDoesNotAppendVersionOneCatalogEntry()
    {
        using var batch = TestBatch.Create();
        using var metadata = JsonDocument.Parse("{\"title\":\"photo.jpg\",\"album\":{\"name\":\"Family\",\"id\":7}}");
        var originalTime = DateTimeOffset.UtcNow.AddMinutes(-1);
        var first = Integrate(batch, batch.InputPath, "album/photo.jpg", metadata.RootElement.Clone(), originalTime);
        Assert.Empty(first.Diagnostics);
        var firstRecord = Assert.Single(first.Catalog.Items);

        using var reorderedMetadata = JsonDocument.Parse("{\"album\":{\"id\":7,\"name\":\"Family\"},\"title\":\"photo.jpg\"}");
        var repeated = Integrate(batch, batch.InputPath + Path.DirectorySeparatorChar, "./album/./photo.jpg", reorderedMetadata.RootElement.Clone(), DateTimeOffset.UtcNow);

        Assert.Empty(repeated.Diagnostics);
        var persisted = Assert.Single(ArchiveCatalogStore.Read(batch.ArchiveRoot).Items);
        Assert.Equal(firstRecord.PreparedAtUtc, persisted.PreparedAtUtc);
        Assert.Equal(firstRecord.OriginalMetadata!.Value.GetProperty("album").GetProperty("name").GetString(),
            persisted.OriginalMetadata!.Value.GetProperty("album").GetProperty("name").GetString());
        Assert.Equal(1, ArchiveCatalogStore.Read(batch.ArchiveRoot).SchemaVersion);
    }

    [Fact]
    public void SameSourceMetadataConflictIsReportedAndExistingV1RecordIsPreserved()
    {
        using var batch = TestBatch.Create();
        using var firstMetadata = JsonDocument.Parse("{\"album\":\"original\"}");
        var first = Integrate(batch, batch.InputPath, "album/photo.jpg", firstMetadata.RootElement.Clone(), DateTimeOffset.UtcNow);
        Assert.Empty(first.Diagnostics);
        var original = Assert.Single(ArchiveCatalogStore.Read(batch.ArchiveRoot).Items);

        using var changedMetadata = JsonDocument.Parse("{\"album\":\"changed\"}");
        var conflict = Integrate(batch, batch.InputPath, "album/photo.jpg", changedMetadata.RootElement.Clone(), DateTimeOffset.UtcNow);

        Assert.Contains(conflict.Diagnostics, diagnostic => diagnostic.Code == "catalog-write-failed" && diagnostic.Message.Contains("conflicts", StringComparison.OrdinalIgnoreCase));
        var persisted = Assert.Single(ArchiveCatalogStore.Read(batch.ArchiveRoot).Items);
        Assert.Equal(original.OriginalMetadata!.Value.GetProperty("album").GetString(), persisted.OriginalMetadata!.Value.GetProperty("album").GetString());
        Assert.Equal(original.Sha256, persisted.Sha256);
    }

    [Fact]
    public void ChangedContentForSameNormalizedSourceFailsWithoutReplacingExistingAssociation()
    {
        using var batch = TestBatch.Create();
        using var metadata = JsonDocument.Parse("{\"source\":\"takeout\"}");
        var first = Integrate(batch, batch.InputPath, "album/photo.jpg", metadata.RootElement.Clone(), DateTimeOffset.UtcNow);
        Assert.Empty(first.Diagnostics);
        var original = Assert.Single(ArchiveCatalogStore.Read(batch.ArchiveRoot).Items);

        File.WriteAllBytes(batch.Source, [9, 8, 7]);
        var conflict = Integrate(batch, batch.InputPath, "album/photo.jpg", metadata.RootElement.Clone(), DateTimeOffset.UtcNow);

        Assert.Contains(conflict.Diagnostics, diagnostic => diagnostic.Code == "catalog-write-failed" && diagnostic.Message.Contains("conflicts", StringComparison.OrdinalIgnoreCase));
        var persisted = Assert.Single(ArchiveCatalogStore.Read(batch.ArchiveRoot).Items);
        Assert.Equal(original.Sha256, persisted.Sha256);
        Assert.NotEqual(Hash([9, 8, 7]), persisted.Sha256);
    }

    [Fact]
    public void DifferentSourceIdentitiesWithSameBytesRetainSeparateMetadataRecords()
    {
        using var batch = TestBatch.Create();
        var otherInput = Path.Combine(batch.Root, "takeout-copy");
        var otherStage = Path.Combine(batch.StagingRoot, "input-0002");
        Directory.CreateDirectory(otherStage);
        var otherSource = Path.Combine(otherStage, "album", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(otherSource)!);
        File.WriteAllBytes(otherSource, batch.Bytes);
        using var firstMetadata = JsonDocument.Parse("{\"album\":\"A\"}");
        using var secondMetadata = JsonDocument.Parse("{\"album\":\"B\"}");

        var first = MakeRecord(batch.InputPath, "album/photo.jpg", batch.Target, batch.Bytes, firstMetadata.RootElement.Clone(), DateTimeOffset.UtcNow);
        var second = MakeRecord(otherInput, "album/photo.jpg", batch.Target, batch.Bytes, secondMetadata.RootElement.Clone(), DateTimeOffset.UtcNow);
        ArchiveCatalogStore.Save(batch.ArchiveRoot, [first]);
        ArchiveCatalogStore.Save(batch.ArchiveRoot, [second]);

        var records = ArchiveCatalogStore.Read(batch.ArchiveRoot).Items;
        Assert.Equal(2, records.Count);
        Assert.Equal(new[] { "A", "B" }, records.Select(record => record.OriginalMetadata!.Value.GetProperty("album").GetString()));
        Assert.All(records, record => Assert.Equal(first.Sha256, record.Sha256));
        Assert.All(records, record => Assert.Equal(batch.Target, record.ArchivePath));
    }

    [Fact]
    public void SameNameCollisionDoesNotReplaceEarlierArchiveContent()
    {
        using var batch = TestBatch.Create();
        var secondInput = Path.Combine(batch.Root, "takeout-second");
        var secondRoot = Path.Combine(batch.StagingRoot, "input-0002");
        Directory.CreateDirectory(secondRoot);
        var secondSource = Path.Combine(secondRoot, "album", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(secondSource)!);
        File.WriteAllBytes(secondSource, [9, 9, 9]);
        var firstItem = new InspectedMediaItem(batch.InputPath, "album/photo.jpg", "photo", null, [], "2020", batch.Target, DateTimeOffset.UtcNow, false);
        var secondItem = firstItem with { InputPath = secondInput };
        var staging = new BatchStagingResult(batch.StagingRoot, [
            new(batch.InputPath, batch.InputRoot, true, null),
            new(secondInput, secondRoot, true, null)]);
        var inspection = new BatchInspectionResult([firstItem, secondItem], [], [], DateTimeOffset.UtcNow);

        var result = new ArchiveCopier().Copy(staging, inspection, batch.ArchiveRoot);

        Assert.Single(result.VerifiedCopies);
        Assert.Single(result.Diagnostics);
        Assert.Equal(batch.Bytes, File.ReadAllBytes(batch.Target));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(secondSource));
    }

    private static CatalogIntegrationResult Integrate(TestBatch batch, string input, string relativePath, JsonElement? metadata, DateTimeOffset preparedAt)
    {
        var item = new InspectedMediaItem(input, relativePath, "photo", metadata, [], "2020", batch.Target, preparedAt, false);
        var inspection = new BatchInspectionResult([item], [], [], DateTimeOffset.UtcNow);
        var hash = Hash(File.ReadAllBytes(batch.Source));
        var copies = new ArchiveCopyResult([new(input, relativePath, batch.Target, hash)], []);
        var staging = new BatchStagingResult(batch.StagingRoot, [new(input, batch.InputRoot, true, null)]);
        return new ArchiveCatalogIntegrator(new MediaProbe(_ => "{}")).Integrate(staging, inspection, copies, batch.ArchiveRoot);
    }

    private static ArchiveCatalogEntry MakeRecord(string input, string relativePath, string archivePath, byte[] bytes, JsonElement? metadata, DateTimeOffset preparedAt)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        return new(input, normalized, Path.GetFileName(normalized), "photo", "2020", archivePath, metadata, preparedAt,
            DateTimeOffset.UtcNow, bytes.Length, Hash(bytes), new(null, null, null, null), []);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class TestBatch : IDisposable
    {
        private TestBatch(string root)
        {
            Root = root;
            InputPath = Path.Combine(root, "takeout.zip");
            StagingRoot = Path.Combine(root, "stage");
            InputRoot = Path.Combine(StagingRoot, "input-0001");
            Source = Path.Combine(InputRoot, "album", "photo.jpg");
            ArchiveRoot = Path.Combine(root, "archive");
            Target = Path.Combine(ArchiveRoot, "2020", "photo.jpg");
            Bytes = [1, 2, 3, 4];
            Directory.CreateDirectory(Path.GetDirectoryName(Source)!);
            File.WriteAllBytes(Source, Bytes);
            Directory.CreateDirectory(ArchiveRoot);
        }

        public string Root { get; }
        public string InputPath { get; }
        public string StagingRoot { get; }
        public string InputRoot { get; }
        public string Source { get; }
        public string ArchiveRoot { get; }
        public string Target { get; }
        public byte[] Bytes { get; }

        public static TestBatch Create() => new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
