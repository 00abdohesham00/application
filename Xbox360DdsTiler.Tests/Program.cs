using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortingStudio.Services;

int passed = 0;
int failed = 0;
void Check(string name, bool condition)
{
    if (condition) passed++; else failed++;
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name}");
}

byte[] MakeDds(string fourCc, int width, int height, int bytesPerBlock, int mipCount = 1,
    uint dxgiFormat = 0, uint arraySize = 1, uint miscFlag = 0, uint caps2 = 0,
    uint resourceDimension = 3)
{
    int offset = fourCc == "DX10" ? 148 : 128;
    int blocksWide = Math.Max(1, (width + 3) / 4);
    int blocksHigh = Math.Max(1, (height + 3) / 4);
    var bytes = new byte[checked(offset + blocksWide * blocksHigh * bytesPerBlock)];
    void Put(int position, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(position, 4), value);

    "DDS "u8.CopyTo(bytes);
    Put(4, 124); Put(8, 0x0002100Fu); Put(12, (uint)height); Put(16, (uint)width);
    Put(28, (uint)mipCount); Put(76, 32); Put(80, 4);
    Encoding.ASCII.GetBytes(fourCc).CopyTo(bytes, 84);
    Put(112, caps2);
    if (fourCc == "DX10")
    {
        Put(128, dxgiFormat); Put(132, resourceDimension); Put(136, miscFlag); Put(140, arraySize);
    }
    new Random(width * 31 + height * 17 + bytesPerBlock).NextBytes(bytes.AsSpan(offset));
    return bytes;
}

byte[] MakeDdsChain(string fourCc, int width, int height, int bytesPerBlock, int mipCount,
    uint dxgiFormat = 0)
{
    byte[] baseLevel = MakeDds(fourCc, width, height, bytesPerBlock, mipCount: 1, dxgiFormat: dxgiFormat);
    int dataOffset = fourCc == "DX10" ? 148 : 128;
    long total = baseLevel.Length;
    int mipWidth = width, mipHeight = height;
    for (int level = 1; level < mipCount; level++)
    {
        mipWidth = Math.Max(1, mipWidth / 2);
        mipHeight = Math.Max(1, mipHeight / 2);
        total = checked(total + (long)Math.Max(1, (mipWidth + 3) / 4) *
            Math.Max(1, (mipHeight + 3) / 4) * bytesPerBlock);
    }
    var result = new byte[checked((int)total)];
    baseLevel.AsSpan(0, dataOffset).CopyTo(result);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(28, 4), (uint)mipCount);
    baseLevel.AsSpan(dataOffset).CopyTo(result.AsSpan(dataOffset));
    new Random(width * 19 + height * 23 + mipCount).NextBytes(result.AsSpan(baseLevel.Length));
    return result;
}

bool Rejects(byte[] input)
{
    try { Xbox360DdsBaseLevelTiler.ConvertDdsBaseLevel(input); return false; }
    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentOutOfRangeException)
    { return true; }
}

foreach (var (fourCc, blockBytes) in new[] {
    ("DXT1", 8), ("DXT3", 16), ("DXT5", 16), ("ATI2", 16), ("BC5U", 16)
})
foreach (var (width, height) in new[] {
    (1, 1), (4, 4), (132, 68), (256, 256), (640, 360), (1024, 32), (32, 1024)
})
{
    byte[] input = MakeDds(fourCc, width, height, blockBytes, mipCount: 5);
    var tiled = Xbox360DdsBaseLevelTiler.ConvertDdsBaseLevel(input);
    byte[] restored = Xbox360TextureUntiler.Untile2D(
        tiled.Data, tiled.WidthInBlocks, tiled.HeightInBlocks,
        tiled.PitchInBlocks, tiled.BytesPerBlock, tiled.EndianMode);
    Check($"{fourCc} {width}x{height} round-trips base mip",
        restored.AsSpan().SequenceEqual(input.AsSpan(128)) &&
        tiled.Data.Length % 4096 == 0 && tiled.SourceMipCount == 5);
}

foreach (var (dxgi, blockBytes, name) in new[] {
    (71u, 8, "DX10 BC1"), (74u, 16, "DX10 BC2"),
    (77u, 16, "DX10 BC3"), (83u, 16, "DX10 BC5")
})
{
    byte[] input = MakeDds("DX10", 132, 68, blockBytes, dxgiFormat: dxgi);
    var tiled = Xbox360DdsBaseLevelTiler.ConvertDdsBaseLevel(input);
    byte[] restored = Xbox360TextureUntiler.Untile2D(
        tiled.Data, tiled.WidthInBlocks, tiled.HeightInBlocks,
        tiled.PitchInBlocks, tiled.BytesPerBlock, tiled.EndianMode);
    Check($"{name} round-trips base mip", restored.AsSpan().SequenceEqual(input.AsSpan(148)));
}


foreach (var (fourCc, blockBytes, dxgi) in new[] {
    ("DXT1", 8, 0u), ("DXT5", 16, 0u), ("ATI2", 16, 0u),
    ("DX10", 16, 83u)
})
{
    const int mipCount = 5;
    byte[] input = MakeDdsChain(fourCc, 256, 128, blockBytes, mipCount, dxgi);
    var mips = Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(input);
    int dataOffset = fourCc == "DX10" ? 148 : 128;
    int width = 256, height = 128, sourceOffset = dataOffset;
    bool allRoundTrip = mips.Count == mipCount;
    for (int level = 0; level < mipCount; level++)
    {
        var mip = mips[level];
        int widthBlocks = Math.Max(1, (width + 3) / 4);
        int heightBlocks = Math.Max(1, (height + 3) / 4);
        int levelBytes = checked(widthBlocks * heightBlocks * blockBytes);
        byte[] restored = Xbox360TextureUntiler.Untile2D(
            mip.Data, mip.WidthInBlocks, mip.HeightInBlocks,
            mip.PitchInBlocks, mip.BytesPerBlock, mip.EndianMode);
        allRoundTrip &= mip.Width == width && mip.Height == height &&
            mip.SourceMipCount == mipCount &&
            restored.AsSpan().SequenceEqual(input.AsSpan(sourceOffset, levelBytes));
        sourceOffset += levelBytes;
        width = Math.Max(1, width / 2);
        height = Math.Max(1, height / 2);
    }
    Check($"{fourCc} complete mip chain converts and round-trips", allRoundTrip);
}

byte[] truncatedChain = MakeDdsChain("DXT5", 128, 64, 16, 5)[..^1];
bool truncatedRejected = false;
try { _ = Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(truncatedChain); }
catch (InvalidDataException) { truncatedRejected = true; }
Check("Truncated lower DDS mip is rejected", truncatedRejected);

bool aggregateBudgetRejected = false;
try
{
    _ = Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(
        MakeDdsChain("DXT1", 256, 256, 8, 6), maximumTotalOutputBytes: 1);
}
catch (InvalidDataException) { aggregateBudgetRejected = true; }
Check("DDS mip-chain aggregate output budget is enforced", aggregateBudgetRejected);

bool cancelledChainRejected = false;
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { _ = Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(
        MakeDdsChain("DXT1", 64, 64, 8, 4), cancellationToken: cancelled.Token); }
    catch (OperationCanceledException) { cancelledChainRejected = true; }
}
Check("DDS mip-chain conversion honors cancellation", cancelledChainRejected);


var packageMips = Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(
    MakeDdsChain("DXT5", 128, 64, 16, 4));
