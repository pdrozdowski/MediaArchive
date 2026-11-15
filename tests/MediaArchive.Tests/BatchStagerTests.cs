using System.IO.Compression;
using MediaArchive.Core;

namespace MediaArchive.Tests;

public sealed class BatchStagerTests
{
    [Fact]
    public void StagesZipAndFolderIntoSeparateRootsAndPreservesHierarchyAndSources()
    {
        using var temp = new TemporaryDirectory();
        var sourceFolder = Directory.CreateDirectory(Path.Combine(temp.Path, "folder")).FullName;
        Directory.CreateDirectory(Path.Combine(sourceFolder, "nested"));
        File.WriteAllText(Path.Combine(sourceFolder, "nested", "photo.jpg"), "folder bytes");
        var zip = Path.Combine(temp.Path, "part.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("Takeout/Photos/video.mp4");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("zip bytes");
        }
        var originalZip = File.ReadAllBytes(zip);

        var result = new BatchStager().Stage([zip, sourceFolder], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.True(result.IsComplete);
        Assert.Equal(2, result.Inputs.Count);
        Assert.Equal("zip bytes", File.ReadAllText(Path.Combine(result.Inputs[0].StagedRoot, "Takeout", "Photos", "video.mp4")));
        Assert.Equal("folder bytes", File.ReadAllText(Path.Combine(result.Inputs[1].StagedRoot, "nested", "photo.jpg")));
        Assert.Equal(originalZip, File.ReadAllBytes(zip));
        Assert.Equal("folder bytes", File.ReadAllText(Path.Combine(sourceFolder, "nested", "photo.jpg")));
        Assert.NotEqual(result.Inputs[0].StagedRoot, result.Inputs[1].StagedRoot);
    }

    [Fact]
    public void UnsafeZipTraversalReturnsIncompleteAndLeavesSourceUntouched()
    {
        using var temp = new TemporaryDirectory();
        var zip = Path.Combine(temp.Path, "unsafe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("../escape.txt").Open());
            writer.Write("unsafe");
        }
        var original = File.ReadAllBytes(zip);

        var result = new BatchStager().Stage([zip], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.False(result.Inputs[0].Succeeded);
        Assert.Contains("Unsafe ZIP path", result.Inputs[0].Error);
        Assert.False(File.Exists(Path.Combine(temp.Path, "escape.txt")));
        Assert.Equal(original, File.ReadAllBytes(zip));
    }

    [Fact]
    public void OverlappingSourceAndArchiveReturnsDiagnosticWithoutCreatingStaging()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var parent = Path.Combine(temp.Path, "stage-parent");

        var result = new BatchStager().Stage([source], parent, source, "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("overlap", result.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(parent));
    }

    [Fact]
    public void ExistingStagingDirectoryReturnsDiagnosticAndIsNotOverwritten()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var parent = Directory.CreateDirectory(Path.Combine(temp.Path, "stage-parent")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(parent, "run-1")).FullName;
        File.WriteAllText(Path.Combine(staging, "keep.txt"), "keep");

        var result = new BatchStager().Stage([source], parent, Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("already exists", result.Inputs[0].Error);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(staging, "keep.txt")));
    }

