using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PortingStudio.Services;

int passed = 0;
int failed = 0;
string root = Path.Combine(Path.GetTempPath(), "PortingStudioCancellationTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    string first = Path.Combine(root, "first.bin");
    string second = Path.Combine(root, "second.bin");
    File.WriteAllBytes(first, Enumerable.Range(0, 1024 * 1024).Select(i => (byte)i).ToArray());
    File.WriteAllBytes(second, new byte[] { 1, 2, 3, 4 });

    using (var cancellation = new CancellationTokenSource())
    {
        IEnumerable<string> CancelAfterFirstFile()
        {
            yield return first;
            cancellation.Cancel();
            yield return second;
        }

        bool observed = false;
        try
        {
            new SourceAssetDuplicateAnalyzer().Analyze(CancelAfterFirstFile(), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            observed = true;
        }
        Check("Duplicate audit observes cancellation between streamed source files", observed);
    }

    string ghgCandidatePath = Path.Combine(root, "candidate.ghg");
    string gscCandidatePath = Path.Combine(root, "candidate.gsc");
    File.WriteAllBytes(ghgCandidatePath, [0x10, 0x20, 0x30, 0x40]);
    File.WriteAllBytes(gscCandidatePath, [0x50, 0x60, 0x70, 0x80]);
    SourceAssetClassification ghgCandidate = new SourceAssetClassifier().Classify(ghgCandidatePath);
    SourceAssetClassification gscCandidate = new SourceAssetClassifier().Classify(gscCandidatePath);
    SourceAssetInventoryReport gameResourceInventory =
        new SourceAssetClassifier().ClassifyFiles([ghgCandidatePath, gscCandidatePath], root);
    SourceAssetDuplicateAuditReport gameResourceDuplicates =
        new SourceAssetDuplicateAnalyzer().Analyze([ghgCandidatePath, gscCandidatePath]);
    SourceAssetReadinessReport gameResourceReadiness =
        new SourceAssetReadinessReportBuilder().Build(
            gameResourceInventory, gameResourceDuplicates, inventoryRoot: root);
    Check("GHG and GSC extensions receive a dedicated unverified TT Games resource classification",
        ghgCandidate.Kind == SourceAssetKind.TtGamesGhGResourceCandidate &&
        gscCandidate.Kind == SourceAssetKind.TtGamesGhGResourceCandidate &&
        ghgCandidate.Evidence == SourceAssetEvidence.ExtensionCandidate &&
        gscCandidate.Evidence == SourceAssetEvidence.ExtensionCandidate);
    Check("GHG and GSC readiness directs the operator to inventory, candidate samples and NuRenderMesh research",
        gameResourceReadiness.Items.Count == 2 &&
        gameResourceReadiness.Items.All(item =>
            item.NextStep.Contains("GHG/GSC chunk inventory", StringComparison.Ordinal) &&
            item.NextStep.Contains("NuRenderMesh", StringComparison.Ordinal) &&
            item.NextStep.Contains("candidate HSEM samples", StringComparison.Ordinal)));

    string duplicateA = Path.Combine(root, "duplicate-a.bin");
    string duplicateB = Path.Combine(root, "duplicate-b.bin");
    File.WriteAllBytes(duplicateA, [9, 8, 7, 6]);
    File.WriteAllBytes(duplicateB, [9, 8, 7, 6]);
    SourceAssetInventoryReport rootInventory =
        new SourceAssetClassifier().ClassifyFiles([duplicateA, duplicateB], root);
    SourceAssetDuplicateAuditReport rootDuplicates =
        new SourceAssetDuplicateAnalyzer().Analyze([duplicateA, duplicateB]);
    SourceAssetReadinessReport rootReadiness = new SourceAssetReadinessReportBuilder().Build(
        rootInventory, rootDuplicates, inventoryRoot: root);
    Check("Root-aware readiness audit links duplicate hashes to the classified inventory",
        rootReadiness.DuplicateGroupCount == 1 && rootReadiness.FilesInDuplicateGroups == 2);
    Check("Readiness report exposes successful duplicate-hash file and byte coverage",
        rootReadiness.FilesHashedForDuplicates == 2 &&
        rootReadiness.DuplicateAuditBytesHashed == 8);

    SourceAssetDuplicateAuditReport outsideDuplicate = rootDuplicates with
    {
        DuplicateGroups = rootDuplicates.DuplicateGroups.Select(group => group with
        {
            Files = group.Files.Select((file, index) => index == 0
                ? file with { Path = Path.Combine(Path.GetTempPath(), "outside-inventory.bin") }
                : file).ToArray()
        }).ToArray()
    };
    bool outsideRejected = false;
    try
    {
        _ = new SourceAssetReadinessReportBuilder().Build(
            rootInventory, outsideDuplicate, inventoryRoot: root);
    }
    catch (InvalidDataException) { outsideRejected = true; }
    Check("Root-aware readiness audit rejects duplicate records outside the selected inventory",
        outsideRejected);

    SourceAssetDuplicateAuditReport missingDuplicate = rootDuplicates with
    {
        DuplicateGroups = rootDuplicates.DuplicateGroups.Select(group => group with
        {
            Files = group.Files.Select((file, index) => index == 0
                ? file with { Path = Path.Combine(root, "missing-after-hash.bin") }
                : file).ToArray()
        }).ToArray()
    };
    bool missingRejected = false;
    try
    {
        _ = new SourceAssetReadinessReportBuilder().Build(
            rootInventory, missingDuplicate, inventoryRoot: root);
    }
    catch (InvalidDataException) { missingRejected = true; }
    Check("Root-aware readiness audit rejects duplicate files removed after hashing",
        missingRejected);

    SourceAssetInventoryReport inventory = new SourceAssetClassifier().ClassifyFiles([first]);
    SourceAssetDuplicateAuditReport duplicates = new SourceAssetDuplicateAnalyzer().Analyze([first]);
    using (var cancellation = new CancellationTokenSource())
    {
        cancellation.Cancel();
        bool observed = false;
        try
        {
            new SourceAssetReadinessReportBuilder().Build(inventory, duplicates, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            observed = true;
        }
        Check("Readiness report builder observes a pre-cancelled token", observed);
    }

    using (var cancellation = new CancellationTokenSource())
    {
        cancellation.Cancel();
        bool observed = false;
        try
        {
            new Ps4PkgUnencryptedMetadataExtractor().Extract(
                Path.Combine(root, "not-present.pkg"),
                Path.Combine(root, "cancelled-output"),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            observed = true;
        }
        Check("PKG metadata extraction observes cancellation before opening its source", observed);
        Check("Pre-cancelled PKG extraction does not create an output directory",
            !Directory.Exists(Path.Combine(root, "cancelled-output")));
    }

    string pkgPath = Path.Combine(root, "large-plaintext-metadata.pkg");
    string outputPath = Path.Combine(root, "cancelled-pkg-output");
    CreatePkgFixture(pkgPath, 192 * 1024 * 1024);
    using (var cancellation = new CancellationTokenSource())
    {
        Task<Ps4PkgMetadataExtractionResult> extraction = Task.Run(() =>
            new Ps4PkgUnencryptedMetadataExtractor().Extract(pkgPath, outputPath, cancellation.Token));

        string parent = Path.GetDirectoryName(outputPath)!;
        string[] stagingDirectories = [];
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            stagingDirectories = Directory.GetDirectories(parent, ".PortingStudio-PkgMetadata-*");
            if (stagingDirectories.Length > 0)
                break;
            if (extraction.IsCompleted)
                break;
            await Task.Delay(5);
        }

        bool stagingObserved = stagingDirectories.Length > 0;
        string stagedPayload = stagingObserved
            ? Path.Combine(stagingDirectories[0], "param.sfo")
            : string.Empty;
        bool stagedPayloadStarted = false;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (stagingObserved && DateTime.UtcNow < deadline)
        {
            if (File.Exists(stagedPayload) && new FileInfo(stagedPayload).Length > 0)
            {
                stagedPayloadStarted = true;
                break;
            }
            if (extraction.IsCompleted)
                break;
            await Task.Delay(2);
        }
        if (stagedPayloadStarted)
            await Task.Delay(10);
        cancellation.Cancel();

        bool observedCancellation = false;
        try
        {
            await extraction;
        }
        catch (OperationCanceledException)
        {
            observedCancellation = true;
        }

        bool outputIsEmpty = Directory.Exists(outputPath) &&
            !Directory.EnumerateFileSystemEntries(outputPath).Any();
        bool stagingCleaned = !Directory.GetDirectories(parent, ".PortingStudio-PkgMetadata-*").Any();

        Check("PKG extraction cancellation interrupts staged plaintext payload copying",
            stagingObserved && stagedPayloadStarted && observedCancellation);
        Check("Cancelled PKG extraction publishes no partial metadata files", outputIsEmpty);
        Check("Cancelled PKG extraction removes its temporary staging directory", stagingCleaned);
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("UNEXPECTED TEST ERROR: " + ex);
    failed++;
}
finally
{
    try
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }
    catch
    {
        Console.Error.WriteLine("WARNING: test fixture cleanup failed: " + root);
    }
}

Console.WriteLine($"Source asset cancellation tests: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, bool condition)
{
    if (condition)
    {
        passed++;
        Console.WriteLine("PASS " + name);
    }
    else
    {
        failed++;
        Console.WriteLine("FAIL " + name);
    }
}

static void CreatePkgFixture(string path, int payloadSize)
{
    const int headerSize = 0x5A0;
    const int entrySize = 0x20;
    int entryTableOffset = headerSize;
    int payloadOffset = headerSize + entrySize;
    long packageSize = checked((long)payloadOffset + payloadSize);

    byte[] header = new byte[headerSize];
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x00), 0x7F434E54);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x0C), 1);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x10), 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x16), 1);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x18), checked((uint)entryTableOffset));
    BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(0x430), checked((ulong)packageSize));

    byte[] entry = new byte[entrySize];
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(0x00), 0x1000);
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(0x10), checked((uint)payloadOffset));
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(0x14), checked((uint)payloadSize));

    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    stream.Write(header);
    stream.Write(entry);
    stream.SetLength(packageSize);
}