string packageRoot = Path.Combine(Path.GetTempPath(), "PortingStudio-TiledMipTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(packageRoot);
try
{
    string packagePath = Path.Combine(packageRoot, "tiled-output");
    Xbox360TiledDdsMipPackageManifest manifest =
        Xbox360TiledDdsMipPackageWriter.WriteNew(packageMips, packagePath);
    Check("Tiled mip package writes every mip and its manifest",
        manifest.MipCount == packageMips.Count &&
        Directory.Exists(packagePath) &&
        File.Exists(Path.Combine(packagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName)) &&
        manifest.Mips.All(entry => File.Exists(Path.Combine(packagePath, entry.RelativePath))));

    bool hashesMatch = manifest.Mips.All(entry =>
    {
        byte[] payload = File.ReadAllBytes(Path.Combine(packagePath, entry.RelativePath));
        return payload.LongLength == entry.SizeBytes &&
            Convert.ToHexString(SHA256.HashData(payload)) == entry.Sha256;
    });
    Check("Tiled mip package manifest SHA-256 hashes match written payloads", hashesMatch);

    bool verifierAcceptsValidPackage = false;
    try
    {
        Xbox360TiledDdsMipPackageManifest verified =
            Xbox360TiledDdsMipPackageVerifier.Verify(packagePath);
        verifierAcceptsValidPackage = verified.MipCount == packageMips.Count &&
            verified.TotalBytes == manifest.TotalBytes;
    }
    catch { verifierAcceptsValidPackage = false; }
    Check("Tiled mip package verifier accepts a valid package", verifierAcceptsValidPackage);

    byte[] provenanceSource = MakeDdsChain("DXT5", 128, 64, 16, 4);
    string provenanceSourcePath = Path.Combine(packageRoot, "provenance-source.dds");
    File.WriteAllBytes(provenanceSourcePath, provenanceSource);
    string provenanceHash = Convert.ToHexString(SHA256.HashData(provenanceSource));
    string provenancePackagePath = Path.Combine(packageRoot, "source-verified-output");
    Xbox360TiledDdsMipPackageWriter.WriteNew(
        packageMips, provenancePackagePath,
        sourceFileName: Path.GetFileName(provenanceSourcePath),
        sourceBytes: provenanceSource.LongLength,
        sourceSha256: provenanceHash);
    bool sourceProvenanceVerified = false;
    try
    {
        Xbox360TiledDdsMipPackageVerifier.Verify(
            provenancePackagePath, originalSourcePath: provenanceSourcePath);
        sourceProvenanceVerified = true;
    }
    catch { sourceProvenanceVerified = false; }
    Check("Tiled mip package verifier confirms original DDS source identity",
        sourceProvenanceVerified);

    string provenanceMipPath = Path.Combine(
        provenancePackagePath, "mip-00.bin");
    byte[] tamperedProvenanceMip = File.ReadAllBytes(provenanceMipPath);
    tamperedProvenanceMip[0] ^= 0x5A;
    File.WriteAllBytes(provenanceMipPath, tamperedProvenanceMip);
    string provenanceManifestPath = Path.Combine(
        provenancePackagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName);
    JsonNode provenanceManifestNode = JsonNode.Parse(File.ReadAllText(provenanceManifestPath))!;
    provenanceManifestNode["Mips"]![0]!["Sha256"] =
        Convert.ToHexString(SHA256.HashData(tamperedProvenanceMip));
    File.WriteAllText(provenanceManifestPath, provenanceManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    bool ddsIntegrityOnlyAcceptsRehashedPayload = false;
    try
    {
        _ = Xbox360TiledDdsMipPackageVerifier.Verify(provenancePackagePath);
        ddsIntegrityOnlyAcceptsRehashedPayload = true;
    }
    catch { }
    bool ddsSourceAwareRejectsRehashedPayload = false;
    try
    {
        _ = Xbox360TiledDdsMipPackageVerifier.Verify(
            provenancePackagePath, originalSourcePath: provenanceSourcePath);
    }
    catch (InvalidDataException) { ddsSourceAwareRejectsRehashedPayload = true; }
    Check("Source-aware DDS verification rejects a modified mip even after its manifest hash is recalculated",
        ddsIntegrityOnlyAcceptsRehashedPayload && ddsSourceAwareRejectsRehashedPayload);

    provenanceSource[provenanceSource.Length - 1] ^= 0xA5;
    File.WriteAllBytes(provenanceSourcePath, provenanceSource);
    bool sourceProvenanceTamperRejected = false;
    try
    {
        _ = Xbox360TiledDdsMipPackageVerifier.Verify(
            provenancePackagePath, originalSourcePath: provenanceSourcePath);
    }
    catch (InvalidDataException) { sourceProvenanceTamperRejected = true; }
    Check("Tiled mip package verifier rejects a same-length modified DDS source",
        sourceProvenanceTamperRejected);

    string unexpectedPackageFile = Path.Combine(packagePath, "unlisted-payload.bin");
    File.WriteAllBytes(unexpectedPackageFile, [1, 2, 3, 4]);
    bool verifierRejectsUnlistedFile = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsUnlistedFile = true; }
    File.Delete(unexpectedPackageFile);
    Check("Tiled mip package verifier rejects unlisted files in the package directory",
        verifierRejectsUnlistedFile);

    string unexpectedPackageDirectory = Path.Combine(packagePath, "unexpected");
    Directory.CreateDirectory(unexpectedPackageDirectory);
    bool verifierRejectsUnexpectedDirectory = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsUnexpectedDirectory = true; }
    Directory.Delete(unexpectedPackageDirectory);
    Check("Tiled mip package verifier rejects unexpected subdirectories",
        verifierRejectsUnexpectedDirectory);

    string firstPayloadPath = Path.Combine(packagePath, manifest.Mips[0].RelativePath);
    byte[] originalFirstPayload = File.ReadAllBytes(firstPayloadPath);
    byte[] tamperedFirstPayload = (byte[])originalFirstPayload.Clone();
    tamperedFirstPayload[0] ^= 0x5A;
    File.WriteAllBytes(firstPayloadPath, tamperedFirstPayload);
    bool verifierRejectsTamperedPayload = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsTamperedPayload = true; }
    File.WriteAllBytes(firstPayloadPath, originalFirstPayload);
    Check("Tiled mip package verifier rejects tampered payload bytes", verifierRejectsTamperedPayload);

    string manifestPath = Path.Combine(packagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName);
    string originalManifestJson = File.ReadAllText(manifestPath);

    var manifestWithoutTimestamp = System.Text.Json.Nodes.JsonNode.Parse(originalManifestJson)!.AsObject();
    manifestWithoutTimestamp.Remove("CreatedUtc");
    File.WriteAllText(manifestPath, manifestWithoutTimestamp.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    bool verifierRejectsMissingTimestamp = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsMissingTimestamp = true; }
    File.WriteAllText(manifestPath, originalManifestJson);
    Check("Tiled mip package verifier rejects a missing creation timestamp", verifierRejectsMissingTimestamp);

    const string firstLimitation = "This is an application-defined intermediate package, not an Xbox 360 XPR/XG resource.";
    File.WriteAllText(manifestPath, originalManifestJson.Replace(
        JsonSerializer.Serialize(firstLimitation), "\"\"", StringComparison.Ordinal));
    bool verifierRejectsEmptyLimitation = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsEmptyLimitation = true; }
    File.WriteAllText(manifestPath, originalManifestJson);
    Check("Tiled mip package verifier rejects empty limitation entries", verifierRejectsEmptyLimitation);

    File.WriteAllText(manifestPath, originalManifestJson.Replace(
        "\"RelativePath\": \"mip-00.bin\"",
        "\"RelativePath\": \"../escape.bin\"",
        StringComparison.Ordinal));
    bool verifierRejectsTraversalPath = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
    catch (InvalidDataException) { verifierRejectsTraversalPath = true; }
    File.WriteAllText(manifestPath, originalManifestJson);
    Check("Tiled mip package verifier rejects manifest path traversal", verifierRejectsTraversalPath);

    string endianToken = "\"EndianMode\": \"Swap8In16\"";
    int firstEndian = originalManifestJson.IndexOf(endianToken, StringComparison.Ordinal);
    int secondEndian = firstEndian < 0 ? -1 :
        originalManifestJson.IndexOf(endianToken, firstEndian + endianToken.Length, StringComparison.Ordinal);
    bool verifierRejectsMixedEndianModes = false;
    if (secondEndian >= 0)
    {
        string mixedEndianJson = originalManifestJson.Remove(secondEndian, endianToken.Length)
            .Insert(secondEndian, "\"EndianMode\": \"None\"");
        File.WriteAllText(manifestPath, mixedEndianJson);
        try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath); }
        catch (InvalidDataException) { verifierRejectsMixedEndianModes = true; }
        File.WriteAllText(manifestPath, originalManifestJson);
    }
    Check("Tiled mip package verifier rejects inconsistent per-mip endian modes", verifierRejectsMixedEndianModes);

    bool verifierHonorsCancellation = false;
    using (var verifierCancellation = new CancellationTokenSource())
    {
        verifierCancellation.Cancel();
        try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(packagePath, verifierCancellation.Token); }
        catch (OperationCanceledException) { verifierHonorsCancellation = true; }
    }
    Check("Tiled mip package verifier honors cancellation", verifierHonorsCancellation);

    bool overwriteRejected = false;
    try { _ = Xbox360TiledDdsMipPackageWriter.WriteNew(packageMips, packagePath); }
    catch (IOException) { overwriteRejected = true; }
    Check("Tiled mip package refuses to overwrite an existing destination", overwriteRejected);

    bool invalidLayoutRejected = false;
    try
    {
        var invalid = packageMips.ToArray();
        invalid[0] = invalid[0] with { PitchInBlocks = 1 };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            invalid, Path.Combine(packageRoot, "invalid-output"));
    }
    catch (InvalidDataException) { invalidLayoutRejected = true; }
    Check("Tiled mip package rejects inconsistent layout metadata", invalidLayoutRejected);

    bool irregularMipChainRejected = false;
    try
    {
        var irregular = packageMips.ToArray();
        irregular[1] = irregular[1] with { Width = 60, WidthInBlocks = 15 };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            irregular, Path.Combine(packageRoot, "irregular-mip-chain"));
    }
    catch (InvalidDataException) { irregularMipChainRejected = true; }
    Check("Tiled mip package rejects non-halving mip dimensions", irregularMipChainRejected);

    bool unsupportedPackageFormatRejected = false;
    try
    {
        var unsupported = packageMips.ToArray();
        unsupported[0] = unsupported[0] with { Format = "BC7" };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            unsupported, Path.Combine(packageRoot, "unsupported-format"));
    }
    catch (InvalidDataException) { unsupportedPackageFormatRejected = true; }
    Check("Tiled mip package rejects unsupported compression formats", unsupportedPackageFormatRejected);

    bool mismatchedBlockSizeRejected = false;
    try
    {
        var mismatched = packageMips.ToArray();
        mismatched[0] = mismatched[0] with { BytesPerBlock = 8 };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            mismatched, Path.Combine(packageRoot, "mismatched-block-size"));
    }
    catch (InvalidDataException) { mismatchedBlockSizeRejected = true; }
    Check("Tiled mip package rejects format and block-size mismatches", mismatchedBlockSizeRejected);

    bool invalidEndianModeRejected = false;
    try
    {
        var invalidEndian = packageMips.ToArray();
        invalidEndian[0] = invalidEndian[0] with { EndianMode = (Xbox360TextureEndianMode)999 };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            invalidEndian, Path.Combine(packageRoot, "invalid-endian-mode"));
    }
    catch (InvalidDataException) { invalidEndianModeRejected = true; }
    Check("Tiled mip package rejects undefined endian modes", invalidEndianModeRejected);

    bool excessiveMipCountRejected = false;
    try
    {
        var onePixel = packageMips[0] with
        {
            Width = 1,
            Height = 1,
            WidthInBlocks = 1,
            HeightInBlocks = 1
        };
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            new[] { onePixel, onePixel }, Path.Combine(packageRoot, "excessive-mips"));
    }
    catch (InvalidDataException) { excessiveMipCountRejected = true; }
    Check("Tiled mip package rejects more levels than base dimensions allow", excessiveMipCountRejected);

    bool cancellationLeavesNoOutput = false;
    string cancelledPath = Path.Combine(packageRoot, "cancelled-output");
    using var packageCancellation = new CancellationTokenSource();
    packageCancellation.Cancel();
    try
    {
        _ = Xbox360TiledDdsMipPackageWriter.WriteNew(
            packageMips, cancelledPath, packageCancellation.Token);
    }
    catch (OperationCanceledException) { cancellationLeavesNoOutput = !Directory.Exists(cancelledPath); }
    Check("Cancelled tiled mip package does not publish partial output", cancellationLeavesNoOutput);
}
finally
{
    if (Directory.Exists(packageRoot))
        Directory.Delete(packageRoot, recursive: true);
}