    [Fact]
    public void MalformedZipReturnsIncompleteAndKeepsOriginalBytes()
    {
        using var temp = new TemporaryDirectory();
        var zip = Path.Combine(temp.Path, "broken.zip");
        File.WriteAllText(zip, "not a zip");
        var original = File.ReadAllBytes(zip);

        var result = new BatchStager().Stage([zip], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.False(result.Inputs[0].Succeeded);
        Assert.Equal(original, File.ReadAllBytes(zip));
    }

    [Fact]
    public void RejectsDuplicateZipDestination()
    {
        using var temp = new TemporaryDirectory();
        var zip = Path.Combine(temp.Path, "duplicate.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var contents in new[] { "one", "two" })
            {
                using var writer = new StreamWriter(archive.CreateEntry("same.txt").Open());
                writer.Write(contents);
            }
        }
        var original = File.ReadAllBytes(zip);

        var result = new BatchStager().Stage([zip], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("Duplicate ZIP destination", result.Inputs[0].Error);
        Assert.Equal(original, File.ReadAllBytes(zip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsZipFileDirectoryHierarchyCollision(bool fileFirst)
    {
        using var temp = new TemporaryDirectory();
        var zip = Path.Combine(temp.Path, "collision.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var names = fileFirst ? new[] { "node", "node/child.txt" } : new[] { "node/child.txt", "node" };
            foreach (var name in names)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write("x");
            }
        }

        var result = new BatchStager().Stage([zip], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("collision", result.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsUnixSymlinkFlagInZip()
    {
        using var temp = new TemporaryDirectory();
        var zip = Path.Combine(temp.Path, "link.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var link = archive.CreateEntry("link.txt");
            link.ExternalAttributes = unchecked((int)0xA1FF0000); // Unix S_IFLNK plus mode bits
            using var writer = new StreamWriter(link.Open());
            writer.Write("target");
        }

        var result = new BatchStager().Stage([zip], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("link rejected", result.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsOverlappingSourceRootsBeforeCreatingStaging()
    {
        using var temp = new TemporaryDirectory();
        var parent = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(parent, "child")).FullName;
        var stageParent = Path.Combine(temp.Path, "stage-parent");

        var result = new BatchStager().Stage([parent, child], stageParent, Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("overlap", result.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(stageParent));
    }

    [Fact]
    public void RejectsStagingParentSymlinkAliasingSourceBeforeCreatingAnyOutput()
    {
        using var temp = new TemporaryDirectory();
        var real = Directory.CreateDirectory(Path.Combine(temp.Path, "real")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(real, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "keep.txt"), "source bytes");
        var alias = Path.Combine(temp.Path, "alias");
        try { Directory.CreateSymbolicLink(alias, real); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            throw Xunit.Sdk.SkipException.ForSkip($"Directory symlinks are unavailable: {ex.Message}");
        }

        var result = new BatchStager().Stage([source], alias, Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.Contains("reparse point", result.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(real, "run-1")));
        Assert.Equal("source bytes", File.ReadAllText(Path.Combine(source, "keep.txt")));
    }

    [Fact]
    public void InjectedFileWriteFailureMarksInputIncompleteAndPreservesSource()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var sourceFile = Path.Combine(source, "photo.jpg");
        File.WriteAllText(sourceFile, "original bytes");
        var stager = new BatchStager((_, _) => throw new IOException("injected write failure"));

        var result = stager.Stage([source], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run-1");

        Assert.False(result.IsComplete);
        Assert.False(result.Inputs[0].Succeeded);
        Assert.Contains("injected write failure", result.Inputs[0].Error);
        Assert.Equal("original bytes", File.ReadAllText(sourceFile));
        Assert.False(File.Exists(Path.Combine(result.Inputs[0].StagedRoot, "photo.jpg")));
    }

    [Fact]
    public void RecoversEmptyPreManifestRootAndPublishesManifestBeforeStagedFiles()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var failed = new BatchStager(null, _ => throw new IOException("stop before manifest"), null)
            .Stage([source], parent, Path.Combine(temp.Path, "archive"), "run");

        Assert.False(failed.IsComplete);
        var staging = Path.Combine(parent, "run");
        Assert.True(Directory.Exists(staging));
        Assert.Empty(Directory.EnumerateFileSystemEntries(staging));

        var resumed = new BatchStager().Stage([source], parent, Path.Combine(temp.Path, "archive"), "run");

        Assert.True(resumed.IsComplete);
        Assert.True(File.Exists(Path.Combine(staging, BatchStager.ManifestFileName)));
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));
    }

    [Fact]
    public void ResumeRecoversTargetPublishedBeforeCompletionWasRecorded()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var failed = new BatchStager(null, null, _ => throw new IOException("stop after target publish"))
            .Stage([source], parent, archive, "run");
        Assert.False(failed.IsComplete);

        var resumed = new BatchStager().Resume([source], Path.Combine(parent, "run"), archive);

        Assert.True(resumed.IsComplete);
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(parent, "run", "input-0001", "photo.jpg")));
    }

    [Fact]
    public void ResumeReplaysIntentJournalWhenStoppedBeforeStagedTargetWrite()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var staging = Path.Combine(parent, "run");
        var archive = Path.Combine(temp.Path, "archive");
        var interruptedStager = new BatchStager((_, _) => throw new OperationCanceledException(), null, null);

        Assert.Throws<OperationCanceledException>(() => interruptedStager.Stage([source], parent, archive, "run"));
        var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(staging, BatchStager.ManifestFileName)));
        Assert.Empty(manifest.RootElement.GetProperty("Inputs")[0].GetProperty("Files").EnumerateArray());
        Assert.True(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
        Assert.False(File.Exists(Path.Combine(staging, "input-0001", "photo.jpg")));

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.True(resumed.IsComplete);
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));
        Assert.False(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
    }

    [Fact]
    public void ResumeTruncatesOnlyIncompleteTrailingStagingJournalBytes()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var staging = Path.Combine(parent, "run");
        var archive = Path.Combine(temp.Path, "archive");
        Assert.Throws<OperationCanceledException>(() => new BatchStager((_, _) => throw new OperationCanceledException(), null, null)
            .Stage([source], parent, archive, "run"));
        var journal = Path.Combine(staging, ".mediaarchive-batch-pending.jsonl");
        using (var stream = new FileStream(journal, FileMode.Append, FileAccess.Write)) stream.Write("{incomplete"u8);

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.True(resumed.IsComplete);
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void ResumeReplaysIntentJournalWhenStoppedAfterTargetPublish()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var staging = Path.Combine(parent, "run");
        var archive = Path.Combine(temp.Path, "archive");
        var interruptedStager = new BatchStager(null, null, _ => throw new OperationCanceledException());

        Assert.Throws<OperationCanceledException>(() => interruptedStager.Stage([source], parent, archive, "run"));
        Assert.True(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.True(resumed.IsComplete);
        Assert.False(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));
    }

