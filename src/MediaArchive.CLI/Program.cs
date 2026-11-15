using MediaArchive.Core;

return InspectionCommand.Run(args);

internal static class InspectionCommand
{
    private const string Usage = "Usage: MediaArchive.CLI <inspect|archive> --input <zip-or-folder> [--input <zip-or-folder> ...] --staging-parent <path> --staging-name <name> --archive-root <path>\n       MediaArchive.CLI archive --resume <existing-staging-root> --input <zip-or-folder> [--input <zip-or-folder> ...] --archive-root <path>\n       MediaArchive.CLI browse --archive-root <path>";

    public static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args.Length == 3 && args[0] == "browse" && args[1] == "--archive-root")
        {
            try
            {
                var catalog = ArchiveCatalogStore.Read(args[2]);
                foreach (var item in catalog.Items)
                    Console.WriteLine($"Item: {item.MediaType} | input={item.InputPath} | source={item.RelativePath} | year={item.Year} | archive={item.ArchivePath} | file={item.FileName} | sha256={item.Sha256} | width={item.Attributes.Width?.ToString() ?? "Unknown"} | height={item.Attributes.Height?.ToString() ?? "Unknown"} | duration={item.Attributes.DurationSeconds?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Unknown"} | fps={item.Attributes.FramesPerSecond?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Unknown"} | unknown={string.Join(",", item.Unknowns)} | metadata={item.OriginalMetadata?.GetRawText() ?? "Unknown"}");
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine($"Catalog: failed | {ex.Message}");
                return 1;
            }
        }

        if (!TryParse(args, out var request, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var stager = new BatchStager();
        var staging = request.ResumeRoot is null
            ? stager.Stage(request.Inputs, request.StagingParent!, request.ArchiveRoot, request.StagingName!)
            : stager.Resume(request.Inputs, request.ResumeRoot, request.ArchiveRoot);
        var inspection = new BatchInspector().Inspect(staging, request.ArchiveRoot);
        if (request.Command == "archive")
        {
            Console.WriteLine($"Staging root: {staging.StagingRoot}");
            if (!staging.IsComplete)
            {
                PrintPendingAndStagingFailures(staging, inspection);
                Console.WriteLine("Batch: incomplete");
                return 1;
            }

            foreach (var item in inspection.Items)
                Console.WriteLine($"Item: Pending | input={item.InputPath} | source={item.RelativePath}");
            foreach (var item in inspection.Items)
                Console.WriteLine($"Item: InProgress | input={item.InputPath} | source={item.RelativePath}");

            var result = new ArchiveCopier().Copy(staging, inspection, request.ArchiveRoot);
            foreach (var copy in result.VerifiedCopies) Console.WriteLine($"Verified: {copy.ArchivePath} | sha256={copy.Sha256}");
            foreach (var diagnostic in result.Diagnostics)
                Console.Error.WriteLine($"Diagnostic: {diagnostic.Code} | input={diagnostic.InputPath ?? "Unknown"} | path={diagnostic.RelativePath ?? "Unknown"} | {diagnostic.Message}");
            var catalog = new ArchiveCatalogIntegrator().Integrate(staging, inspection, result, request.ArchiveRoot);
            foreach (var diagnostic in catalog.Diagnostics)
                Console.Error.WriteLine($"Diagnostic: {diagnostic.Code} | input={diagnostic.InputPath ?? "Unknown"} | path={diagnostic.RelativePath ?? "Unknown"} | {diagnostic.Message}");
            foreach (var warning in catalog.Warnings)
                Console.Error.WriteLine($"Warning: {warning.Code} | input={warning.InputPath ?? "Unknown"} | path={warning.RelativePath ?? "Unknown"} | {warning.Message}");
            Console.WriteLine($"Catalog: {Path.Combine(request.ArchiveRoot, ArchiveCatalogStore.FileName)} | items={catalog.Catalog.Items.Count}");

            var success = true;
            foreach (var item in inspection.Items)
            {
                var archiveFailure = result.Diagnostics.FirstOrDefault(diagnostic => SameItem(diagnostic.InputPath, diagnostic.RelativePath, item.InputPath, item.RelativePath));
                var catalogFailure = catalog.Diagnostics.FirstOrDefault(diagnostic => SameItem(diagnostic.InputPath, diagnostic.RelativePath, item.InputPath, item.RelativePath));
                var copy = result.VerifiedCopies.FirstOrDefault(candidate => SameItem(candidate.InputPath, candidate.RelativePath, item.InputPath, item.RelativePath));
                var status = archiveFailure is not null || catalogFailure is not null || copy is null ? "Failed" : "Verified";
                if (status != "Verified") success = false;
                var detail = archiveFailure?.Message ?? catalogFailure?.Message;
                Console.WriteLine($"Item: {status} | input={item.InputPath} | source={item.RelativePath}{(detail is null ? "" : $" | {detail}")}");
            }
            var complete = success && result.Succeeded && catalog.Diagnostics.Count == 0;
            Console.WriteLine($"Batch: {(complete ? "complete" : "incomplete")}");
            return complete ? 0 : 1;
        }
        Console.WriteLine($"Batch: {(staging.IsComplete ? "complete" : "incomplete")}");
        Console.WriteLine($"Staging root: {staging.StagingRoot}");
        foreach (var input in staging.Inputs)
            Console.WriteLine($"Input: {(input.Succeeded ? "staged" : "failed")} | {input.InputPath} | {input.StagedRoot}");

        foreach (var item in inspection.Items)
        {
            var sidecar = item.Sidecar is { } json ? json.GetRawText() : "Unknown";
            var unknowns = item.Unknowns.Count == 0 ? "none" : string.Join(",", item.Unknowns);
            Console.WriteLine($"Item: {item.MediaKind} | input={item.InputPath} | source={item.RelativePath} | year={item.Year} | unknown={unknowns} | archive={item.IntendedArchivePath} | preparedUtc={item.PreparedAtUtc:O} | collision={item.IntendedPathCollision} | metadata={sidecar}");
        }

        foreach (var file in inspection.UnrecognizedFiles)
            Console.WriteLine($"Unrecognized: {file}");

        foreach (var diagnostic in inspection.Diagnostics)
            Console.Error.WriteLine($"Diagnostic: {diagnostic.Code} | input={diagnostic.InputPath ?? "Unknown"} | path={diagnostic.RelativePath ?? "Unknown"} | {diagnostic.Message}");

        return staging.IsComplete ? 0 : 1;
    }

    private static void PrintPendingAndStagingFailures(BatchStagingResult staging, BatchInspectionResult inspection)
    {
        foreach (var input in staging.Inputs)
            Console.WriteLine($"Input: {(input.Succeeded ? "staged" : "failed")} | {input.InputPath} | {input.StagedRoot}");
        foreach (var item in inspection.Items)
            Console.WriteLine($"Item: Pending | input={item.InputPath} | source={item.RelativePath}");
        foreach (var input in staging.Inputs.Where(input => !input.Succeeded))
            Console.WriteLine($"Item: Failed | input={input.InputPath} | source=Unknown | {input.Error}");
        foreach (var diagnostic in inspection.Diagnostics)
            Console.Error.WriteLine($"Diagnostic: {diagnostic.Code} | input={diagnostic.InputPath ?? "Unknown"} | path={diagnostic.RelativePath ?? "Unknown"} | {diagnostic.Message}");
    }

    private static bool TryParse(string[] args, out ArchiveRequest request, out string error)
    {
        request = new("", [], null, null, null, "");
        if (args.Length == 0 || args[0] is not ("inspect" or "archive"))
        {
            error = "Expected 'inspect' or 'archive'.";
            return false;
        }
        var command = args[0];
        var inputs = new List<string>();
        string? stagingParent = null;
        string? stagingName = null;
        string? resumeRoot = null;
        string? archiveRoot = null;

        for (var index = 1; index < args.Length; index++)
        {
            var option = args[index];
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Option '{option}' requires a value.";
                return false;
            }

            var value = args[++index];
            switch (option)
            {
                case "--input": inputs.Add(value); break;
                case "--staging-parent": if (stagingParent is not null) return Duplicate(option, out error); stagingParent = value; break;
                case "--staging-name": if (stagingName is not null) return Duplicate(option, out error); stagingName = value; break;
                case "--resume": if (resumeRoot is not null) return Duplicate(option, out error); resumeRoot = value; break;
                case "--archive-root": if (archiveRoot is not null) return Duplicate(option, out error); archiveRoot = value; break;
                default: error = $"Unknown option '{option}'."; return false;
            }
        }

        if (inputs.Count == 0 || string.IsNullOrWhiteSpace(archiveRoot))
        {
            error = "At least one --input and --archive-root are required.";
            return false;
        }

        if (resumeRoot is not null)
        {
            if (command != "archive" || stagingParent is not null || stagingName is not null)
            {
                error = "--resume is supported only by archive and cannot be combined with --staging-parent or --staging-name.";
                return false;
            }
            request = new(command, inputs, null, null, resumeRoot, archiveRoot);
            error = "";
            return true;
        }

        if (string.IsNullOrWhiteSpace(stagingParent) || string.IsNullOrWhiteSpace(stagingName))
        {
            error = "--staging-parent and --staging-name are required for a new batch.";
            return false;
        }
        request = new(command, inputs, stagingParent, stagingName, null, archiveRoot);
        error = "";
        return true;
    }

    private static bool SameItem(string? leftInput, string? leftRelative, string rightInput, string rightRelative)
    {
        if (leftInput is null || leftRelative is null) return false;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        try
        {
            var inputMatches = comparer.Equals(Path.GetFullPath(leftInput), Path.GetFullPath(rightInput));
            var leftPath = leftRelative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            var rightPath = rightRelative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            return inputMatches && comparer.Equals(leftPath, rightPath);
        }
        catch (ArgumentException) { return false; }
    }

    private sealed record ArchiveRequest(string Command, List<string> Inputs, string? StagingParent, string? StagingName, string? ResumeRoot, string ArchiveRoot);

    private static bool Duplicate(string option, out string error)
    {
        error = $"Option '{option}' may be supplied only once.";
        return false;
    }
}