Check("Truncated DDS base payload is rejected", Rejects(MakeDds("DXT5", 64, 64, 16)[..^1]));
Check("Unknown FourCC is rejected", Rejects(MakeDds("ABCD", 16, 16, 16)));
Check("Cubemap DDS is rejected", Rejects(MakeDds("DXT1", 16, 16, 8, caps2: 0x200)));
Check("Volume DDS is rejected", Rejects(MakeDds("DXT1", 16, 16, 8, caps2: 0x200000)));
Check("DX10 arrays are rejected", Rejects(MakeDds("DX10", 16, 16, 8, dxgiFormat: 71, arraySize: 2)));
Check("DX10 cubemaps are rejected", Rejects(MakeDds("DX10", 16, 16, 8, dxgiFormat: 71, miscFlag: 4)));
Check("DX10 non-2D resources are rejected",
    Rejects(MakeDds("DX10", 16, 16, 8, dxgiFormat: 71, resourceDimension: 4)));
byte[] oversized = MakeDds("DXT1", 16, 16, 8);
BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(16, 4), uint.MaxValue);
Check("Oversized DDS dimensions are rejected", Rejects(oversized));


// Exercise the single-top-mip BC2/BC3 conversion manifest verifier independently
// of the multi-mip package verifier above.
string conversionRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio-DdsConversionVerifier-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(conversionRoot);
try
{
    string sourcePath = Path.Combine(conversionRoot, "source.dds");
    string outputPath = Path.Combine(conversionRoot, "converted");
    File.WriteAllBytes(sourcePath, MakeDds("DXT5", 64, 32, 16));
    DdsXbox360TextureConversionResult converted =
        new DdsToXbox360TextureConversionService().ConvertTopMip(
            sourcePath, outputPath, pitchInBlocks: 32, Xbox360TextureEndianMode.Swap8In16);
    string manifestPath = converted.ManifestPath;

    long ddsAddressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
        converted.Manifest.WidthInBlocks, converted.Manifest.HeightInBlocks,
        converted.Manifest.PitchInBlocks, converted.Manifest.BytesPerBlock);
    Check("DDS BC2/BC3 converter pads output to its conservative tiled-address extent",
        converted.Manifest.OutputBytes >= ddsAddressUpperBound &&
        new FileInfo(converted.TextureDataPath).Length == converted.Manifest.OutputBytes);

    DdsXbox360TextureVerificationReport verified =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath, sourcePath);
    Check("DDS-to-Xenos verifier accepts an authentic conversion and replays its bytes",
        verified.IsValid && verified.SourceVerified && verified.ConversionReplayed);

    string ddsLayoutPath = new Xbox360TextureResourceLayoutDescriptorWriter()
        .WriteDdsBc23TopMipSurface(converted.OutputDirectory, converted.Manifest);
    Xbox360TextureResourcePackageVerificationReport ddsResourcePackage =
        new Xbox360TextureResourcePackageVerifier().Verify(ddsLayoutPath, converted.TextureDataPath);
    DdsXbox360TextureVerificationReport ddsWithLayoutVerified =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath, sourcePath);
    Check("DDS BC3 descriptor, package verifier and source replay agree on one output",
        ddsResourcePackage.IsValid && ddsWithLayoutVerified.IsValid &&
        ddsWithLayoutVerified.SourceVerified && ddsWithLayoutVerified.ConversionReplayed);

    Xbox360TextureResourceLayout ddsLayout =
        new Xbox360TextureResourceLayoutReader().Read(ddsLayoutPath);
    Xbox360TextureResourceAddressAuditReport ddsAddressAudit =
        new Xbox360TextureResourceAddressAuditor().Audit(ddsLayout);
    Check("DDS BC3 descriptor covers the conservative tiled-address upper bound",
        ddsAddressAudit.LayoutIsStructurallyValid &&
        ddsAddressAudit.AllSubresourcesAssessable &&
        ddsAddressAudit.AllDeclaredRangesCoverConservativeUpperBounds);

    string originalDdsLayout = File.ReadAllText(ddsLayoutPath);
    JsonNode tamperedDdsLayout = JsonNode.Parse(originalDdsLayout)!;
    tamperedDdsLayout["width"] = converted.Manifest.Width + 4;
    tamperedDdsLayout["subresources"]![0]!["widthInBlocks"] =
        converted.Manifest.WidthInBlocks + 1;
    File.WriteAllText(ddsLayoutPath, tamperedDdsLayout.ToJsonString());
    DdsXbox360TextureVerificationReport mismatchedDdsLayoutRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath);
    Check("DDS verifier rejects a layout sidecar that disagrees with its manifest",
        !mismatchedDdsLayoutRejected.IsValid &&
        mismatchedDdsLayoutRejected.Issues.Any(issue =>
            issue.Contains("layout descriptor", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(ddsLayoutPath, originalDdsLayout);

    string bc2SourcePath = Path.Combine(conversionRoot, "source-bc2.dds");
    string bc2OutputPath = Path.Combine(conversionRoot, "converted-bc2");
    File.WriteAllBytes(bc2SourcePath, MakeDds("DXT3", 64, 32, 16));
    DdsXbox360TextureConversionResult bc2Converted =
        new DdsToXbox360TextureConversionService().ConvertTopMip(
            bc2SourcePath, bc2OutputPath, pitchInBlocks: 32, Xbox360TextureEndianMode.None);
    string bc2LayoutPath = new Xbox360TextureResourceLayoutDescriptorWriter()
        .WriteDdsBc23TopMipSurface(bc2Converted.OutputDirectory, bc2Converted.Manifest);
    Xbox360TextureResourceLayout bc2Layout =
        new Xbox360TextureResourceLayoutReader().Read(bc2LayoutPath);
    Check("DDS BC2 DXT3 output receives a BC2 resource descriptor",
        bc2Layout.Format == Xbox360TextureResourceFormat.BC2 &&
        new DdsXbox360TextureConversionVerifier().Verify(
            bc2Converted.ManifestPath, bc2SourcePath).IsValid);

    bool ReaderRejectsFormat(string fileName, byte[] bytes)
    {
        string path = Path.Combine(conversionRoot, fileName);
        File.WriteAllBytes(path, bytes);
        try
        {
            _ = new DdsBc23TopMipBlockReader().Read(path);
            return false;
        }
        catch (NotSupportedException) { return true; }
    }

    bool rejectsPremultipliedDxt2 = ReaderRejectsFormat(
        "premultiplied-dxt2.dds", MakeDds("DXT2", 16, 16, 16));
    bool rejectsPremultipliedDxt4 = ReaderRejectsFormat(
        "premultiplied-dxt4.dds", MakeDds("DXT4", 16, 16, 16));
    bool rejectsTypelessBc2 = ReaderRejectsFormat(
        "typeless-bc2.dds", MakeDds("DX10", 16, 16, 16, dxgiFormat: 73));
    bool rejectsTypelessBc3 = ReaderRejectsFormat(
        "typeless-bc3.dds", MakeDds("DX10", 16, 16, 16, dxgiFormat: 76));
    Check("Top-mip converter rejects premultiplied DXT2/DXT4 and typeless BC2/BC3",
        rejectsPremultipliedDxt2 && rejectsPremultipliedDxt4 &&
        rejectsTypelessBc2 && rejectsTypelessBc3);

    string explicitSrgbPath = Path.Combine(conversionRoot, "explicit-bc3-srgb.dds");
    File.WriteAllBytes(explicitSrgbPath,
        MakeDds("DX10", 16, 16, 16, dxgiFormat: 78));
    DdsBc23TopMipBlocks explicitSrgb =
        new DdsBc23TopMipBlockReader().Read(explicitSrgbPath);
    Check("Top-mip converter accepts explicitly typed BC3 sRGB blocks",
        explicitSrgb.SourcePixelFormat == "DXGI BC3_UNORM_SRGB");

    string originalConversionManifest = File.ReadAllText(manifestPath);
    var unsafeDdsSourceName = JsonNode.Parse(originalConversionManifest)!.AsObject();
    unsafeDdsSourceName["sourceFileName"] = "../escape.dds";
    File.WriteAllText(manifestPath, unsafeDdsSourceName.ToJsonString());
    DdsXbox360TextureVerificationReport unsafeDdsSourceNameRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath);
    File.WriteAllText(manifestPath, originalConversionManifest);
    Check("DDS verifier rejects path-like source filenames on every platform",
        !unsafeDdsSourceNameRejected.IsValid &&
        unsafeDdsSourceNameRejected.Issues.Any(issue =>
            issue.Contains("filename", StringComparison.OrdinalIgnoreCase)));

    var ambiguousFormatManifest = JsonNode.Parse(originalConversionManifest)!.AsObject();
    ambiguousFormatManifest["sourcePixelFormat"] = "BC2/DXT2 (premultiplied alpha)";
    File.WriteAllText(manifestPath, ambiguousFormatManifest.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    DdsXbox360TextureVerificationReport ambiguousFormatRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath);
    File.WriteAllText(manifestPath, originalConversionManifest);
    Check("DDS-to-Xenos verifier rejects ambiguous premultiplied format metadata",
        !ambiguousFormatRejected.IsValid && ambiguousFormatRejected.Issues.Any(issue =>
            issue.Contains("explicitly supported BC2/BC3", StringComparison.OrdinalIgnoreCase)));

    string extraPath = Path.Combine(outputPath, "unexpected.bin");
    File.WriteAllBytes(extraPath, [0x11, 0x22]);
    DdsXbox360TextureVerificationReport extraRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath);
    Check("DDS-to-Xenos verifier rejects unlisted package files",
        !extraRejected.IsValid && extraRejected.Issues.Any(issue =>
            issue.Contains("unexpected files", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("unlisted", StringComparison.OrdinalIgnoreCase)));
    File.Delete(extraPath);

    string outputPayload = converted.TextureDataPath;
    byte[] originalOutput = File.ReadAllBytes(outputPayload);
    byte[] changedOutput = (byte[])originalOutput.Clone();
    changedOutput[0] ^= 0x80;
    File.WriteAllBytes(outputPayload, changedOutput);
    DdsXbox360TextureVerificationReport tamperedRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath, sourcePath);
    Check("DDS-to-Xenos verifier rejects tampered texture payload bytes",
        !tamperedRejected.IsValid && !tamperedRejected.ConversionReplayed);
    File.WriteAllBytes(outputPayload, originalOutput);

    byte[] originalSource = File.ReadAllBytes(sourcePath);
    originalSource[^1] ^= 0x01;
    File.WriteAllBytes(sourcePath, originalSource);
    DdsXbox360TextureVerificationReport sourceRejected =
        new DdsXbox360TextureConversionVerifier().Verify(manifestPath, sourcePath);
    Check("DDS-to-Xenos verifier rejects a modified original source",
        !sourceRejected.IsValid && !sourceRejected.SourceVerified);
}
catch (Exception ex)
{
    Check("DDS-to-Xenos conversion verifier integration tests complete", false);
    Console.WriteLine(ex);
}
finally
{
    if (Directory.Exists(conversionRoot))
        Directory.Delete(conversionRoot, recursive: true);
}