    [Fact]
    public void ResumeIgnoresOldJournalWhenStoppedAfterSnapshotPublishBeforeCleanup()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var staging = Path.Combine(parent, "run");
        var archive = Path.Combine(temp.Path, "archive");
        var interruptedStager = new BatchStager(null, null, null, () => throw new OperationCanceledException());

        Assert.Throws<OperationCanceledException>(() => interruptedStager.Stage([source], parent, archive, "run"));
        Assert.True(File.Exists(Path.Combine(staging, BatchStager.ManifestFileName)));
        Assert.True(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
        using (var snapshot = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(staging, BatchStager.ManifestFileName))))
            Assert.Equal(3, snapshot.RootElement.GetProperty("JournalSequence").GetInt64());

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.True(resumed.IsComplete);
        Assert.False(File.Exists(Path.Combine(staging, ".mediaarchive-batch-pending.jsonl")));
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(staging, "input-0001", "photo.jpg")));
    }

    [Fact]
    public void StagingTenThousandFilesCompactsOnceAndReportsElapsedMeasurement()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        const int count = 10_000;
        for (var i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(source, $"{i:D5}.jpg"), [1]);
        var timer = System.Diagnostics.Stopwatch.StartNew();

        var result = new BatchStager().Stage([source], Path.Combine(temp.Path, "stage-parent"), Path.Combine(temp.Path, "archive"), "run");

        timer.Stop();
        Assert.True(result.IsComplete, string.Join(" | ", result.Inputs.Select(input => input.Error)));
        Assert.Equal(count, Directory.EnumerateFiles(Path.Combine(result.StagingRoot, "input-0001"), "*", SearchOption.AllDirectories).Count());
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(result.StagingRoot, BatchStager.ManifestFileName)));
        Assert.Equal(count, manifest.RootElement.GetProperty("Inputs")[0].GetProperty("Files").GetArrayLength());
        Assert.False(File.Exists(Path.Combine(result.StagingRoot, ".mediaarchive-batch-pending.jsonl")));
        Console.WriteLine($"Staged {count:N0} one-byte files in {timer.Elapsed.TotalSeconds:F2}s; compacted one {new FileInfo(Path.Combine(result.StagingRoot, BatchStager.ManifestFileName)).Length:N0}-byte snapshot.");
    }

    [Fact]
    public void ResumeRetriesManifestOwnedIntentWhenInterruptedBeforeTargetPublication()
    {
        using var temp = new TemporaryDirectory();
        var first = Directory.CreateDirectory(Path.Combine(temp.Path, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(temp.Path, "second")).FullName;
        File.WriteAllText(Path.Combine(first, "done.jpg"), "completed");
        File.WriteAllText(Path.Combine(second, "pending.jpg"), "pending");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var fail = true;
        var interrupted = new BatchStager((_, target) =>
        {
            if (fail && target.EndsWith("pending.jpg", StringComparison.Ordinal)) throw new IOException("stop before publication");
        }).Stage([first, second], parent, archive, "run");
        Assert.False(interrupted.IsComplete);
        Assert.True(interrupted.Inputs[0].Succeeded);
        Assert.False(interrupted.Inputs[1].Succeeded);
        fail = false;

        var resumed = new BatchStager().Resume([first, second], Path.Combine(parent, "run"), archive);

        Assert.True(resumed.IsComplete);
        Assert.Equal("completed", File.ReadAllText(Path.Combine(parent, "run", "input-0001", "done.jpg")));
        Assert.Equal("pending", File.ReadAllText(Path.Combine(parent, "run", "input-0002", "pending.jpg")));
    }

    [Fact]
    public void ResumeRejectsMatchingUnownedTargetAndPreservesIt()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var result = new BatchStager().Stage([source], parent, archive, "run");
        Assert.True(result.IsComplete);
        var staging = Path.Combine(parent, "run");
        var target = Path.Combine(staging, "input-0001", "photo.jpg");
        var manifest = Path.Combine(staging, BatchStager.ManifestFileName);
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!;
        document["Inputs"]![0]!["Files"] = new System.Text.Json.Nodes.JsonArray();
        File.WriteAllText(manifest, document.ToJsonString());

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.False(resumed.IsComplete);
        Assert.Contains("collision", resumed.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("bytes", File.ReadAllText(target));
    }

    [Fact]
    public void ResumeAllowsCorrectedIncompleteZipInputAndRetainsCompletedInputs()
    {
        using var temp = new TemporaryDirectory();
        var first = Directory.CreateDirectory(Path.Combine(temp.Path, "first")).FullName;
        File.WriteAllText(Path.Combine(first, "done.jpg"), "completed");
        var zip = Path.Combine(temp.Path, "bad.zip");
        File.WriteAllText(zip, "not zip");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var firstRun = new BatchStager().Stage([first, zip], parent, archive, "run");
        Assert.False(firstRun.IsComplete);
        Assert.True(firstRun.Inputs[0].Succeeded);
        File.Delete(zip);
        using (var created = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(created.CreateEntry("corrected.jpg").Open());
            writer.Write("corrected");
        }

        var resumed = new BatchStager().Resume([first, zip], Path.Combine(parent, "run"), archive);

        Assert.True(resumed.IsComplete);
        Assert.Equal("completed", File.ReadAllText(Path.Combine(parent, "run", "input-0001", "done.jpg")));
        Assert.Equal("corrected", File.ReadAllText(Path.Combine(parent, "run", "input-0002", "corrected.jpg")));
    }

    [Fact]
    public void ResumeRejectsChangedCompletedSourceAndMalformedManifest()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var file = Path.Combine(source, "photo.jpg");
        File.WriteAllText(file, "original");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var staged = new BatchStager().Stage([source], parent, archive, "run");
        Assert.True(staged.IsComplete);
        File.WriteAllText(file, "changed");

        var changed = new BatchStager().Resume([source], Path.Combine(parent, "run"), archive);
        Assert.False(changed.IsComplete);
        Assert.Contains("changed", changed.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("original", File.ReadAllText(Path.Combine(parent, "run", "input-0001", "photo.jpg")));

        File.WriteAllText(Path.Combine(parent, "run", BatchStager.ManifestFileName), "{");
        var malformed = new BatchStager().Resume([source], Path.Combine(parent, "run"), archive);
        Assert.False(malformed.IsComplete);
        Assert.Contains("manifest is malformed", malformed.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResumePreflightsAllCompletedFilesBeforePublishingNewFolderFiles()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        var completedSource = Path.Combine(source, "z-completed.jpg");
        File.WriteAllText(completedSource, "original");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var first = new BatchStager().Stage([source], parent, archive, "run");
        Assert.True(first.IsComplete);

        File.WriteAllText(Path.Combine(source, "a-new.jpg"), "new file");
        File.WriteAllText(completedSource, "changed completed file");
        var resumed = new BatchStager().Resume([source], Path.Combine(parent, "run"), archive);

        Assert.False(resumed.IsComplete);
        Assert.Contains("completed input changed", resumed.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(parent, "run", "input-0001", "a-new.jpg")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(parent, "run", "input-0001", "z-completed.jpg")));
    }

    [Fact]
    public void ResumeRejectsVerifiedStagedFileReparsePointBeforeHashing()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var first = new BatchStager().Stage([source], parent, archive, "run");
        Assert.True(first.IsComplete);

        var staging = Path.Combine(parent, "run");
        var target = Path.Combine(staging, "input-0001", "photo.jpg");
        var separateFile = Path.Combine(temp.Path, "keep.bin");
        File.WriteAllText(separateFile, "do not follow");
        File.Delete(target);
        try { File.CreateSymbolicLink(target, separateFile); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            throw Xunit.Sdk.SkipException.ForSkip($"File symlinks are unavailable: {ex.Message}");
        }

        var resumed = new BatchStager().Resume([source], staging, archive);

        Assert.False(resumed.IsComplete);
        Assert.Contains("reparse point", resumed.Inputs[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(target));
        Assert.Equal("do not follow", File.ReadAllText(separateFile));
    }

    [Fact]
    public void ResumeRejectsChangedArchiveConfigurationAndNonemptyRootWithoutManifest()
    {
        using var temp = new TemporaryDirectory();
        var source = Directory.CreateDirectory(Path.Combine(temp.Path, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "photo.jpg"), "bytes");
        var parent = Path.Combine(temp.Path, "stage-parent");
        var archive = Path.Combine(temp.Path, "archive");
        var staged = new BatchStager().Stage([source], parent, archive, "run");
        Assert.True(staged.IsComplete);
        var mismatch = new BatchStager().Resume([source], Path.Combine(parent, "run"), Path.Combine(temp.Path, "different-archive"));
        Assert.False(mismatch.IsComplete);
        Assert.Contains("Archive root", mismatch.Inputs[0].Error);

        var unmanifested = Path.Combine(parent, "unmanifested");
        Directory.CreateDirectory(unmanifested);
        File.WriteAllText(Path.Combine(unmanifested, "keep.txt"), "keep");
        var rejected = new BatchStager().Stage([source], parent, archive, "unmanifested");
        Assert.False(rejected.IsComplete);
        Assert.Contains("no valid manifest", rejected.Inputs[0].Error);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(unmanifested, "keep.txt")));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
