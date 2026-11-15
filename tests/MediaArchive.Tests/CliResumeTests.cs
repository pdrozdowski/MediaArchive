using System.Diagnostics;
using System.IO.Compression;
using MediaArchive.Core;

namespace MediaArchive.Tests;

public sealed class CliResumeTests
{
    [Fact]
    public async Task ResumeRecoversMultiInputStagingAndArchiveFailuresAcrossProcessesAndRepeatRuns()
    {
        using var temp = new TemporaryDirectory();
        var firstInput = Directory.CreateDirectory(Path.Combine(temp.Path, "first-input")).FullName;
        File.WriteAllBytes(Path.Combine(firstInput, "first-20200102.jpg"), [1, 2, 3]);
        var secondZip = Path.Combine(temp.Path, "second.zip");
        File.WriteAllText(secondZip, "not yet a zip");
        var stagingRoot = Path.Combine(temp.Path, "staging", "run-1");
        var archiveRoot = Path.Combine(temp.Path, "archive");

        var stagingFailure = await RunCli("archive", "--input", firstInput, "--input", secondZip,
            "--staging-parent", Path.Combine(temp.Path, "staging"), "--staging-name", "run-1", "--archive-root", archiveRoot);

        Assert.Equal(1, stagingFailure.ExitCode);
        Assert.Contains("Item: Pending", stagingFailure.Stdout);
        Assert.Contains("Item: Failed", stagingFailure.Stdout);
        Assert.Contains("Input: failed", stagingFailure.Stdout);
        Assert.Contains("Batch: incomplete", stagingFailure.Stdout);
        Assert.True(File.Exists(Path.Combine(stagingRoot, "input-0001", "first-20200102.jpg")));
        Assert.Equal("not yet a zip", File.ReadAllText(secondZip));

        File.Delete(secondZip);
        using (var zip = ZipFile.Open(secondZip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("second-20210203.jpg").Open());
            writer.Write("second-bytes");
        }

        var blockedTarget = Path.Combine(archiveRoot, "2021", "second-20210203.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(blockedTarget)!);
        File.WriteAllText(blockedTarget, "unowned collision");
        var resumeArgs = new[] { "archive", "--resume", stagingRoot, "--input", firstInput,
            "--input", secondZip, "--archive-root", archiveRoot };
        var archiveFailure = await RunCli(resumeArgs);

        Assert.Equal(1, archiveFailure.ExitCode);
        Assert.Contains("Item: Pending", archiveFailure.Stdout);
        Assert.Contains("Item: InProgress", archiveFailure.Stdout);
        Assert.Contains("Item: Verified", archiveFailure.Stdout);
        Assert.Contains("Item: Failed", archiveFailure.Stdout);
        Assert.Contains("Batch: incomplete", archiveFailure.Stdout);
        Assert.Contains("archive-copy-failed", archiveFailure.Stderr);
        Assert.Equal("unowned collision", File.ReadAllText(blockedTarget));
        Assert.Single(ArchiveCatalogStore.Read(archiveRoot).Items);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(archiveRoot, "2020", "first-20200102.jpg")));

        File.Delete(blockedTarget); // The fixture models a user correcting the occupied path.
        var resumed = await RunCli(resumeArgs);
        Assert.Equal(0, resumed.ExitCode);
        Assert.Contains("Item: Verified", resumed.Stdout);
        Assert.Contains("Batch: complete", resumed.Stdout);
        Assert.Equal(2, ArchiveCatalogStore.Read(archiveRoot).Items.Count);
        Assert.Equal(2, Directory.GetFiles(archiveRoot, "*.jpg", SearchOption.AllDirectories).Length);

        var repeated = await RunCli(resumeArgs);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains("Batch: complete", repeated.Stdout);
        Assert.Equal(2, ArchiveCatalogStore.Read(archiveRoot).Items.Count);
        Assert.Equal(2, Directory.GetFiles(archiveRoot, "*.jpg", SearchOption.AllDirectories).Length);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(firstInput, "first-20200102.jpg")));
    }

    [Theory]
    [InlineData("archive", "--resume", "staging", "--input", "input")]
    [InlineData("inspect", "--resume", "staging", "--input", "input", "--archive-root", "archive")]
    [InlineData("archive", "--resume", "staging", "--input", "input", "--archive-root", "archive", "--staging-parent", "parent")]
    public async Task InvalidResumeArgumentsReturnTwo(params string[] arguments)
    {
        var result = await RunCli(arguments);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Usage:", result.Stderr);
    }

    private static async Task<CliResult> RunCli(params string[] arguments)
    {
        var assembly = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MediaArchive.CLI/bin/Debug/net10.0/MediaArchive.CLI.dll"));
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(assembly);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start CLI process.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new(process.ExitCode, await stdout, await stderr);
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