// Validate that resource-layout subresource lengths include padded pitch rows,
// not merely the unpadded logical texel/block count.
var layoutReader = new Xbox360TextureResourceLayoutReader();
var undersizedPitchedLayout = new Xbox360TextureResourceLayout(
    1, Xbox360TextureResourceDimension.Texture2D, 32, 32, 1, 1,
    Xbox360TextureResourceFormat.BC1, Xbox360TextureEndianMode.Swap8In16,
    true, false, 0, 0, 0, 512, 0, 0,
    new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 512, 8, 8, 1, 32)
    });
Xbox360TextureResourceLayoutValidation undersizedPitchedValidation =
    layoutReader.Validate(undersizedPitchedLayout);
Check("Xenos resource layout rejects subresources shorter than padded pitch storage",
    !undersizedPitchedValidation.IsValid &&
    undersizedPitchedValidation.Errors.Any(error =>
        error.Contains("padded-pitch tiled payload", StringComparison.Ordinal)));

var completePitchedLayout = undersizedPitchedLayout with
{
    BaseDataLength = 2048,
    Subresources = new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 2048, 8, 8, 1, 32)
    }
};
Xbox360TextureResourceLayoutValidation completePitchedValidation =
    layoutReader.Validate(completePitchedLayout);
Check("Xenos resource layout accepts complete padded pitch storage",
    completePitchedValidation.IsValid && completePitchedValidation.DeclaredPackageEnd == 2048);

// A nested interval must not hide a later overlap with the original long range.
// The old adjacent-only comparison found the first overlap but missed the third
// subresource, whose start is after the nested interval's end.
var nestedOverlapLayout = new Xbox360TextureResourceLayout(
    1, Xbox360TextureResourceDimension.Texture2D, 32, 32, 1, 3,
    Xbox360TextureResourceFormat.RGBA8, Xbox360TextureEndianMode.None,
    true, false, 0, 0, 0, 10240, 0, 0,
    new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 8192, 32, 32, 1, 32),
        new Xbox360TextureResourceSubresource(0, 1, 1024, 4096, 32, 32, 1, 32),
        new Xbox360TextureResourceSubresource(0, 2, 6144, 4096, 32, 32, 1, 32)
    });
Xbox360TextureResourceLayoutValidation nestedOverlapValidation =
    layoutReader.Validate(nestedOverlapLayout);
Check("Xenos resource layout detects every overlap hidden behind a nested interval",
    !nestedOverlapValidation.IsValid &&
    nestedOverlapValidation.Errors.Count(error =>
        error == "Subresource data ranges overlap.") == 2);

var undersizedVolumeLayout = completePitchedLayout with
{
    Dimension = Xbox360TextureResourceDimension.Texture3D,
    Width = 32,
    Height = 32,
    Depth = 4,
    ArraySize = 1,
    BaseDataLength = 8192,
    Subresources = new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 4096, 8, 8, 4, 32)
    }
};
Xbox360TextureResourceLayoutValidation undersizedVolumeValidation =
    layoutReader.Validate(undersizedVolumeLayout);
Check("Xenos resource layout rejects 3D subresources with undersized padded pitch",
    !undersizedVolumeValidation.IsValid &&
    undersizedVolumeValidation.Errors.Any(error =>
        error.Contains("padded-pitch tiled payload", StringComparison.Ordinal)));


// Exercise the emulator-reference non-packed 2D/cube storage planner with
// complete explicit subresource ranges.
var oneMipStoragePlan = new Xbox360TextureResourceStoragePlanner().Plan(completePitchedLayout);
Check("Xenos storage planner confirms a fully covered single-level 2D base region",
    oneMipStoragePlan.IsAssessable &&
    oneMipStoragePlan.BaseRegionCoversReferenceSize &&
    oneMipStoragePlan.RequiredBaseRegionBytes == 2048 &&
    oneMipStoragePlan.RequiredMipRegionBytes == 0);

var multiMipLayout = new Xbox360TextureResourceLayout(
    1, Xbox360TextureResourceDimension.Texture2D, 64, 64, 1, 1,
    Xbox360TextureResourceFormat.BC1, Xbox360TextureEndianMode.Swap8In16,
    true, false, 0, 2, 0, 4096, 4096, 9216,
    new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 4096, 16, 16, 1, 32),
        new Xbox360TextureResourceSubresource(1, 0, 4096, 8192, 8, 8, 1, 32),
        new Xbox360TextureResourceSubresource(2, 0, 12288, 1024, 4, 4, 1, 32)
    });
Xbox360TextureResourceStoragePlan multiMipStoragePlan =
    new Xbox360TextureResourceStoragePlanner().Plan(multiMipLayout);
Check("Xenos storage planner accounts for visible base/final mips and aligned intermediate mips",
    multiMipStoragePlan.IsAssessable &&
    multiMipStoragePlan.BaseRegionCoversReferenceSize &&
    multiMipStoragePlan.MipRegionCoversReferenceSize &&
    multiMipStoragePlan.RequiredBaseRegionBytes == 4096 &&
    multiMipStoragePlan.RequiredMipRegionBytes == 9216 &&
    multiMipStoragePlan.AllDescriptorPitchesMatchReference);

var oneDimensionalLayout = new Xbox360TextureResourceLayout(
    1, Xbox360TextureResourceDimension.Texture1D, 32, 1, 1, 1,
    Xbox360TextureResourceFormat.R8, Xbox360TextureEndianMode.None,
    true, false, 0, 0, 0, 256, 0, 0,
    new[]
    {
        new Xbox360TextureResourceSubresource(0, 0, 0, 256, 32, 1, 1, 32)
    });
Xbox360TextureResourceAddressAuditReport oneDimensionalAudit =
    new Xbox360TextureResourceAddressAuditor().Audit(oneDimensionalLayout);
Check("Xenos address auditor explicitly marks 1D resources as not assessable",
    oneDimensionalAudit.LayoutIsStructurallyValid &&
    !oneDimensionalAudit.AllSubresourcesAssessable &&
    oneDimensionalAudit.Subresources.Count == 1 &&
    !oneDimensionalAudit.Subresources[0].IsAssessable &&
    !oneDimensionalAudit.AllDeclaredRangesCoverConservativeUpperBounds);


string layoutPackageRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio-XenosLayoutPackageTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(layoutPackageRoot);
try
{
    string layoutPayloadPath = Path.Combine(layoutPackageRoot, "texture.xenos2d");
    string layoutDescriptorPath = Path.Combine(layoutPackageRoot, "texture.xenos2d.layout.json");
    File.WriteAllBytes(layoutPayloadPath, new byte[2048]);

    string writtenLayoutPath = new Xbox360TextureResourceLayoutDescriptorWriter().WriteDescriptor(
        completePitchedLayout, layoutPayloadPath, layoutDescriptorPath);
    Xbox360TextureResourceLayout roundTrippedLayout =
        new Xbox360TextureResourceLayoutReader().Read(writtenLayoutPath);
    Check("Xenos layout descriptor writer and strict reader round-trip a valid layout",
        roundTrippedLayout == completePitchedLayout ||
        (roundTrippedLayout.Subresources.Count == completePitchedLayout.Subresources.Count &&
         roundTrippedLayout.Subresources[0] == completePitchedLayout.Subresources[0]));

    Xbox360TextureResourcePackageVerificationReport validLayoutPackage =
        new Xbox360TextureResourcePackageVerifier().Verify(layoutDescriptorPath, layoutPayloadPath);
    Check("Xenos package verifier confirms descriptor coverage and computes package SHA-256",
        validLayoutPackage.IsValid &&
        validLayoutPackage.ActualPackageBytes == 2048 &&
        validLayoutPackage.RequiredPackageBytes == 2048 &&
        validLayoutPackage.PackageSha256.Length == 64);

    bool descriptorOverwriteRejected = false;
    try
    {
        _ = new Xbox360TextureResourceLayoutDescriptorWriter().WriteDescriptor(
            completePitchedLayout, layoutPayloadPath, layoutDescriptorPath);
    }
    catch (IOException) { descriptorOverwriteRejected = true; }
    Check("Xenos layout descriptor writer refuses to overwrite an existing descriptor",
        descriptorOverwriteRejected);

    string originalLayoutJson = File.ReadAllText(layoutDescriptorPath);
    File.WriteAllBytes(layoutPayloadPath, new byte[1024]);
    Xbox360TextureResourcePackageVerificationReport shortLayoutPackage =
        new Xbox360TextureResourcePackageVerifier().Verify(layoutDescriptorPath, layoutPayloadPath);
    Check("Xenos package verifier rejects payloads shorter than declared resource ranges",
        !shortLayoutPackage.IsValid &&
        shortLayoutPackage.Errors.Any(error => error.Contains("requires at least", StringComparison.Ordinal)));

    File.WriteAllBytes(layoutPayloadPath, new byte[2048]);
    string duplicatePropertyJson = originalLayoutJson.TrimEnd();
    duplicatePropertyJson = duplicatePropertyJson[..^1] + ",\"schemaVersion\":1}";
    File.WriteAllText(layoutDescriptorPath, duplicatePropertyJson);
    bool duplicateLayoutPropertyRejected = false;
    try { _ = new Xbox360TextureResourceLayoutReader().Read(layoutDescriptorPath); }
    catch (InvalidDataException) { duplicateLayoutPropertyRejected = true; }
    Check("Xenos layout reader rejects duplicate JSON properties",
        duplicateLayoutPropertyRejected);
}
catch (Exception ex)
{
    Check("Xenos layout package integration tests complete", false);
    Console.WriteLine(ex);
}
finally
{
    if (Directory.Exists(layoutPackageRoot))
        Directory.Delete(layoutPackageRoot, recursive: true);
}


string tgaPackageRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio-TgaXenosPackageTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tgaPackageRoot);
try
{
    string tgaSourcePath = Path.Combine(tgaPackageRoot, "tiny-source.tga");
    byte[] tgaBytes = new byte[18 + 2 * 2 * 3];
    tgaBytes[2] = 2; // uncompressed true-color TGA
    BinaryPrimitives.WriteUInt16LittleEndian(tgaBytes.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaBytes.AsSpan(14, 2), 2);
    tgaBytes[16] = 24;
    for (int i = 18; i < tgaBytes.Length; i++)
        tgaBytes[i] = (byte)(i * 7);
    File.WriteAllBytes(tgaSourcePath, tgaBytes);

    string tgaPackagePath = Path.Combine(tgaPackageRoot, "tga-package");
    TgaXbox360TexturePackageResult tgaPackage =
        new TgaXbox360TexturePackageBuilder().Build(
            tgaSourcePath, tgaPackagePath, 32, Xbox360TextureEndianMode.None);
    long tgaAddressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
        2, 2, 32, bytesPerBlock: 4);
    Check("TGA Xenos encoder pads output to its declared pitch and conservative tiled-address extent",
        tgaPackage.Manifest.OutputBytes >= tgaAddressUpperBound &&
        new FileInfo(tgaPackage.TextureDataPath).Length == tgaPackage.Manifest.OutputBytes);
    TgaXbox360TextureVerificationReport tgaVerified =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath, tgaSourcePath);
    Check("TGA Xenos package builds and verifies its original two-file inventory",
        tgaVerified.IsValid && tgaVerified.SourceVerified && tgaVerified.ConversionReplayed);

    string tgaLayoutPath = Path.Combine(
        tgaPackagePath, Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName);
    Check("TGA Xenos package builder emits its resource layout descriptor",
        File.Exists(tgaLayoutPath));
    TgaXbox360TextureVerificationReport tgaWithLayoutVerified =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath, tgaSourcePath);
    Check("TGA Xenos verifier accepts and cross-checks the optional layout descriptor",
        tgaWithLayoutVerified.IsValid && tgaWithLayoutVerified.SourceVerified &&
        tgaWithLayoutVerified.ConversionReplayed);

    Xbox360TextureResourceLayout tgaLayout =
        new Xbox360TextureResourceLayoutReader().Read(tgaLayoutPath);
    Xbox360TextureResourceAddressAuditReport tgaAddressAudit =
        new Xbox360TextureResourceAddressAuditor().Audit(tgaLayout);
    Check("TGA descriptor package covers the conservative tiled-address upper bound",
        tgaAddressAudit.LayoutIsStructurallyValid &&
        tgaAddressAudit.AllSubresourcesAssessable &&
        tgaAddressAudit.AllDeclaredRangesCoverConservativeUpperBounds);

    string originalTgaLayout = File.ReadAllText(tgaLayoutPath);
    JsonNode tamperedTgaLayout = JsonNode.Parse(originalTgaLayout)!;
    tamperedTgaLayout["width"] = 4;
    tamperedTgaLayout["subresources"]![0]!["widthInBlocks"] = 4;
    File.WriteAllText(tgaLayoutPath, tamperedTgaLayout.ToJsonString());
    TgaXbox360TextureVerificationReport mismatchedTgaLayoutRejected =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath);
    Check("TGA Xenos verifier rejects a layout descriptor that disagrees with the manifest",
        !mismatchedTgaLayoutRejected.IsValid &&
        mismatchedTgaLayoutRejected.Issues.Any(issue => issue.Contains("layout descriptor", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(tgaLayoutPath, originalTgaLayout);

    string tgaExtraPath = Path.Combine(tgaPackagePath, "unlisted-extra.bin");
    File.WriteAllBytes(tgaExtraPath, [0x01, 0x02, 0x03]);
    TgaXbox360TextureVerificationReport tgaExtraRejected =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects unlisted files",
        !tgaExtraRejected.IsValid &&
        tgaExtraRejected.Issues.Any(issue => issue.Contains("unexpected", StringComparison.OrdinalIgnoreCase)));
    File.Delete(tgaExtraPath);

    string originalTgaManifest = File.ReadAllText(tgaPackage.ManifestPath);
    JsonNode missingTgaLimitations = JsonNode.Parse(originalTgaManifest)!;
    missingTgaLimitations["limitations"] = new JsonArray();
    File.WriteAllText(tgaPackage.ManifestPath, missingTgaLimitations.ToJsonString());
    TgaXbox360TextureVerificationReport missingTgaLimitationsRejected =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects missing conversion limitations",
        !missingTgaLimitationsRejected.IsValid &&
        missingTgaLimitationsRejected.Issues.Any(issue => issue.Contains("limitations", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(tgaPackage.ManifestPath, originalTgaManifest);
    JsonNode unsafeTgaSourceName = JsonNode.Parse(originalTgaManifest)!;
    unsafeTgaSourceName["sourceFileName"] = "../escape.tga";
    File.WriteAllText(tgaPackage.ManifestPath, unsafeTgaSourceName.ToJsonString());
    TgaXbox360TextureVerificationReport unsafeTgaSourceNameRejected =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath);
    Check("TGA Xenos verifier rejects path-like source filenames on every platform",
        !unsafeTgaSourceNameRejected.IsValid &&
        unsafeTgaSourceNameRejected.Issues.Any(issue => issue.Contains("filename", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(tgaPackage.ManifestPath, originalTgaManifest);
    JsonNode missingTgaTimestamp = JsonNode.Parse(originalTgaManifest)!;
    missingTgaTimestamp.AsObject().Remove("createdUtc");
    File.WriteAllText(tgaPackage.ManifestPath, missingTgaTimestamp.ToJsonString());
    TgaXbox360TextureVerificationReport missingTgaTimestampRejected =
        new TgaXbox360TexturePackageVerifier().Verify(tgaPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects missing creation timestamps",
        !missingTgaTimestampRejected.IsValid &&
        missingTgaTimestampRejected.Issues.Any(issue =>
            issue.Contains("createdUtc", StringComparison.OrdinalIgnoreCase) ||
            issue.Contains("timestamp", StringComparison.OrdinalIgnoreCase)));
}
catch (Exception ex)
{
    Check("TGA Xenos package integration tests complete", false);
    Console.WriteLine(ex);
}
finally
{
    if (Directory.Exists(tgaPackageRoot))
        Directory.Delete(tgaPackageRoot, recursive: true);
}


try
{
    var packed2D = new Xbox360PackedMipTailPlanner().Plan(
        Xbox360TextureResourceDimension.Texture2D,
        256, 128, 1, Xbox360TextureResourceFormat.BC1, 7);
    var packed2DLevels = packed2D.Levels.Where(level => level.IsPacked).ToArray();
    Check("Packed mip planner identifies the Xenia-reference first packed mip for a 256x128 BC1 texture",
        packed2D.FirstPackedMipLevel == 3 && packed2DLevels.Length == 5);
    Check("Packed mip planner produces expected 2D tail block coordinates",
        packed2DLevels[0].MipLevel == 3 &&
        packed2DLevels[0].OffsetXInBlocks == 0 && packed2DLevels[0].OffsetYInBlocks == 4 &&
        packed2DLevels[1].OffsetXInBlocks == 0 && packed2DLevels[1].OffsetYInBlocks == 2 &&
        packed2DLevels[2].OffsetXInBlocks == 0 && packed2DLevels[2].OffsetYInBlocks == 1 &&
        packed2DLevels[3].OffsetXInBlocks == 4 && packed2DLevels[3].OffsetYInBlocks == 0);
    Xbox360PackedMipTailExtentReport packed2DExtent =
        new Xbox360PackedMipTailExtentCalculator().Calculate(packed2D);
    Check("Packed mip extent calculator produces an assessable non-zero tiled address extent",
        packed2DExtent.IsAssessable && packed2DExtent.HasPackedMipLevels &&
        packed2DExtent.ConservativeAddressUpperBoundBytes > 0 &&
        packed2DExtent.WidthInBlocks > 0 && packed2DExtent.HeightInBlocks > 0);

    var packed3D = new Xbox360PackedMipTailPlanner().Plan(
        Xbox360TextureResourceDimension.Texture3D,
        32, 32, 128, Xbox360TextureResourceFormat.BC1, 7);
    Xbox360PackedMipLevelOffset final3DLevel = packed3D.Levels.Single(level => level.MipLevel == 7);
    Xbox360PackedMipTailExtentReport packed3DExtent =
        new Xbox360PackedMipTailExtentCalculator().Calculate(packed3D);
    Check("3D packed mip planner includes the Xenos Z-slice offset for the smallest levels",
        final3DLevel.IsPacked && final3DLevel.OffsetZInBlocks == 4 &&
        packed3DExtent.IsAssessable && packed3DExtent.DepthInBlocks >= 5);

    Xbox360PackedMipTailPlan alteredPackedOffset = packed2D with
    {
        Levels = packed2D.Levels.Select(level => level.MipLevel == 3
            ? level with { OffsetYInBlocks = level.OffsetYInBlocks + 1 }
            : level).ToArray()
    };
    Xbox360PackedMipTailExtentReport alteredPackedOffsetReport =
        new Xbox360PackedMipTailExtentCalculator().Calculate(alteredPackedOffset);
    Check("Packed mip extent calculator rejects a tampered per-level packed-tail coordinate",
        !alteredPackedOffsetReport.IsAssessable &&
        alteredPackedOffsetReport.Limitation?.Contains("independently regenerated", StringComparison.OrdinalIgnoreCase) == true);
    Xbox360PackedMipTailPlan missingPackedLevel = packed2D with
    {
        Levels = packed2D.Levels.Where(level => level.MipLevel != 5).ToArray()
    };
    Xbox360PackedMipTailExtentReport missingPackedLevelReport =
        new Xbox360PackedMipTailExtentCalculator().Calculate(missingPackedLevel);
    Check("Packed mip extent calculator rejects an incomplete mip chain instead of underestimating its tail",
        !missingPackedLevelReport.IsAssessable &&
        missingPackedLevelReport.Limitation?.Contains("contiguous", StringComparison.OrdinalIgnoreCase) == true);

    var packedAuditor = new Xbox360PackedMipTailStorageAuditor();
    Xbox360PackedMipTailStorageAuditReport underAllocatedTail = packedAuditor.Audit(
        Xbox360TextureResourceDimension.Texture2D,
        256, 128, 1, Xbox360TextureResourceFormat.BC1, 7, 0);
    Check("Packed mip storage audit flags a declared region below the conservative address upper bound",
        underAllocatedTail.IsAssessable && underAllocatedTail.HasPackedMipLevels &&
        !underAllocatedTail.DeclaredRegionCoversAddressUpperBound &&
        underAllocatedTail.Warnings.Count == 1);
    Xbox360PackedMipTailStorageAuditReport adequatelyDeclaredTail = packedAuditor.Audit(
        Xbox360TextureResourceDimension.Texture2D,
        256, 128, 1, Xbox360TextureResourceFormat.BC1, 7,
        underAllocatedTail.RequiredAddressUpperBoundBytes);
    Check("Packed mip storage audit accepts a region meeting its conservative address upper bound",
        adequatelyDeclaredTail.IsAssessable &&
        adequatelyDeclaredTail.DeclaredRegionCoversAddressUpperBound &&
        adequatelyDeclaredTail.Warnings.Count == 0);
    Xbox360PackedMipTailStorageAuditReport noPackedLevels = packedAuditor.Audit(
        Xbox360TextureResourceDimension.Texture2D,
        128, 128, 1, Xbox360TextureResourceFormat.BC1, 2, 0);
    Check("Packed mip storage audit distinguishes mip ranges with no packed levels",
        noPackedLevels.IsAssessable && !noPackedLevels.HasPackedMipLevels &&
        noPackedLevels.DeclaredRegionCoversAddressUpperBound);

    bool packedTailBudgetRejected = false;
    try
    {
        _ = packedAuditor.Audit(
            Xbox360TextureResourceDimension.Texture2D,
            256, 128, 1, Xbox360TextureResourceFormat.BC1, 7,
            Xbox360PackedMipTailStorageAuditor.MaximumDeclaredRegionBytes + 1);
    }
    catch (ArgumentOutOfRangeException) { packedTailBudgetRejected = true; }
    Check("Packed mip storage audit enforces the 512 MiB declared-region safety budget",
        packedTailBudgetRejected);

    bool packedTailCancellationHonored = false;
    using (var packedTailCancellation = new CancellationTokenSource())
    {
        packedTailCancellation.Cancel();
        try
        {
            _ = packedAuditor.Audit(
                Xbox360TextureResourceDimension.Texture2D,
                256, 128, 1, Xbox360TextureResourceFormat.BC1, 7, 4096,
                packedTailCancellation.Token);
        }
        catch (OperationCanceledException) { packedTailCancellationHonored = true; }
    }
    Check("Packed mip storage audit honors cancellation", packedTailCancellationHonored);
}
catch (Exception ex)
{
    Check("Packed mip-tail storage audit integration tests complete", false);
    Console.WriteLine(ex);
}

string texture3DPackageRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio-Texture3DMipPackageTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(texture3DPackageRoot);
try
{
    byte[] linearVolume = Enumerable.Range(0, 2 * 2 * 2 * 4)
        .Select(index => (byte)(index * 7 + 3)).ToArray();
    byte[] tiledVolume = Xbox360Texture3DTiling.Tile3D(
        linearVolume, widthInBlocks: 2, heightInBlocks: 2, depthInBlocks: 2,
        pitchInBlocks: 32, bytesPerBlock: 4);
    string volumeSourcePath = Path.Combine(texture3DPackageRoot, "volume.xenos.bin");
    File.WriteAllBytes(volumeSourcePath, tiledVolume);

    string validPlanPath = Path.Combine(texture3DPackageRoot, "volume-plan.json");
    File.WriteAllText(validPlanPath, JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        levels = new[]
        {
            new
            {
                dataOffset = 0L,
                dataLength = tiledVolume.Length,
                widthInBlocks = 2,
                heightInBlocks = 2,
                depthInBlocks = 2,
                pitchInBlocks = 32,
                bytesPerBlock = 4,
                endianMode = "None"
            }
        }
    }));
    IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> volumePlan =
        new Xbox360Texture3DMipPackagePlanReader().Read(validPlanPath);
    Check("3D mip plan reader accepts an explicitly bounded volume level",
        volumePlan.Count == 1 && volumePlan[0].DepthInBlocks == 2 &&
        volumePlan[0].DataLength == tiledVolume.Length);

    string overlappingPlanPath = Path.Combine(texture3DPackageRoot, "overlapping-volume-plan.json");
    File.WriteAllText(overlappingPlanPath, JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        levels = new[]
        {
            new
            {
                dataOffset = 0L, dataLength = tiledVolume.Length,
                widthInBlocks = 2, heightInBlocks = 2, depthInBlocks = 2,
                pitchInBlocks = 32, bytesPerBlock = 4, endianMode = "None"
            },
            new
            {
                dataOffset = 0L, dataLength = tiledVolume.Length,
                widthInBlocks = 2, heightInBlocks = 2, depthInBlocks = 2,
                pitchInBlocks = 32, bytesPerBlock = 4, endianMode = "None"
            }
        }
    }));
    bool overlappingVolumePlanRejected = false;
    try { _ = new Xbox360Texture3DMipPackagePlanReader().Read(overlappingPlanPath); }
    catch (InvalidDataException) { overlappingVolumePlanRejected = true; }
    Check("3D mip plan reader rejects overlapping source subresource ranges",
        overlappingVolumePlanRejected);

    string volumeOutputDirectory = Path.Combine(texture3DPackageRoot, "volume-package");
    Xbox360TextureMipPackageResult volumePackage =
        new Xbox360Texture3DMipPackageBuilder().Build(
            volumeSourcePath, volumeOutputDirectory, volumePlan);
    Xbox360TextureMipPackageVerificationReport volumeVerification =
        new Xbox360TextureMipPackageVerifier().Verify(
            volumePackage.ManifestPath, volumeSourcePath);
    Check("3D mip package builder publishes a source-verified package",
        volumeVerification.IsValid && volumeVerification.SourceVerified &&
        volumeVerification.ActualSourceBytes == tiledVolume.Length &&
        volumeVerification.ActualSourceSha256 == volumePackage.Manifest.SourceSha256);
    Check("3D mip package payload round-trips to the exact linear volume block order",
        File.ReadAllBytes(volumePackage.TextureDataPath).SequenceEqual(linearVolume) &&
        volumePackage.Manifest.Levels.Single().DepthInBlocks == 2);

    byte[] tamperedVolumePayload = File.ReadAllBytes(volumePackage.TextureDataPath);
    tamperedVolumePayload[0] ^= 0x80;
    File.WriteAllBytes(volumePackage.TextureDataPath, tamperedVolumePayload);
    JsonNode volumeManifestNode = JsonNode.Parse(File.ReadAllText(volumePackage.ManifestPath))!;
    volumeManifestNode["outputSha256"] =
        Convert.ToHexString(SHA256.HashData(tamperedVolumePayload));
    File.WriteAllText(volumePackage.ManifestPath, volumeManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    Xbox360TextureMipPackageVerifier texturePackageVerifier = new();
    Xbox360TextureMipPackageVerificationReport volumeIntegrityOnly =
        texturePackageVerifier.Verify(volumePackage.ManifestPath);
    Xbox360TextureMipPackageVerificationReport volumeSourceAware =
        texturePackageVerifier.Verify(volumePackage.ManifestPath, volumeSourcePath);
    Check("3D source-aware verification rejects a modified finite payload even after its output hash is recalculated",
        volumeIntegrityOnly.IsValid && !volumeSourceAware.IsValid &&
        volumeSourceAware.SourceVerified && !volumeSourceAware.ConversionVerified &&
        volumeSourceAware.Errors.Any(error => error.Contains("differs from the conversion", StringComparison.OrdinalIgnoreCase)));

    byte[] linearSurface = Enumerable.Range(0, 2 * 2 * 4)
        .Select(index => (byte)(index * 11 + 5)).ToArray();
    byte[] tiledSurface = Xbox360TextureTiling.Tile2D(
        linearSurface, widthInBlocks: 2, heightInBlocks: 2,
        pitchInBlocks: 32, bytesPerBlock: 4);
    string surfaceSourcePath = Path.Combine(texture3DPackageRoot, "surface.xenos.bin");
    File.WriteAllBytes(surfaceSourcePath, tiledSurface);
    Xbox360TextureMipLevelDescriptor surfaceLevel = new(
        0, tiledSurface.Length, 2, 2, 32, 4, Xbox360TextureEndianMode.None);
    Xbox360TextureMipPackageResult surfacePackage =
        new Xbox360TextureMipPackageBuilder().Build(
            surfaceSourcePath, Path.Combine(texture3DPackageRoot, "surface-package"),
            new[] { surfaceLevel });
    Xbox360TextureMipPackageVerificationReport surfaceVerification =
        new Xbox360TextureMipPackageVerifier().Verify(
            surfacePackage.ManifestPath, surfaceSourcePath);
    Check("2D mip package builder self-verifies source and payload before publishing",
        surfaceVerification.IsValid && surfaceVerification.SourceVerified &&
        File.ReadAllBytes(surfacePackage.TextureDataPath).SequenceEqual(linearSurface));

    byte[] tamperedSurfacePayload = File.ReadAllBytes(surfacePackage.TextureDataPath);
    tamperedSurfacePayload[0] ^= 0x40;
    File.WriteAllBytes(surfacePackage.TextureDataPath, tamperedSurfacePayload);
    JsonNode surfaceManifestNode = JsonNode.Parse(File.ReadAllText(surfacePackage.ManifestPath))!;
    surfaceManifestNode["outputSha256"] =
        Convert.ToHexString(SHA256.HashData(tamperedSurfacePayload));
    File.WriteAllText(surfacePackage.ManifestPath, surfaceManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    Xbox360TextureMipPackageVerificationReport surfaceIntegrityOnly =
        texturePackageVerifier.Verify(surfacePackage.ManifestPath);
    Xbox360TextureMipPackageVerificationReport surfaceSourceAware =
        texturePackageVerifier.Verify(surfacePackage.ManifestPath, surfaceSourcePath);
    Check("2D source-aware verification rejects a modified payload after its output hash is recalculated",
        surfaceIntegrityOnly.IsValid && !surfaceSourceAware.IsValid &&
        surfaceSourceAware.SourceVerified && !surfaceSourceAware.ConversionVerified);

    string renamedVolumeSourcePath = Path.Combine(texture3DPackageRoot, "renamed-volume.xenos.bin");
    File.WriteAllBytes(renamedVolumeSourcePath, tiledVolume);
    Xbox360TextureMipPackageVerificationReport renamedVolumeSource =
        new Xbox360TextureMipPackageVerifier().Verify(
            volumePackage.ManifestPath, renamedVolumeSourcePath);
    Check("3D mip package source verification rejects an identical-content file with the wrong source filename",
        !renamedVolumeSource.IsValid && !renamedVolumeSource.SourceVerified &&
        renamedVolumeSource.Errors.Any(error => error.Contains("filename", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllBytes(volumeSourcePath, tiledVolume.Select(value => (byte)(value ^ 0x5A)).ToArray());
    Xbox360TextureMipPackageVerificationReport changedVolumeSource =
        new Xbox360TextureMipPackageVerifier().Verify(
            volumePackage.ManifestPath, volumeSourcePath);
    Check("3D mip package source verification rejects a changed original volume",
        !changedVolumeSource.IsValid && !changedVolumeSource.SourceVerified);
}
catch (Exception ex)
{
    Check("Explicit 3D mip package integration tests complete", false);
    Console.WriteLine(ex);
}
finally
{
    try
    {
        FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
            texture3DPackageRoot, "3D texture package test cleanup");
    }
    catch (Exception ex)
    {
        Check("3D texture package test cleanup", false);
        Console.WriteLine(ex);
    }
}

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
