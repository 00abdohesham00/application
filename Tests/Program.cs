using System.Security.Cryptography;
using System.Numerics;
using System.Buffers.Binary;
using System.Text;
using System.Threading;
using System.Windows.Media.Media3D;
using PortingStudio.Models;
using PortingStudio.Services;
using PortingStudio.Core;

int passed = 0, failed = 0;
string temp = Path.Combine(Path.GetTempPath(), "PortingStudioRegression_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    // A source AssetScene with embedded textures obligates both Xenos texture
    // batch stages. Removing both output folders and their reports must still fail.
    string missingAssetSceneXenosRoot = Path.Combine(temp, "missing-assetscene-xenos-stages");
    string missingAssetSceneXenosDirectory = Path.Combine(missingAssetSceneXenosRoot,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(missingAssetSceneXenosDirectory);
    Provenance xenosAuditProvenance = Provenance.Synthetic("readiness-audit fixture");
    var xenosAuditScene = new AssetScene
    {
        Name = "xenos-audit-fixture",
        Textures = new[]
        {
            new TextureAsset("texture:rgba", "rgba", xenosAuditProvenance,
                SurfaceKind.Texture2D, TextureFormat.Rgba8, ColorSpace.Srgb, AlphaMode.None,
                MemoryLayout.Linear, 4, 4, 1, 1,
                new[] { new MipLevel(0, 4, 4, 1, 0, 64) }, new byte[64]),
            new TextureAsset("texture:bc1", "bc1", xenosAuditProvenance,
                SurfaceKind.Texture2D, TextureFormat.Bc1, ColorSpace.Srgb, AlphaMode.None,
                MemoryLayout.Linear, 4, 4, 1, 1,
                new[] { new MipLevel(0, 4, 4, 1, 0, 8) }, new byte[8])
        }
    };
    string xenosAuditScenePath = Path.Combine(missingAssetSceneXenosDirectory,
        "xenos-audit-fixture.assetscene.v1.json");
    File.WriteAllBytes(xenosAuditScenePath, AssetSceneJson.Serialize(xenosAuditScene));
    Xbox360PreparedPackageReadinessReport missingAssetSceneXenosReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(missingAssetSceneXenosRoot);
    Check("Readiness audit detects missing RGBA and BC Xenos stages from embedded AssetScene sources",
        missingAssetSceneXenosReadiness.Findings.Count(finding =>
            finding.Category == "AssetScene Xenos stage completeness" &&
            finding.Status == "FAIL") == 2 &&
        !missingAssetSceneXenosReadiness.IsInternallyConsistent);
    string texturelessAssetSceneRoot = Path.Combine(temp, "textureless-assetscene-no-xenos-required");
    string texturelessAssetSceneDirectory = Path.Combine(texturelessAssetSceneRoot,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(texturelessAssetSceneDirectory);
    File.WriteAllBytes(Path.Combine(texturelessAssetSceneDirectory, "empty.assetscene.v1.json"),
        AssetSceneJson.Serialize(new AssetScene { Name = "textureless-fixture" }));
    Xbox360PreparedPackageReadinessReport texturelessAssetSceneReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(texturelessAssetSceneRoot);
    Check("Readiness audit does not require Xenos texture stages for textureless AssetScenes",
        !texturelessAssetSceneReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos stage completeness"));

    string completeAssetSceneXenosRoot = Path.Combine(temp, "complete-assetscene-xenos-stages");
    string completeAssetSceneXenosDirectory = Path.Combine(completeAssetSceneXenosRoot,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(completeAssetSceneXenosDirectory);
    File.WriteAllBytes(Path.Combine(completeAssetSceneXenosDirectory,
        "xenos-audit-fixture.assetscene.v1.json"), AssetSceneJson.Serialize(xenosAuditScene));
    _ = new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
        completeAssetSceneXenosRoot, Xbox360TextureEndianMode.Swap8In32);
    _ = new PreparedPackageAssetSceneXenosBlockTextureBatchService().Convert(
        completeAssetSceneXenosRoot, Xbox360TextureEndianMode.Swap8In32);
    Xbox360PreparedPackageReadinessReport completeAssetSceneXenosReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(completeAssetSceneXenosRoot);
    Check("Readiness audit accepts independently verified RGBA and BC AssetScene Xenos batches",
        completeAssetSceneXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos texture batch reconciliation" &&
            finding.Status == "PASS") &&
        completeAssetSceneXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos BC texture batch reconciliation" &&
            finding.Status == "PASS") &&
        !completeAssetSceneXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos stage completeness" &&
            finding.Status == "FAIL"));

    // Source-asset readiness report combines the signature inventory and duplicate audit.
    string readinessRoot = Path.Combine(temp, "SourceAssetReadinessFixture");
    Directory.CreateDirectory(readinessRoot);
    byte[] readinessPng = new byte[33];
    new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }.CopyTo(readinessPng, 0);
    BinaryPrimitives.WriteUInt32BigEndian(readinessPng.AsSpan(8, 4), 13);
    "IHDR"u8.CopyTo(readinessPng.AsSpan(12, 4));
    BinaryPrimitives.WriteUInt32BigEndian(readinessPng.AsSpan(16, 4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(readinessPng.AsSpan(20, 4), 1);
    readinessPng[24] = 8;
    readinessPng[25] = 6;
    uint pngCrc = 0xFFFF_FFFF;
    foreach (byte value in readinessPng.AsSpan(12, 17))
    {
        pngCrc ^= value;
        for (int bit = 0; bit < 8; bit++)
            pngCrc = (pngCrc & 1) != 0 ? (pngCrc >> 1) ^ 0xEDB8_8320 : pngCrc >> 1;
    }
    BinaryPrimitives.WriteUInt32BigEndian(readinessPng.AsSpan(29, 4), ~pngCrc);
    string readinessPngA = Path.Combine(readinessRoot, "verified-a.png");
    string readinessPngB = Path.Combine(readinessRoot, "verified-b.png");
    string readinessCandidate = Path.Combine(readinessRoot, "candidate.obj");
    string readinessMalformed = Path.Combine(readinessRoot, "truncated.dds");
    string readinessUnknown = Path.Combine(readinessRoot, "unknown.bin");
    File.WriteAllBytes(readinessPngA, readinessPng);
    File.WriteAllBytes(readinessPngB, readinessPng);
    File.WriteAllText(readinessCandidate, "not parsed as OBJ");
    File.WriteAllBytes(readinessMalformed, Encoding.ASCII.GetBytes("DDS "));
    File.WriteAllBytes(readinessUnknown, new byte[] { 1, 2, 3, 4, 5 });
    SourceAssetInventoryReport readinessInventory =
        new SourceAssetClassifier().ClassifyFiles([
            readinessPngA, readinessPngB, readinessCandidate,
            readinessMalformed, readinessUnknown]);
    string nestedAssetA = Path.Combine(readinessRoot, "level-a", "shared.png");
    string nestedAssetB = Path.Combine(readinessRoot, "level-b", "shared.png");
    Directory.CreateDirectory(Path.GetDirectoryName(nestedAssetA)!);
    Directory.CreateDirectory(Path.GetDirectoryName(nestedAssetB)!);
    File.WriteAllBytes(nestedAssetA, readinessPng);
    File.WriteAllBytes(nestedAssetB, Encoding.ASCII.GetBytes("not a PNG"));
    string outsideRootAsset = Path.Combine(temp, "outside-inventory.png");
    File.WriteAllBytes(outsideRootAsset, readinessPng);
    SourceAssetInventoryReport rootedInventory =
        new SourceAssetClassifier().ClassifyFiles(
            [nestedAssetB, nestedAssetA, outsideRootAsset], readinessRoot);
    Check("Source inventory preserves distinct relative paths for duplicate filenames and excludes outside-root paths",
        rootedInventory.FilesClassified == 2 &&
        rootedInventory.Files.Select(item => item.RelativePath)
            .SequenceEqual(["level-a/shared.png", "level-b/shared.png"], StringComparer.OrdinalIgnoreCase) &&
        rootedInventory.Warnings.Count == 1 &&
        rootedInventory.Files.All(item => !Path.IsPathRooted(item.RelativePath)));

    SourceAssetInventoryReport repeatedPathInventory =
        new SourceAssetClassifier().ClassifyFiles([
            readinessPngA,
            Path.Combine(readinessRoot, ".", Path.GetFileName(readinessPngA))]);
    Check("Source inventory does not count repeated input paths as separate assets",
        repeatedPathInventory.FilesClassified == 1 &&
        repeatedPathInventory.TotalBytes == readinessPng.LongLength &&
        repeatedPathInventory.Warnings.Count == 1);

    SourceAssetDuplicateAuditReport readinessDuplicates =
        new SourceAssetDuplicateAnalyzer().Analyze([
            readinessPngA, readinessPngB]);
    SourceAssetReadinessReport readiness =
        new SourceAssetReadinessReportBuilder().Build(
            readinessInventory, readinessDuplicates);
    string readinessKtx2 = Path.Combine(readinessRoot, "verified.ktx2");
    byte[] ktx2Header = new byte[145];
    new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(ktx2Header, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(12, 4), 37);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(16, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(20, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(24, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(36, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(40, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(48, 4), 128);
    BinaryPrimitives.WriteUInt32LittleEndian(ktx2Header.AsSpan(52, 4), 8);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(80, 8), 136);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(88, 8), 1);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(96, 8), 1);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(104, 8), 144);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(112, 8), 1);
    BinaryPrimitives.WriteUInt64LittleEndian(ktx2Header.AsSpan(120, 8), 1);
    File.WriteAllBytes(readinessKtx2, ktx2Header);
    string zeroLevelKtx2 = Path.Combine(readinessRoot, "zero-level.ktx2");
    byte[] zeroLevelKtx2Header = (byte[])ktx2Header.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(zeroLevelKtx2Header.AsSpan(40, 4), 0);
    File.WriteAllBytes(zeroLevelKtx2, zeroLevelKtx2Header);
    SourceAssetClassification zeroLevelKtx2Classification = new SourceAssetClassifier().Classify(zeroLevelKtx2);
    Check("Source asset classifier honors KTX2 zero levelCount base-level semantics",
        zeroLevelKtx2Classification.Kind == SourceAssetKind.Ktx2Texture &&
        zeroLevelKtx2Classification.Evidence == SourceAssetEvidence.SignatureVerified);
    string nonSquareCubemapKtx2 = Path.Combine(readinessRoot, "non-square-cubemap.ktx2");
    byte[] nonSquareCubemapHeader = (byte[])ktx2Header.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(nonSquareCubemapHeader.AsSpan(24, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(nonSquareCubemapHeader.AsSpan(36, 4), 6);
    File.WriteAllBytes(nonSquareCubemapKtx2, nonSquareCubemapHeader);
    SourceAssetClassification nonSquareCubemapClassification =
        new SourceAssetClassifier().Classify(nonSquareCubemapKtx2);
    Check("Source asset classifier rejects non-square KTX2 cubemaps",
        nonSquareCubemapClassification.Evidence == SourceAssetEvidence.MalformedSignature);

    string invalidArray3dKtx2 = Path.Combine(readinessRoot, "array-3d.ktx2");
    byte[] invalidArray3dHeader = (byte[])ktx2Header.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidArray3dHeader.AsSpan(28, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(invalidArray3dHeader.AsSpan(32, 4), 1);
    File.WriteAllBytes(invalidArray3dKtx2, invalidArray3dHeader);
    SourceAssetClassification invalidArray3dClassification =
        new SourceAssetClassifier().Classify(invalidArray3dKtx2);
    Check("Source asset classifier rejects KTX2 3D textures with array layers",
        invalidArray3dClassification.Evidence == SourceAssetEvidence.MalformedSignature);

    SourceAssetClassification ktx2Classification = new SourceAssetClassifier().Classify(readinessKtx2);
    Check("Source asset classifier recognizes KTX2 identifier with minimum header length",
        ktx2Classification.Kind == SourceAssetKind.Ktx2Texture &&
        ktx2Classification.Evidence == SourceAssetEvidence.SignatureVerified);
    string mislabeledKtx2 = Path.Combine(readinessRoot, "mislabeled.bin");
    File.WriteAllBytes(mislabeledKtx2, ktx2Header);
    SourceAssetClassification mismatchKtx2 = new SourceAssetClassifier().Classify(mislabeledKtx2);
    Check("Source asset classifier preserves KTX2 signature evidence when extension mismatches",
        mismatchKtx2.Kind == SourceAssetKind.Ktx2Texture &&
        mismatchKtx2.Evidence == SourceAssetEvidence.SignatureExtensionMismatch);
    string verifiedBmp = Path.Combine(readinessRoot, "verified.bmp");
    byte[] sourceBmpHeader = new byte[26];
    sourceBmpHeader[0] = 0x42; sourceBmpHeader[1] = 0x4D;
    BinaryPrimitives.WriteUInt32LittleEndian(sourceBmpHeader.AsSpan(2, 4), 26);
    BinaryPrimitives.WriteUInt32LittleEndian(sourceBmpHeader.AsSpan(10, 4), 26);
    BinaryPrimitives.WriteUInt32LittleEndian(sourceBmpHeader.AsSpan(14, 4), 12);
    File.WriteAllBytes(verifiedBmp, sourceBmpHeader);
    string bmpPixelOffsetInsideHeader = Path.Combine(readinessRoot, "bmp-offset-inside-header.bmp");
    byte[] bmpOffsetHeader = (byte[])sourceBmpHeader.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(bmpOffsetHeader.AsSpan(10, 4), 14);
    File.WriteAllBytes(bmpPixelOffsetInsideHeader, bmpOffsetHeader);
    SourceAssetClassification bmpOffsetClassification = new SourceAssetClassifier().Classify(bmpPixelOffsetInsideHeader);
    Check("Source asset classifier rejects BMP pixel offsets inside the DIB header",
        bmpOffsetClassification.Evidence == SourceAssetEvidence.MalformedSignature);
    SourceAssetClassification bmpClassification = new SourceAssetClassifier().Classify(verifiedBmp);
    string invalidBmp = Path.Combine(readinessRoot, "invalid.bmp");
    byte[] invalidBmpHeader = new byte[26];
    invalidBmpHeader[0] = 0x42; invalidBmpHeader[1] = 0x4D;
    BinaryPrimitives.WriteUInt32LittleEndian(invalidBmpHeader.AsSpan(2, 4), 10);
    File.WriteAllBytes(invalidBmp, invalidBmpHeader);
    SourceAssetClassification invalidBmpClassification = new SourceAssetClassifier().Classify(invalidBmp);
    Check("Source asset classifier rejects impossible BMP declared length",
        invalidBmpClassification.Evidence == SourceAssetEvidence.MalformedSignature);

    Check("Source asset classifier recognizes BMP file header",
        bmpClassification.Kind == SourceAssetKind.BmpTexture &&
        bmpClassification.Evidence == SourceAssetEvidence.SignatureVerified);
    string tgaExtensionCandidate = Path.Combine(readinessRoot, "palette-texture.tga");
    File.WriteAllBytes(tgaExtensionCandidate, new byte[18]);
    SourceAssetClassification tgaCandidateClassification =
        new SourceAssetClassifier().Classify(tgaExtensionCandidate);
    Check("Source asset classifier reports TGA by extension as an unverified candidate",
        tgaCandidateClassification.Kind == SourceAssetKind.TgaTexture &&
        tgaCandidateClassification.Evidence == SourceAssetEvidence.ExtensionCandidate);
    string verifiedTiff = Path.Combine(readinessRoot, "verified.tif");
    File.WriteAllBytes(verifiedTiff, new byte[] { 0x49, 0x49, 42, 0, 8, 0, 0, 0, 0, 0 });
    SourceAssetClassification tiffClassification = new SourceAssetClassifier().Classify(verifiedTiff);
    Check("Source asset classifier recognizes little-endian TIFF identifier",
        tiffClassification.Kind == SourceAssetKind.TiffTexture &&
        tiffClassification.Evidence == SourceAssetEvidence.SignatureVerified);
    string classicTiffWrongVariantExtension = Path.Combine(readinessRoot, "classic-tiff.btf");
    File.WriteAllBytes(classicTiffWrongVariantExtension,
        new byte[] { 0x49, 0x49, 42, 0, 8, 0, 0, 0, 0, 0 });
    SourceAssetClassification classicTiffWrongVariantClassification =
        new SourceAssetClassifier().Classify(classicTiffWrongVariantExtension);
    Check("Source asset classifier flags classic TIFF content using a BigTIFF-only extension",
        classicTiffWrongVariantClassification.FormatId == "tiff" &&
        classicTiffWrongVariantClassification.Evidence == SourceAssetEvidence.SignatureExtensionMismatch);

    string verifiedBigEndianTiff = Path.Combine(readinessRoot, "verified-big-endian.tiff");
    File.WriteAllBytes(verifiedBigEndianTiff,
        new byte[] { 0x4D, 0x4D, 0, 42, 0, 0, 0, 8, 0, 0 });
    SourceAssetClassification bigEndianTiffClassification =
        new SourceAssetClassifier().Classify(verifiedBigEndianTiff);
    Check("Source asset classifier recognizes big-endian classic TIFF",
        bigEndianTiffClassification.Kind == SourceAssetKind.TiffTexture &&
        bigEndianTiffClassification.FormatId == "tiff" &&
        bigEndianTiffClassification.Evidence == SourceAssetEvidence.SignatureVerified);
    string truncatedTiff = Path.Combine(readinessRoot, "truncated-tiff.tif");
    File.WriteAllBytes(truncatedTiff, new byte[] { 0x49, 0x49, 42 });
    SourceAssetClassification truncatedTiffClassification =
        new SourceAssetClassifier().Classify(truncatedTiff);
    Check("Source asset classifier flags truncated TIFF byte-order/magic prefixes",
        truncatedTiffClassification.Evidence == SourceAssetEvidence.MalformedSignature);


    string malformedClassicTiff = Path.Combine(readinessRoot, "malformed-classic-ifd.tif");
    byte[] malformedClassicTiffHeader =
        new byte[] { 0x49, 0x49, 42, 0, 0xFF, 0xFF, 0xFF, 0x7F, 0, 0 };
    File.WriteAllBytes(malformedClassicTiff, malformedClassicTiffHeader);
    SourceAssetClassification malformedClassicTiffClassification =
        new SourceAssetClassifier().Classify(malformedClassicTiff);
    Check("Source asset classifier rejects classic TIFF first-IFD offsets outside the file",
        malformedClassicTiffClassification.Evidence == SourceAssetEvidence.MalformedSignature);

    string bigTiffLittle = Path.Combine(readinessRoot, "verified-little-bigtiff.tif");
    byte[] bigTiffLittleHeader = new byte[24];
    new byte[] { 0x49, 0x49, 43, 0, 8, 0, 0, 0 }.CopyTo(bigTiffLittleHeader, 0);
    BinaryPrimitives.WriteUInt64LittleEndian(bigTiffLittleHeader.AsSpan(8, 8), 16);
    File.WriteAllBytes(bigTiffLittle, bigTiffLittleHeader);
    SourceAssetClassification bigTiffLittleClassification = new SourceAssetClassifier().Classify(bigTiffLittle);
    Check("Source asset classifier recognizes little-endian BigTIFF",
        bigTiffLittleClassification.Kind == SourceAssetKind.TiffTexture &&
        bigTiffLittleClassification.FormatId == "bigtiff" &&
        bigTiffLittleClassification.Evidence == SourceAssetEvidence.SignatureVerified);
    string invalidBigTiffOffsetSize = Path.Combine(readinessRoot, "invalid-bigtiff-offset-size.btf");
    byte[] invalidOffsetSizeHeader = (byte[])bigTiffLittleHeader.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(invalidOffsetSizeHeader.AsSpan(4, 2), 4);
    File.WriteAllBytes(invalidBigTiffOffsetSize, invalidOffsetSizeHeader);
    SourceAssetClassification invalidOffsetSizeClassification =
        new SourceAssetClassifier().Classify(invalidBigTiffOffsetSize);
    Check("Source asset classifier rejects BigTIFF offset-size values other than eight",
        invalidOffsetSizeClassification.Evidence == SourceAssetEvidence.MalformedSignature);

    string invalidBigTiffReserved = Path.Combine(readinessRoot, "invalid-bigtiff-reserved.btf");
    byte[] invalidReservedHeader = (byte[])bigTiffLittleHeader.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(invalidReservedHeader.AsSpan(6, 2), 1);
    File.WriteAllBytes(invalidBigTiffReserved, invalidReservedHeader);
    SourceAssetClassification invalidReservedClassification =
        new SourceAssetClassifier().Classify(invalidBigTiffReserved);
    Check("Source asset classifier rejects nonzero BigTIFF reserved fields",
        invalidReservedClassification.Evidence == SourceAssetEvidence.MalformedSignature);


    string bigTiffBig = Path.Combine(readinessRoot, "verified-big-bigtiff.btf");
    byte[] bigTiffBigHeader = new byte[24];
    new byte[] { 0x4D, 0x4D, 0, 43, 0, 8, 0, 0 }.CopyTo(bigTiffBigHeader, 0);
    BinaryPrimitives.WriteUInt64BigEndian(bigTiffBigHeader.AsSpan(8, 8), 16);
    File.WriteAllBytes(bigTiffBig, bigTiffBigHeader);
    SourceAssetClassification bigTiffBigClassification = new SourceAssetClassifier().Classify(bigTiffBig);
    Check("Source asset classifier recognizes big-endian BigTIFF",
        bigTiffBigClassification.Kind == SourceAssetKind.TiffTexture &&
        bigTiffBigClassification.FormatId == "bigtiff" &&
        bigTiffBigClassification.Evidence == SourceAssetEvidence.SignatureVerified);
    string bigTiffExtensionCandidate = Path.Combine(readinessRoot, "unverified-big-tiff.tf8");
    File.WriteAllText(bigTiffExtensionCandidate, "not a TIFF header");
    SourceAssetClassification bigTiffExtensionClassification =
        new SourceAssetClassifier().Classify(bigTiffExtensionCandidate);
    Check("Source asset classifier treats .tf8 as a BigTIFF candidate without a verified signature",
        bigTiffExtensionClassification.Kind == SourceAssetKind.TiffTexture &&
        bigTiffExtensionClassification.Evidence == SourceAssetEvidence.ExtensionCandidate);

    string malformedTiff = Path.Combine(readinessRoot, "malformed-ifd-offset.tif");
    byte[] malformedTiffHeader = (byte[])bigTiffLittleHeader.Clone();
    BinaryPrimitives.WriteUInt64LittleEndian(malformedTiffHeader.AsSpan(8, 8), 0xFFFFFFFFFFFFFFF0);
    File.WriteAllBytes(malformedTiff, malformedTiffHeader);
    SourceAssetClassification malformedTiffClassification = new SourceAssetClassifier().Classify(malformedTiff);
    Check("Source asset classifier rejects BigTIFF first-IFD offsets outside the file",
        malformedTiffClassification.Evidence == SourceAssetEvidence.MalformedSignature);
    string excessiveMipKtx2 = Path.Combine(readinessRoot, "excessive-mips.ktx2");
    byte[] excessiveMipHeader = new byte[209];
    Array.Copy(ktx2Header, excessiveMipHeader, 80);
    BinaryPrimitives.WriteUInt32LittleEndian(excessiveMipHeader.AsSpan(40, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(excessiveMipHeader.AsSpan(48, 4), 176);
    BinaryPrimitives.WriteUInt32LittleEndian(excessiveMipHeader.AsSpan(52, 4), 8);
    for (int mip = 0; mip < 4; mip++)
    {
        int indexOffset = 80 + (mip * 24);
        BinaryPrimitives.WriteUInt64LittleEndian(excessiveMipHeader.AsSpan(indexOffset, 8), (ulong)(184 + (mip * 8)));
        BinaryPrimitives.WriteUInt64LittleEndian(excessiveMipHeader.AsSpan(indexOffset + 8, 8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(excessiveMipHeader.AsSpan(indexOffset + 16, 8), 1);
    }
    File.WriteAllBytes(excessiveMipKtx2, excessiveMipHeader);
    SourceAssetClassification excessiveMipClassification = new SourceAssetClassifier().Classify(excessiveMipKtx2);
    Check("Source asset classifier rejects more KTX2 levels than the dimensions permit",
        excessiveMipClassification.Evidence == SourceAssetEvidence.MalformedSignature);
    string invalidKtx2 = Path.Combine(readinessRoot, "invalid-metadata.ktx2");
    byte[] invalidKtx2Header = (byte[])ktx2Header.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidKtx2Header.AsSpan(48, 4), 80);
    BinaryPrimitives.WriteUInt32LittleEndian(invalidKtx2Header.AsSpan(52, 4), 1000);
    File.WriteAllBytes(invalidKtx2, invalidKtx2Header);
    SourceAssetClassification invalidKtx2Classification = new SourceAssetClassifier().Classify(invalidKtx2);
    Check("Source asset classifier rejects KTX2 metadata ranges outside the file",
        invalidKtx2Classification.Evidence == SourceAssetEvidence.MalformedSignature);
    string overlappingKtx2 = Path.Combine(readinessRoot, "overlapping-level.ktx2");
    byte[] overlappingKtx2Header = (byte[])ktx2Header.Clone();
    BinaryPrimitives.WriteUInt64LittleEndian(overlappingKtx2Header.AsSpan(80, 8), 104);
    File.WriteAllBytes(overlappingKtx2, overlappingKtx2Header);
    SourceAssetClassification overlappingKtx2Classification = new SourceAssetClassifier().Classify(overlappingKtx2);
    Check("Source asset classifier rejects KTX2 level data overlapping metadata",
        overlappingKtx2Classification.Evidence == SourceAssetEvidence.MalformedSignature);
    string truncatedKtx2 = Path.Combine(readinessRoot, "truncated.ktx2");
    File.WriteAllBytes(truncatedKtx2, ktx2Header[..32]);
    SourceAssetClassification shortKtx2 = new SourceAssetClassifier().Classify(truncatedKtx2);
    Check("Source asset classifier rejects truncated KTX2 header as verified content",
        shortKtx2.Evidence == SourceAssetEvidence.MalformedSignature);

    Check("Source asset readiness report classifies verified, candidate, malformed and unknown files",
        readiness.FilesReviewed == 5 &&
        readiness.SignatureVerifiedCount == 2 &&
        readiness.CandidateCount == 1 &&
        readiness.MalformedCount == 1 &&
        readiness.UnknownCount == 1);
    Check("Source asset readiness report recommends the integrated PNG structural inspector",
        readiness.Items.Where(item => item.Kind == SourceAssetKind.PngTexture)
            .All(item => item.NextStep.Contains("PngStructuralInspector", StringComparison.Ordinal)));
    Check("Source asset readiness report recommends the integrated OBJ structural inspector for extension candidates",
        readiness.Items.Where(item => item.Kind == SourceAssetKind.ObjMeshCandidate)
            .All(item => item.NextStep.Contains("ObjModelInspector", StringComparison.Ordinal)));
    Check("Source asset readiness report carries byte-identical duplicate groups without guessing filename identity",
        readiness.DuplicateGroupCount == 1 &&
        readiness.FilesInDuplicateGroups == 2 &&
        readiness.DuplicateGroups[0].Files.Count == 2);
    SourceAssetReadinessReport rootedReadiness = new SourceAssetReadinessReportBuilder().Build(
        rootedInventory,
        new SourceAssetDuplicateAnalyzer().Analyze([nestedAssetA, nestedAssetB]));
    Check("Source asset readiness report preserves root-relative paths for same-named files",
        rootedReadiness.Items.Select(item => item.RelativePath).OrderBy(path => path, StringComparer.Ordinal)
            .SequenceEqual(new[] { "level-a/shared.png", "level-b/shared.png" }));
    bool inconsistentDuplicateAuditRejected = false;
    try
    {
        new SourceAssetReadinessReportBuilder().Build(
            readinessInventory,
            readinessDuplicates with
            {
                DuplicateGroups = [readinessDuplicates.DuplicateGroups[0] with
                {
                    Sha256 = "not-a-sha256-digest"
                }]
            });
    }
    catch (InvalidDataException) { inconsistentDuplicateAuditRejected = true; }
    Check("Source asset readiness report rejects malformed duplicate-audit digests",
        inconsistentDuplicateAuditRejected);
    Check("Source asset readiness report explains next steps and non-conversion limitations",
        readiness.Items.All(item => !string.IsNullOrWhiteSpace(item.NextStep)) &&
        readiness.Limitations.Any(item => item.Contains("not a conversion approval", StringComparison.OrdinalIgnoreCase)) &&
        readiness.Limitations.Any(item => item.Contains("XEX", StringComparison.OrdinalIgnoreCase)));
    using (var preCancelledReadinessBuild = new CancellationTokenSource())
    {
        preCancelledReadinessBuild.Cancel();
        bool observed = false;
        try
        {
            new SourceAssetReadinessReportBuilder().Build(
                readinessInventory, readinessDuplicates, preCancelledReadinessBuild.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("Source asset readiness report observes cancellation before processing", observed);
    }
    bool inconsistentReadinessInventoryRejected = false;
    try
    {
        new SourceAssetReadinessReportBuilder().Build(
            readinessInventory with { FilesClassified = readinessInventory.FilesClassified + 1 },
            readinessDuplicates);
    }
    catch (InvalidDataException) { inconsistentReadinessInventoryRejected = true; }
    Check("Source asset readiness report rejects inconsistent inventory totals",
        inconsistentReadinessInventoryRejected);
    bool inconsistentInventoryBytesRejected = false;
    try
    {
        new SourceAssetReadinessReportBuilder().Build(
            readinessInventory with { TotalBytes = readinessInventory.TotalBytes + 1 },
            readinessDuplicates);
    }
    catch (InvalidDataException) { inconsistentInventoryBytesRejected = true; }
    Check("Source asset readiness report rejects inconsistent inventory byte totals",
        inconsistentInventoryBytesRejected);
    bool inconsistentInventoryKindCountsRejected = false;
    try
    {
        new SourceAssetReadinessReportBuilder().Build(
            readinessInventory with { KindCounts = new Dictionary<SourceAssetKind, int>() },
            readinessDuplicates);
    }
    catch (InvalidDataException) { inconsistentInventoryKindCountsRejected = true; }
    Check("Source asset readiness report rejects inconsistent per-format counts",
        inconsistentInventoryKindCountsRejected);

    using (var preCancelledObjLoad = new CancellationTokenSource())
    {
        preCancelledObjLoad.Cancel();
        bool objCancellationObserved = false;
        try
        {
            new ObjMeshLoader().Load(Path.Combine(temp, "not-opened.obj"), preCancelledObjLoad.Token);
        }
        catch (OperationCanceledException) { objCancellationObserved = true; }
        Check("OBJ import observes cancellation before opening the source file", objCancellationObserved);
    }

    using (var preCancelledMaterialLoad = new CancellationTokenSource())
    {
        preCancelledMaterialLoad.Cancel();
        bool materialCancellationObserved = false;
        try
        {
            new ObjMaterialLoader().Load(Array.Empty<string>(), cancellationToken: preCancelledMaterialLoad.Token);
        }
        catch (OperationCanceledException) { materialCancellationObserved = true; }
        Check("MTL import observes cancellation before processing material libraries", materialCancellationObserved);
    }
    using (var preCancelledShaderPlan = new CancellationTokenSource())
    {
        preCancelledShaderPlan.Cancel();
        bool observed = false;
        try { new MaterialShaderTranslationPlanner().CreateAndWrite(Array.Empty<ConvertedMaterialDescription>(), Path.Combine(temp, "shader-plan.json"), preCancelledShaderPlan.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Material shader planning observes cancellation before processing", observed);
    }
    using (var preCancelledShaderAnalysis = new CancellationTokenSource())
    {
        preCancelledShaderAnalysis.Cancel();
        bool observed = false;
        try { new MaterialShaderFeatureAnalyzer().Analyze(Array.Empty<ConvertedMaterialDescription>(), preCancelledShaderAnalysis.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Material shader feature analysis observes cancellation before processing", observed);
    }
    using (var preCancelledDdsInspection = new CancellationTokenSource())
    {
        preCancelledDdsInspection.Cancel();
        bool observed = false;
        try { new DdsTextureInspector().Inspect(Path.Combine(temp, "not-opened.dds"), preCancelledDdsInspection.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("DDS metadata inspection observes cancellation before opening the source", observed);
    }
    using (var preCancelledLinearDdsDecode = new CancellationTokenSource())
    {
        preCancelledLinearDdsDecode.Cancel();
        bool observed = false;
        try { new DdsLinearDecoder().DecodeTopMip(Path.Combine(temp, "not-opened-linear.dds"), preCancelledLinearDdsDecode.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Linear DDS decoding observes cancellation before opening the source", observed);
    }
    foreach (var fixture in new[]
    {
        (Format: 61u, Pitch: 2u, Payload: new byte[] { 37, 91 }, Expected: new byte[] { 37, 37, 37, 255, 91, 91, 91, 255 }, Name: "R8_UNORM"),
        (Format: 56u, Pitch: 4u, Payload: new byte[] { 0x00, 0x80, 0xFF, 0xFF }, Expected: new byte[] { 128, 128, 128, 255, 255, 255, 255, 255 }, Name: "R16_UNORM"),
        (Format: 35u, Pitch: 8u, Payload: new byte[] { 0x00, 0x80, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x40 }, Expected: new byte[] { 128, 255, 0, 255, 0, 64, 0, 255 }, Name: "R16G16_UNORM"),
        (Format: 11u, Pitch: 16u, Payload: new byte[] { 0x00, 0x80, 0xFF, 0xFF, 0x00, 0x40, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x20, 0x00, 0x80 }, Expected: new byte[] { 128, 255, 64, 255, 255, 0, 32, 128 }, Name: "R16G16B16A16_UNORM"),
        (Format: 10u, Pitch: 16u, Payload: new byte[] { 0x00, 0x38, 0x00, 0x3C, 0x00, 0x34, 0x00, 0x3C, 0x00, 0x40, 0x00, 0xBC, 0x00, 0x7E, 0x00, 0x38 }, Expected: new byte[] { 128, 255, 64, 255, 255, 0, 0, 128 }, Name: "R16G16B16A16_FLOAT"),
        (Format: 49u, Pitch: 4u, Payload: new byte[] { 17, 83, 29, 101 }, Expected: new byte[] { 17, 83, 0, 255, 29, 101, 0, 255 }, Name: "R8G8_UNORM"),
        (Format: 85u, Pitch: 4u, Payload: new byte[] { 0x00, 0xF8, 0xE0, 0x07 }, Expected: new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, Name: "B5G6R5_UNORM"),
        (Format: 86u, Pitch: 4u, Payload: new byte[] { 0x1F, 0x00, 0xFF, 0xFF }, Expected: new byte[] { 255, 0, 0, 0, 255, 255, 255, 255 }, Name: "B5G5R5A1_UNORM"),
        (Format: 28u, Pitch: 8u, Payload: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Expected: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Name: "R8G8B8A8_UNORM"),
        (Format: 29u, Pitch: 8u, Payload: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Expected: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Name: "R8G8B8A8_UNORM_SRGB"),
        (Format: 87u, Pitch: 8u, Payload: new byte[] { 3, 2, 1, 4, 7, 6, 5, 8 }, Expected: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Name: "B8G8R8A8_UNORM"),
        (Format: 91u, Pitch: 8u, Payload: new byte[] { 3, 2, 1, 4, 7, 6, 5, 8 }, Expected: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Name: "B8G8R8A8_UNORM_SRGB"),
        (Format: 24u, Pitch: 8u, Payload: new byte[] { 0xFF, 0x03, 0x08, 0xC0, 0, 0, 0, 0 }, Expected: new byte[] { 255, 128, 0, 255, 0, 0, 0, 0 }, Name: "R10G10B10A2_UNORM"),
        (Format: 88u, Pitch: 8u, Payload: new byte[] { 3, 17, 29, 0, 31, 47, 59, 1 }, Expected: new byte[] { 29, 17, 3, 255, 59, 47, 31, 255 }, Name: "B8G8R8X8_UNORM"),
        (Format: 93u, Pitch: 8u, Payload: new byte[] { 7, 19, 31, 0, 37, 49, 61, 1 }, Expected: new byte[] { 31, 19, 7, 255, 61, 49, 37, 255 }, Name: "B8G8R8X8_UNORM_SRGB")
    })
    {
        byte[] dds = new byte[148 + fixture.Payload.Length];
        Encoding.ASCII.GetBytes("DDS ").CopyTo(dds, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(8), 0x100F);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(20), fixture.Pitch);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(80), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(84), 0x30315844); // DX10
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(128), fixture.Format);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(132), 3); // 2D
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(140), 1);
        fixture.Payload.CopyTo(dds, 148);
        string ddsPath = Path.Combine(temp, $"linear-{fixture.Format}.dds");
        File.WriteAllBytes(ddsPath, dds);
        DdsTextureInspectionReport inspection = new DdsTextureInspector().Inspect(ddsPath);
        DdsLinearDecodedTexture decoded = new DdsLinearDecoder().DecodeTopMip(ddsPath);
        Check($"DDS inspector recognizes DXGI {fixture.Name}", inspection.PixelFormat.Contains(fixture.Name, StringComparison.OrdinalIgnoreCase));
        Check($"DDS decoder expands DXGI {fixture.Name} into RGBA", decoded.Width == 2 && decoded.Height == 1 && decoded.RgbaPixels.SequenceEqual(fixture.Expected));
    }

    {
        byte[] opaqueAlphaDds = new byte[152];
        "DDS "u8.CopyTo(opaqueAlphaDds);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(8), 0x100F);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(80), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(84), 0x30315844);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(128), 28);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(132), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(140), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueAlphaDds.AsSpan(144), 3);
        opaqueAlphaDds[148] = 10;
        opaqueAlphaDds[149] = 20;
        opaqueAlphaDds[150] = 30;
        opaqueAlphaDds[151] = 0;
        string opaqueAlphaPath = Path.Combine(temp, "dx10-opaque-alpha.dds");
        File.WriteAllBytes(opaqueAlphaPath, opaqueAlphaDds);
        DdsTextureInspectionReport opaqueInspection = new DdsTextureInspector().Inspect(opaqueAlphaPath);
        DdsLinearDecodedTexture opaqueDecoded = new DdsLinearDecoder().DecodeTopMip(opaqueAlphaPath);
        Check("DDS opaque alpha metadata is surfaced by the inspector",
            opaqueInspection.Warnings.Any(w => w.Contains("opaque alpha", StringComparison.OrdinalIgnoreCase)));
        Check("DDS opaque alpha mode forces decoded preview alpha to 255",
            opaqueDecoded.RgbaPixels.SequenceEqual(new byte[] { 10, 20, 30, 255 }));

        byte[] premultipliedAlphaDds = opaqueAlphaDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(premultipliedAlphaDds.AsSpan(144), 2);
        string premultipliedAlphaPath = Path.Combine(temp, "dx10-premultiplied-alpha.dds");
        File.WriteAllBytes(premultipliedAlphaPath, premultipliedAlphaDds);
        DdsTextureInspectionReport premultipliedInspection = new DdsTextureInspector().Inspect(premultipliedAlphaPath);
        Check("DDS premultiplied alpha metadata is explicitly disclosed",
            premultipliedInspection.Warnings.Any(w => w.Contains("premultiplied", StringComparison.OrdinalIgnoreCase)));

        byte[] customAlphaDds = opaqueAlphaDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(customAlphaDds.AsSpan(144), 4);
        string customAlphaPath = Path.Combine(temp, "dx10-custom-alpha.dds");
        File.WriteAllBytes(customAlphaPath, customAlphaDds);
        DdsTextureInspectionReport customInspection = new DdsTextureInspector().Inspect(customAlphaPath);
        Check("DDS custom alpha metadata is explicitly disclosed",
            customInspection.Warnings.Any(w => w.Contains("custom alpha", StringComparison.OrdinalIgnoreCase)));

        byte[] invalidAlphaDds = opaqueAlphaDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(invalidAlphaDds.AsSpan(144), 8);
        string invalidAlphaPath = Path.Combine(temp, "dx10-invalid-alpha.dds");
        File.WriteAllBytes(invalidAlphaPath, invalidAlphaDds);
        bool invalidAlphaRejected = false;
        try { _ = new DdsTextureInspector().Inspect(invalidAlphaPath); }
        catch (InvalidDataException) { invalidAlphaRejected = true; }
        Check("DDS inspector rejects reserved DX10 alpha-mode bits", invalidAlphaRejected);
    }

    foreach (var compressedFormat in new[]
    {
        (Format: 70u, Name: "BC1_TYPELESS", Bytes: 8),
        (Format: 71u, Name: "BC1_UNORM", Bytes: 8),
        (Format: 72u, Name: "BC1_UNORM_SRGB", Bytes: 8),
        (Format: 73u, Name: "BC2_TYPELESS", Bytes: 16),
        (Format: 74u, Name: "BC2_UNORM", Bytes: 16),
        (Format: 75u, Name: "BC2_UNORM_SRGB", Bytes: 16),
        (Format: 76u, Name: "BC3_TYPELESS", Bytes: 16),
        (Format: 77u, Name: "BC3_UNORM", Bytes: 16),
        (Format: 78u, Name: "BC3_UNORM_SRGB", Bytes: 16),
        (Format: 79u, Name: "BC4_TYPELESS", Bytes: 8),
        (Format: 80u, Name: "BC4_UNORM", Bytes: 8),
        (Format: 81u, Name: "BC4_SNORM", Bytes: 8),
        (Format: 82u, Name: "BC5_TYPELESS", Bytes: 16),
        (Format: 83u, Name: "BC5_UNORM", Bytes: 16),
        (Format: 84u, Name: "BC5_SNORM", Bytes: 16),
        (Format: 94u, Name: "BC6H_TYPELESS", Bytes: 16),
        (Format: 95u, Name: "BC6H_UF16", Bytes: 16),
        (Format: 96u, Name: "BC6H_SF16", Bytes: 16),
        (Format: 97u, Name: "BC7_TYPELESS", Bytes: 16),
        (Format: 98u, Name: "BC7_UNORM", Bytes: 16),
        (Format: 99u, Name: "BC7_UNORM_SRGB", Bytes: 16)
    })
    {
        byte[] dds = new byte[148 + compressedFormat.Bytes];
        "DDS "u8.CopyTo(dds);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(8), 0x100F);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(80), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(84), 0x30315844);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(128), compressedFormat.Format);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(132), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(140), 1);
        string path = Path.Combine(temp, $"compressed-{compressedFormat.Format}.dds");
        File.WriteAllBytes(path, dds);
        DdsTextureInspectionReport inspection = new DdsTextureInspector().Inspect(path);
        Check($"DDS inspector distinguishes DXGI {compressedFormat.Name}",
            inspection.PixelFormat.Contains(compressedFormat.Name, StringComparison.OrdinalIgnoreCase) &&
            inspection.IsBlockCompressed);
        if (compressedFormat.Name.EndsWith("_TYPELESS", StringComparison.Ordinal))
            Check($"DDS inspector warns that {compressedFormat.Name} needs a concrete view format",
                inspection.Warnings.Any(w => w.Contains("typeless", StringComparison.OrdinalIgnoreCase)));
        if (compressedFormat.Name.StartsWith("BC6H", StringComparison.Ordinal) ||
            compressedFormat.Name.StartsWith("BC7", StringComparison.Ordinal))
            Check($"DDS inspector discloses missing {compressedFormat.Name} preview decoding",
                inspection.Warnings.Any(w => w.Contains("pixel decoding is not currently supported", StringComparison.OrdinalIgnoreCase)));
    }

    using (var preCancelledTtGameAnalysis = new CancellationTokenSource())
    {
        preCancelledTtGameAnalysis.Cancel();
        bool observed = false;
        try
        {
            await new TtGamesGameAnalyzer().AnalyzeAsync(
                Path.Combine(temp, "not-opened-game-folder"),
                preCancelledTtGameAnalysis.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("TT Games analysis observes cancellation before checking the selected folder", observed);
    }
    using (var preCancelledPkgInspection = new CancellationTokenSource())
    {
        preCancelledPkgInspection.Cancel();
        bool observed = false;
        try { new Ps4PkgHeaderInspector().Inspect(Path.Combine(temp, "not-opened.pkg"), preCancelledPkgInspection.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("PS4 PKG inspection observes cancellation before opening the source", observed);
    }
    using (var preCancelledSfoInspection = new CancellationTokenSource())
    {
        preCancelledSfoInspection.Cancel();
        bool observed = false;
        try { new Ps4SfoInspector().Inspect(Path.Combine(temp, "not-opened.sfo"), preCancelledSfoInspection.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("PS4 SFO inspection observes cancellation before opening the source", observed);
    }
    foreach (int bytesPerBlock in new[] { 1, 2, 4, 8, 16 })
    {
        int tileGranularity = bytesPerBlock switch { 1 => 128, 2 => 64, _ => 32 };
        var addresses = new HashSet<long>();
        bool inBounds = true;
        for (int y = 0; y < tileGranularity; y++)
        for (int x = 0; x < tileGranularity; x++)
        {
            long address = Xbox360TextureTiling.GetTiled2DOffset(
                x, y, tileGranularity, bytesPerBlock);
            addresses.Add(address);
            inBounds &= address >= 0 &&
                address <= (long)tileGranularity * tileGranularity * bytesPerBlock - bytesPerBlock;
        }
        int expectedBlocks = tileGranularity * tileGranularity;
        Check($"Xenos 2D tiling maps its {tileGranularity}x{tileGranularity} block period bijectively ({bytesPerBlock} B/block)",
            addresses.Count == expectedBlocks && inBounds);

}

bool xenia2DReferenceMatches = true;
foreach (int bytesPerBlock in new[] { 1, 2, 4, 8, 16 })
{
    for (int y = 0; y < 64; y++)
    for (int x = 0; x < 64; x++)
    {
        long actual = Xbox360TextureTiling.GetTiled2DOffset(x, y, 64, bytesPerBlock);
        long reference = ReferenceXeniaTiled2DOffset(x, y, 64, bytesPerBlock);
        xenia2DReferenceMatches &= actual == reference;
    }
}
Check("Xenos 2D address mapping matches an independent Xenia Tiled2D reference across block sizes and tile boundaries",
    xenia2DReferenceMatches);

    bool largeSurfacePeriodsValid = true;
    foreach (int bytesPerBlock in new[] { 1, 2, 4, 8, 16 })
    {
        var addresses = new HashSet<long>();
        bool inBounds = true;
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            long address = Xbox360TextureTiling.GetTiled2DOffset(x, y, 64, bytesPerBlock);
            addresses.Add(address);
            inBounds &= address >= 0 &&
                address <= 64L * 64 * bytesPerBlock - bytesPerBlock;
        }
        largeSurfacePeriodsValid &= addresses.Count == 4096 && inBounds;
    }
    Check("Xenos 2D tiling maps a 64x64 multi-macro-tile surface for every supported block size",
        largeSurfacePeriodsValid);

    // Versioned Xenos resource-layout descriptors validate metadata and explicit package ranges.
    var resourceLayout = new Xbox360TextureResourceLayout(
        1, Xbox360TextureResourceDimension.Texture2D, 64, 64, 1, 1,
        Xbox360TextureResourceFormat.BC1, Xbox360TextureEndianMode.Swap8In16,
        true, false, 0, 1, 0, 4096, 4096, 2048,
        new[]
        {
            new Xbox360TextureResourceSubresource(0, 0, 0, 4096, 16, 16, 1, 32),
            new Xbox360TextureResourceSubresource(1, 0, 4096, 2048, 8, 8, 1, 32)
        }) with
        {
            PackageSha256 = System.Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(new byte[6144])).ToLowerInvariant()
        };
    var resourceLayoutReader = new Xbox360TextureResourceLayoutReader();
    Xbox360TextureResourceLayoutValidation validResourceLayout =
        resourceLayoutReader.Validate(resourceLayout);
    Check("Xenos resource layout validates explicit BC1 mip dimensions and separated base/mip ranges",
        validResourceLayout.IsValid && validResourceLayout.DeclaredPackageEnd == 6144);
    Check("Xenos resource format geometry exposes BC1 4x4 blocks and 8-byte payloads",
        Xbox360TextureResourceLayoutReader.GetGeometry(Xbox360TextureResourceFormat.BC1) ==
            new Xbox360TextureResourceFormatGeometry(4, 4, 8));
    string resourceLayoutPath = Path.Combine(temp, "xenos-resource-layout.json");
    File.WriteAllText(resourceLayoutPath, System.Text.Json.JsonSerializer.Serialize(
        resourceLayout, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        }));
    Xbox360TextureResourceLayout loadedResourceLayout = resourceLayoutReader.Read(resourceLayoutPath);
    Check("Xenos resource layout reader round-trips a strict versioned descriptor",
        loadedResourceLayout.SchemaVersion == resourceLayout.SchemaVersion &&
        loadedResourceLayout.Dimension == resourceLayout.Dimension &&
        loadedResourceLayout.Format == resourceLayout.Format &&
        loadedResourceLayout.Subresources.SequenceEqual(resourceLayout.Subresources));
    Xbox360TextureResourceLayout missingResourceSubresource = resourceLayout with
    {
        Subresources = new[] { resourceLayout.Subresources[0] }
    };
    Check("Xenos resource layout rejects incomplete mip coverage",
        !resourceLayoutReader.Validate(missingResourceSubresource).IsValid);
    Xbox360TextureResourceLayout overlappingResourceSubresources = resourceLayout with
    {
        Subresources = new[]
        {
            resourceLayout.Subresources[0],
            resourceLayout.Subresources[1] with { DataOffset = 2040 }
        }
    };
    Check("Xenos resource layout rejects overlapping and cross-region subresource ranges",
        !resourceLayoutReader.Validate(overlappingResourceSubresources).IsValid);
    Xbox360TextureResourceLayout excessiveResourceMipChain = resourceLayout with
    {
        MaximumMipLevel = 7
    };
    Check("Xenos resource layout rejects mip chains longer than the logical texture dimensions",
        !resourceLayoutReader.Validate(excessiveResourceMipChain).IsValid);
    Xbox360TextureResourceLayout overflowingResourceMipCount = resourceLayout with
    {
        MaximumMipLevel = int.MaxValue
    };
    Check("Xenos resource layout rejects extreme mip indices without overflowing validation arithmetic",
        !resourceLayoutReader.Validate(overflowingResourceMipCount).IsValid);
    Xbox360TextureResourceLayout oversized3DResource = resourceLayout with
    {
        Dimension = Xbox360TextureResourceDimension.Texture3D,
        Width = 2049,
        Height = 64,
        Depth = 2,
        ArraySize = 1,
        MaximumMipLevel = 0
    };
    Check("Xenos resource layout rejects 3D dimensions beyond the volume tiler limits",
        !resourceLayoutReader.Validate(oversized3DResource).IsValid);
    Xbox360TextureResourceLayout invalidResourceFormat = resourceLayout with
    {
        Format = (Xbox360TextureResourceFormat)999
    };
    Check("Xenos resource layout reports unknown format values as validation errors",
        !resourceLayoutReader.Validate(invalidResourceFormat).IsValid);
    string duplicateResourceLayoutPath = Path.Combine(temp, "xenos-resource-layout-duplicate.json");
    File.WriteAllText(duplicateResourceLayoutPath,
        File.ReadAllText(resourceLayoutPath).Replace(
            "\"schemaVersion\":1", "\"schemaVersion\":1, \"SchemaVersion\": 1",
            StringComparison.Ordinal));
    bool duplicateResourceLayoutRejected = false;
    try { _ = resourceLayoutReader.Read(duplicateResourceLayoutPath); }
    catch (InvalidDataException) { duplicateResourceLayoutRejected = true; }
    Check("Xenos resource layout reader rejects case-variant duplicate JSON properties",
        duplicateResourceLayoutRejected);
    string unknownResourceLayoutPath = Path.Combine(temp, "xenos-resource-layout-unknown.json");
    File.WriteAllText(unknownResourceLayoutPath,
        File.ReadAllText(resourceLayoutPath).Replace(
            "\"schemaVersion\":1", "\"schemaVersion\":1, \"untrustedExtra\": true",
            StringComparison.Ordinal));
    bool unknownResourceLayoutRejected = false;
    try { _ = resourceLayoutReader.Read(unknownResourceLayoutPath); }
    catch (System.Text.Json.JsonException) { unknownResourceLayoutRejected = true; }
    Check("Xenos resource layout reader rejects undeclared JSON fields",
        unknownResourceLayoutRejected);

    string nestedDuplicateResourceLayoutPath = Path.Combine(temp, "xenos-resource-layout-nested-duplicate.json");
    File.WriteAllText(nestedDuplicateResourceLayoutPath,
        File.ReadAllText(resourceLayoutPath).Replace(
            "\"arraySlice\":0", "\"arraySlice\":0,\"ArraySlice\":0",
            StringComparison.Ordinal));
    bool nestedDuplicateResourceLayoutRejected = false;
    try { _ = resourceLayoutReader.Read(nestedDuplicateResourceLayoutPath); }
    catch (InvalidDataException) { nestedDuplicateResourceLayoutRejected = true; }
    Check("Xenos resource layout reader rejects case-variant duplicate properties inside subresources",
        nestedDuplicateResourceLayoutRejected);

    string unknownNestedResourceLayoutPath = Path.Combine(temp, "xenos-resource-layout-unknown-nested.json");
    File.WriteAllText(unknownNestedResourceLayoutPath,
        File.ReadAllText(resourceLayoutPath).Replace(
            "\"mipLevel\":0", "\"mipLevel\":0,\"untrustedSubresourceField\":true",
            StringComparison.Ordinal));
    bool unknownNestedResourceLayoutRejected = false;
    try { _ = resourceLayoutReader.Read(unknownNestedResourceLayoutPath); }
    catch (System.Text.Json.JsonException) { unknownNestedResourceLayoutRejected = true; }
    Check("Xenos resource layout reader rejects undeclared nested subresource fields",
        unknownNestedResourceLayoutRejected);

    string numericResourceEnumPath = Path.Combine(temp, "xenos-resource-layout-numeric-enum.json");
    File.WriteAllText(numericResourceEnumPath,
        File.ReadAllText(resourceLayoutPath).Replace(
            "\"format\":\"BC1\"", "\"format\":999",
            StringComparison.Ordinal));
    bool numericResourceEnumRejected = false;
    try { _ = resourceLayoutReader.Read(numericResourceEnumPath); }
    catch (System.Text.Json.JsonException) { numericResourceEnumRejected = true; }
    Check("Xenos resource layout reader rejects numeric enum values",
        numericResourceEnumRejected);

    string resourcePackagePath = Path.Combine(temp, "xenos-resource-package.bin");
    File.WriteAllBytes(resourcePackagePath, new byte[6144]);
    var resourcePackageVerifier = new Xbox360TextureResourcePackageVerifier();
    Xbox360TextureResourcePackageVerificationReport validResourcePackage =
        resourcePackageVerifier.Verify(resourceLayoutPath, resourcePackagePath);
    Check("Xenos resource package verifier accepts a package covering every declared data region",
        validResourcePackage.IsValid &&
        validResourcePackage.ActualPackageBytes == 6144 &&
        validResourcePackage.RequiredPackageBytes == 6144 &&
        validResourcePackage.PackageSha256.Length == 64);

    string truncatedResourcePackagePath = Path.Combine(temp, "xenos-resource-package-truncated.bin");
    File.WriteAllBytes(truncatedResourcePackagePath, new byte[6143]);
    Xbox360TextureResourcePackageVerificationReport truncatedResourcePackage =
        resourcePackageVerifier.Verify(resourceLayoutPath, truncatedResourcePackagePath);
    Check("Xenos resource package verifier rejects files shorter than the declared layout",
        !truncatedResourcePackage.IsValid &&
        truncatedResourcePackage.Errors.Any(issue => issue.Contains("requires at least 6144 bytes",
            StringComparison.Ordinal)));

    using (var cancelledResourcePackageVerification = new CancellationTokenSource())
    {
        cancelledResourcePackageVerification.Cancel();
        bool resourcePackageCancellationObserved = false;
        try
        {
            _ = resourcePackageVerifier.Verify(
                resourceLayoutPath, resourcePackagePath,
                cancelledResourcePackageVerification.Token);
        }
        catch (OperationCanceledException) { resourcePackageCancellationObserved = true; }
        Check("Xenos resource package verification observes pre-cancellation",
            resourcePackageCancellationObserved);
    }

    var packedMipPlanner = new Xbox360PackedMipTailPlanner();
    Xbox360PackedMipTailPlan squarePackedMipPlan = packedMipPlanner.Plan(
        Xbox360TextureResourceDimension.Texture2D, 256, 256, 1,
        Xbox360TextureResourceFormat.BC1, 8);
    Check("Xenos packed mip planner identifies the first 16x16-level tail in a square texture",
        squarePackedMipPlan.FirstPackedMipLevel == 4 &&
        squarePackedMipPlan.Levels[3] is { IsPacked: false } &&
        squarePackedMipPlan.Levels[4] is { IsPacked: true, OffsetXInBlocks: 4, OffsetYInBlocks: 0 } &&
        squarePackedMipPlan.Levels[5] is { IsPacked: true, OffsetXInBlocks: 2, OffsetYInBlocks: 0 });

    Xbox360PackedMipTailPlan rectangularPackedMipPlan = packedMipPlanner.Plan(
        Xbox360TextureResourceDimension.Texture2D, 128, 64, 1,
        Xbox360TextureResourceFormat.RGBA8, 6);
    Check("Xenos packed mip planner handles rectangular textures with a shorter-side tail",
        rectangularPackedMipPlan.FirstPackedMipLevel == 2 &&
        rectangularPackedMipPlan.Levels[2] is { IsPacked: true, OffsetXInBlocks: 0, OffsetYInBlocks: 16 } &&
        rectangularPackedMipPlan.Levels[4] is { IsPacked: true, OffsetXInBlocks: 0, OffsetYInBlocks: 4 } &&
        rectangularPackedMipPlan.Levels[5] is { IsPacked: true, OffsetXInBlocks: 16, OffsetYInBlocks: 0 });

    Xbox360PackedMipTailPlan volumePackedMipPlan = packedMipPlanner.Plan(
        Xbox360TextureResourceDimension.Texture3D, 32, 32, 64,
        Xbox360TextureResourceFormat.BC1, 6);
    Check("Xenos packed mip planner calculates Z placement for the smallest 3D tail levels",
        volumePackedMipPlan.FirstPackedMipLevel == 1 &&
        volumePackedMipPlan.Levels[6] is { IsPacked: true, OffsetZInBlocks: 4 });

    bool packedMip1DRejected = false;
    try
    {
        _ = packedMipPlanner.Plan(
            Xbox360TextureResourceDimension.Texture1D, 256, 1, 1,
            Xbox360TextureResourceFormat.R8, 8);
    }
    catch (NotSupportedException) { packedMip1DRejected = true; }
    Check("Xenos packed mip planner rejects unsupported 1D packed-mip declarations",
        packedMip1DRejected);

    var packedMipTailExtentCalculator = new Xbox360PackedMipTailExtentCalculator();
    Xbox360PackedMipTailExtentReport squarePackedTailExtent =
        packedMipTailExtentCalculator.Calculate(squarePackedMipPlan);
    Xbox360PackedMipTailExtentReport rectangularPackedTailExtent =
        packedMipTailExtentCalculator.Calculate(rectangularPackedMipPlan);
    Xbox360PackedMipTailExtentReport volumePackedTailExtent =
        packedMipTailExtentCalculator.Calculate(volumePackedMipPlan);
    Check("Xenos packed mip extent calculator aggregates square and rectangular tail block extents",
        squarePackedTailExtent.IsAssessable &&
        squarePackedTailExtent.WidthInBlocks == 8 &&
        squarePackedTailExtent.HeightInBlocks == 4 &&
        squarePackedTailExtent.ConservativeAddressUpperBoundBytes == 8192 &&
        rectangularPackedTailExtent.IsAssessable &&
        rectangularPackedTailExtent.WidthInBlocks == 32 &&
        rectangularPackedTailExtent.HeightInBlocks == 32 &&
        rectangularPackedTailExtent.ConservativeAddressUpperBoundBytes == 4096);
    Check("Xenos packed mip extent calculator includes 3D Z offsets in the shared tail extent",
        volumePackedTailExtent.IsAssessable &&
        volumePackedTailExtent.DepthInBlocks == 32 &&
        volumePackedTailExtent.ConservativeAddressUpperBoundBytes > 0);

    Xbox360PackedMipTailPlan noPackedMipPlan = packedMipPlanner.Plan(
        Xbox360TextureResourceDimension.Texture2D, 256, 256, 1,
        Xbox360TextureResourceFormat.BC1, 2);
    Xbox360PackedMipTailExtentReport noPackedTailExtent =
        packedMipTailExtentCalculator.Calculate(noPackedMipPlan);
    Check("Xenos packed mip extent calculator distinguishes a mip chain with no packed levels",
        noPackedTailExtent.IsAssessable && !noPackedTailExtent.HasPackedMipLevels &&
        noPackedTailExtent.ConservativeAddressUpperBoundBytes == 0);

    Check("Xenos 2D address extent matches the reference 32x32 BC1 tile span",
        Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(16, 16, 32, 8) == 8192);
    Check("Xenos 2D address extent uses the special one-byte and two-byte bank/pipe spans",
        Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(32, 32, 32, 1) == 0xA00 &&
        Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(32, 32, 32, 2) == 0xC00);
    Check("Xenos 3D address extent matches the reference 32x32x8 RGBA8 address region",
        Xbox360TextureAddressExtentCalculator.Calculate3DUpperBound(
            32, 16, 4, 32, 32, 4) == 16384);
    bool undersizedTiledPitchRejected = false;
    try
    {
        _ = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(33, 16, 32, 8);
    }
    catch (ArgumentOutOfRangeException) { undersizedTiledPitchRejected = true; }
    Check("Xenos address extent calculator rejects pitch smaller than visible width",
        undersizedTiledPitchRejected);

    var oneDimensionalResourceLayout = new Xbox360TextureResourceLayout(
        1, Xbox360TextureResourceDimension.Texture1D, 128, 1, 1, 2,
        Xbox360TextureResourceFormat.R8, Xbox360TextureEndianMode.None,
        true, false, 0, 2, 0, 8192, 8192, 192,
        new[]
        {
            new Xbox360TextureResourceSubresource(0, 0, 0, 4096, 128, 1, 1, 128),
            new Xbox360TextureResourceSubresource(0, 1, 4096, 4096, 128, 1, 1, 128),
            new Xbox360TextureResourceSubresource(1, 0, 8192, 64, 64, 1, 1, 64),
            new Xbox360TextureResourceSubresource(1, 1, 8256, 64, 64, 1, 1, 64),
            new Xbox360TextureResourceSubresource(2, 0, 8320, 32, 32, 1, 1, 32),
            new Xbox360TextureResourceSubresource(2, 1, 8352, 32, 32, 1, 1, 32)
        });
    Check("Xenos resource layout validates a complete 1D array mip chain",
        resourceLayoutReader.Validate(oneDimensionalResourceLayout).IsValid);
    Check("Xenos resource layout rejects non-unit 1D height",
        !resourceLayoutReader.Validate(oneDimensionalResourceLayout with { Height = 2 }).IsValid);

    var resourceAddressAuditor = new Xbox360TextureResourceAddressAuditor(resourceLayoutReader);
    Xbox360TextureResourceAddressAuditReport oneDimensionalAddressAudit =
        resourceAddressAuditor.Audit(oneDimensionalResourceLayout);
    Check("Xenos resource address auditor marks 1D subresources as not assessable instead of guessing",
        oneDimensionalAddressAudit.LayoutIsStructurallyValid &&
        !oneDimensionalAddressAudit.AllSubresourcesAssessable &&
        !oneDimensionalAddressAudit.AllDeclaredRangesCoverConservativeUpperBounds &&
        oneDimensionalAddressAudit.Subresources.Count == 6 &&
        oneDimensionalAddressAudit.Subresources.All(item =>
            !item.IsAssessable && item.ConservativeAddressUpperBoundBytes == 0 &&
            item.Limitation is not null));

    var cubeResourceLayout = new Xbox360TextureResourceLayout(
        1, Xbox360TextureResourceDimension.Cube, 16, 16, 1, 6,
        Xbox360TextureResourceFormat.BC1, Xbox360TextureEndianMode.Swap8In16,
        true, false, 0, 0, 0, 6144, 0, 0,
        Enumerable.Range(0, 6).Select(face =>
            new Xbox360TextureResourceSubresource(0, face, face * 1024, 1024, 4, 4, 1, 32)).ToArray());
    Check("Xenos resource layout validates all six independently stored cube faces",
        resourceLayoutReader.Validate(cubeResourceLayout).IsValid);
    Check("Xenos resource layout rejects cube arrays without complete six-face groups",
        !resourceLayoutReader.Validate(cubeResourceLayout with { ArraySize = 5 }).IsValid);

    Xbox360TextureResourceAddressAuditReport belowUpperBoundCubeAddressAudit =
        resourceAddressAuditor.Audit(cubeResourceLayout);
    Check("Xenos resource address auditor reports per-face tiled address extents without rejecting the descriptor",
        belowUpperBoundCubeAddressAudit.LayoutIsStructurallyValid &&
        belowUpperBoundCubeAddressAudit.AllSubresourcesAssessable &&
        !belowUpperBoundCubeAddressAudit.AllDeclaredRangesCoverConservativeUpperBounds &&
        belowUpperBoundCubeAddressAudit.Subresources.Count == 6 &&
        belowUpperBoundCubeAddressAudit.Subresources.All(item =>
            item.ConservativeAddressUpperBoundBytes == 8192 &&
            item.DeclaredDataBytes == 1024 &&
            !item.DeclaredRangeCoversConservativeUpperBound) &&
        belowUpperBoundCubeAddressAudit.Warnings.Count == 6);

    var resourceStoragePlanner = new Xbox360TextureResourceStoragePlanner(resourceLayoutReader);
    Xbox360TextureResourceStoragePlan cubeStoragePlan =
        resourceStoragePlanner.Plan(cubeResourceLayout);
    Check("Xenia-reference storage planner accounts for all six cube faces in the base region",
        cubeStoragePlan.IsAssessable &&
        cubeStoragePlan.LayerCount == 6 &&
        cubeStoragePlan.RequiredBaseRegionBytes == 6144 &&
        cubeStoragePlan.BaseRegionCoversReferenceSize);

    var arrayResourceLayout = new Xbox360TextureResourceLayout(
        1, Xbox360TextureResourceDimension.Texture2D, 64, 32, 1, 2,
        Xbox360TextureResourceFormat.BC1, Xbox360TextureEndianMode.Swap8In16,
        true, false, 0, 2, 0, 4096, 4096, 17408,
        new[]
        {
            new Xbox360TextureResourceSubresource(0, 0, 0, 2048, 16, 8, 1, 32),
            new Xbox360TextureResourceSubresource(0, 1, 2048, 2048, 16, 8, 1, 32),
            new Xbox360TextureResourceSubresource(1, 0, 4096, 8192, 8, 4, 1, 32),
            new Xbox360TextureResourceSubresource(1, 1, 12288, 8192, 8, 4, 1, 32),
            new Xbox360TextureResourceSubresource(2, 0, 20480, 512, 4, 2, 1, 32),
            new Xbox360TextureResourceSubresource(2, 1, 20992, 512, 4, 2, 1, 32)
        });
    Check("Xenos resource layout accepts a complete two-layer 2D mip package",
        resourceLayoutReader.Validate(arrayResourceLayout).IsValid);

    Xbox360TextureResourceStoragePlan arrayStoragePlan =
        resourceStoragePlanner.Plan(arrayResourceLayout);
    Check("Xenia-reference storage planner matches visible base and aligned intermediate/final mip sizes",
        arrayStoragePlan.IsAssessable &&
        arrayStoragePlan.LayerCount == 2 &&
        arrayStoragePlan.RequiredBaseRegionBytes == 4096 &&
        arrayStoragePlan.RequiredMipRegionBytes == 17408 &&
        arrayStoragePlan.BaseRegionCoversReferenceSize &&
        arrayStoragePlan.MipRegionCoversReferenceSize &&
        arrayStoragePlan.MipLevels[1].AllBlocksBytes == 16384 &&
        arrayStoragePlan.MipLevels[1].RequiredStoredBytes == 16384 &&
        arrayStoragePlan.MipLevels[2].VisibleBlocksBytes == 1024 &&
        arrayStoragePlan.MipLevels[2].RegionOffsetBytes == 16384);

    Xbox360TextureResourceStoragePlan mismatchedArrayPitchPlan =
        resourceStoragePlanner.Plan(
            arrayResourceLayout with
            {
                Subresources = arrayResourceLayout.Subresources.Select(item =>
                    item.MipLevel == 1 && item.ArraySlice == 1
                        ? item with { PitchInBlocks = 64 }
                        : item).ToArray()
            });
    Check("Xenia-reference storage planner reports descriptor pitch differences without changing its size estimate",
        !mismatchedArrayPitchPlan.AllDescriptorPitchesMatchReference &&
        mismatchedArrayPitchPlan.Warnings.Any(warning =>
            warning.Contains("Mip 1", StringComparison.Ordinal)));

    var volumeResourceLayout = new Xbox360TextureResourceLayout(
        1, Xbox360TextureResourceDimension.Texture3D, 32, 16, 8, 1,
        Xbox360TextureResourceFormat.RGBA8, Xbox360TextureEndianMode.Swap8In16,
        true, false, 0, 2, 0, 16384, 16384, 5120,
        new[]
        {
            new Xbox360TextureResourceSubresource(0, 0, 0, 16384, 32, 16, 8, 32),
            new Xbox360TextureResourceSubresource(1, 0, 16384, 4096, 16, 8, 4, 32),
            new Xbox360TextureResourceSubresource(2, 0, 20480, 1024, 8, 4, 2, 32)
        });
    Check("Xenos resource layout validates 3D volume depth across every mip level",
        resourceLayoutReader.Validate(volumeResourceLayout).IsValid);
    Check("Xenos resource layout rejects array slices on 3D volume resources",
        !resourceLayoutReader.Validate(volumeResourceLayout with { ArraySize = 2 }).IsValid);

    var volumeGuestLayoutPlanner = new Xbox360Texture3DGuestLayoutPlanner(resourceLayoutReader);
    Xbox360Texture3DGuestLayoutPlan tiledVolumeGuestPlan =
        volumeGuestLayoutPlanner.Plan(volumeResourceLayout);
    Check("Xenia-reference 3D guest planner calculates tiled mip strides and 4 KiB subresource alignment",
        tiledVolumeGuestPlan.IsAssessable &&
        tiledVolumeGuestPlan.MipLevels.Count == 3 &&
        tiledVolumeGuestPlan.MipLevels[0].RowPitchInBlocks == 32 &&
        tiledVolumeGuestPlan.MipLevels[0].ZSliceStrideBlockRows == 32 &&
        tiledVolumeGuestPlan.MipLevels[0].ZSliceStrideBytes == 4096 &&
        tiledVolumeGuestPlan.MipLevels[0].ArraySliceStrideBytes == 32768 &&
        tiledVolumeGuestPlan.MipLevels[1].RegionOffsetBytes == 0 &&
        tiledVolumeGuestPlan.MipLevels[2].RegionOffsetBytes == 32768 &&
        !tiledVolumeGuestPlan.BaseRegionCoversReferenceExtent &&
        !tiledVolumeGuestPlan.MipRegionCoversReferenceExtent);

    Xbox360Texture3DGuestLayoutPlan linearVolumeGuestPlan =
        volumeGuestLayoutPlanner.Plan(volumeResourceLayout with { IsTiled = false });
    Check("Xenia-reference 3D guest planner applies 256-byte row alignment to non-base linear mips",
        linearVolumeGuestPlan.IsAssessable &&
        linearVolumeGuestPlan.MipLevels[0].RowPitchBytes == 128 &&
        linearVolumeGuestPlan.MipLevels[1].RowPitchBytes == 256 &&
        linearVolumeGuestPlan.MipLevels[1].ArraySliceStrideBytes == 65536);
    Xbox360TextureResourceLayout linearVolumeLayout =
        volumeResourceLayout with { IsTiled = false };
    Check("Xenos package validation remains tiled-only while guest-layout validation accepts linear storage",
        !resourceLayoutReader.Validate(linearVolumeLayout).IsValid &&
        resourceLayoutReader.ValidateForGuestLayout(linearVolumeLayout).IsValid);
    using (var cancelledGuestPlan = new CancellationTokenSource())
    {
        cancelledGuestPlan.Cancel();
        bool guestPlannerObservedCancellation = false;
        try
        {
            volumeGuestLayoutPlanner.Plan(linearVolumeLayout, cancelledGuestPlan.Token);
        }
        catch (OperationCanceledException)
        {
            guestPlannerObservedCancellation = true;
        }
        Check("Xenia-reference 3D guest planner observes cancellation before validation",
            guestPlannerObservedCancellation);
    }

    Xbox360TextureResourceStoragePlan unsupportedVolumeStoragePlan =
        resourceStoragePlanner.Plan(volumeResourceLayout);
    Check("Xenia-reference 2D/cube storage planner explicitly declines 3D volume allocation estimates",
        !unsupportedVolumeStoragePlan.IsAssessable &&
        unsupportedVolumeStoragePlan.Limitation is not null &&
        unsupportedVolumeStoragePlan.MipLevels.Count == 0);

    Xbox360TextureResourceLayout oversized3DPitchLayout = volumeResourceLayout with
    {
        BaseDataLength = 2_097_152,
        MipDataOffset = 2_097_152,
        MipDataLength = 655_360,
        Subresources = new[]
        {
            new Xbox360TextureResourceSubresource(0, 0, 0, 2_097_152, 32, 16, 8, 4096),
            new Xbox360TextureResourceSubresource(1, 0, 2_097_152, 524_288, 16, 8, 4, 4096),
            new Xbox360TextureResourceSubresource(2, 0, 2_621_440, 131_072, 8, 4, 2, 4096)
        }
    };
    Xbox360TextureResourceAddressAuditReport unsupported3DPitchAudit =
        resourceAddressAuditor.Audit(oversized3DPitchLayout);
    Check("Xenos resource address auditor reports structurally valid but unsupported 3D pitches without throwing",
        unsupported3DPitchAudit.LayoutIsStructurallyValid &&
        !unsupported3DPitchAudit.AllSubresourcesAssessable &&
        unsupported3DPitchAudit.Subresources.Count == 3 &&
        unsupported3DPitchAudit.Subresources.All(item =>
            !item.IsAssessable && item.Limitation is not null));

    string guestStorageAuditRoot = Path.Combine(temp, "GuestStorageReadinessAudit");
    Directory.CreateDirectory(guestStorageAuditRoot);
    string guestStoragePayloadPath = Path.Combine(guestStorageAuditRoot, "texture.xenos2d");
    string guestStorageLayoutPath = guestStoragePayloadPath + ".layout.json";
    File.WriteAllBytes(guestStoragePayloadPath, new byte[6144]);
    File.WriteAllText(guestStorageLayoutPath, System.Text.Json.JsonSerializer.Serialize(
        resourceLayout, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        }));
    Xbox360PreparedPackageReadinessReport guestStorageAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(guestStorageAuditRoot);
    Xbox360PreparedPackageAuditFinding? guestStorageFinding =
        guestStorageAudit.Findings.SingleOrDefault(item =>
            item.Category == "Xenos guest storage assessment");
    Check("Prepared-package readiness audit includes a passing pinned-Xenia guest storage assessment for a verified 2D resource",
        guestStorageFinding is not null &&
        guestStorageFinding.Status == "PASS" &&
        guestStorageAudit.Findings.Any(item =>
            item.Category == "Xenos resource layout" && item.Status == "PASS") &&
        guestStorageAudit.Findings.Any(item =>
            item.Category == "Xenos resource address assessment") &&
        guestStorageFinding.Details.Any(item =>
            item.Contains("Base region: declared 4096 bytes; reference requirement 4096 bytes",
                StringComparison.Ordinal)));

    string tamperedXenosAuditRoot = Path.Combine(temp, "TamperedXenosReadinessAudit");
    Directory.CreateDirectory(tamperedXenosAuditRoot);
    byte[] tamperedXenosBytes = new byte[6144];
    Xbox360TextureResourceLayout tamperedXenosLayout = resourceLayout with
    {
        PackageSha256 = System.Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(new byte[6144])).ToLowerInvariant()
    };
    tamperedXenosBytes[0] = 0x7F;
    string tamperedXenosPayloadPath = Path.Combine(tamperedXenosAuditRoot, "tampered.xenos2d");
    File.WriteAllBytes(tamperedXenosPayloadPath, tamperedXenosBytes);
    File.WriteAllText(tamperedXenosPayloadPath + ".layout.json",
        System.Text.Json.JsonSerializer.Serialize(
            tamperedXenosLayout, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }));
    Xbox360PreparedPackageReadinessReport tamperedXenosAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(tamperedXenosAuditRoot);
    Check("Prepared-package readiness audit blocks Xenos address and storage estimates after payload hash failure",
        tamperedXenosAudit.Findings.Any(item =>
            item.Category == "Xenos resource layout" && item.Status == "FAIL") &&
        tamperedXenosAudit.Findings.Any(item =>
            item.Category == "Xenos resource address assessment" &&
            item.Status == "FAIL" &&
            item.Summary.Contains("skipped because", StringComparison.OrdinalIgnoreCase)) &&
        !tamperedXenosAudit.Findings.Any(item =>
            item.Category == "Xenos guest storage assessment"));

    string volumeStorageAuditRoot = Path.Combine(temp, "VolumeGuestStorageReadinessAudit");
    Directory.CreateDirectory(volumeStorageAuditRoot);
    byte[] volumeStoragePayload = new byte[25_600];
    Xbox360TextureResourceLayout volumeStorageAuditLayout = volumeResourceLayout with
    {
        PackageSha256 = System.Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(volumeStoragePayload)).ToLowerInvariant()
    };
    string volumeStoragePayloadPath = Path.Combine(volumeStorageAuditRoot, "volume.xenos2d");
    File.WriteAllBytes(volumeStoragePayloadPath, volumeStoragePayload);
    File.WriteAllText(volumeStoragePayloadPath + ".layout.json",
        System.Text.Json.JsonSerializer.Serialize(
            volumeStorageAuditLayout, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }));
    Xbox360PreparedPackageReadinessReport volumeStorageAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(volumeStorageAuditRoot);
    Xbox360PreparedPackageAuditFinding? volumeGuestStorageFinding =
        volumeStorageAudit.Findings.SingleOrDefault(item =>
            item.Category == "Xenos guest storage assessment");
    Check("Prepared-package readiness audit runs the dedicated 3D guest-layout assessment without claiming native allocation compatibility",
        volumeGuestStorageFinding is not null &&
        volumeGuestStorageFinding.Status == "INFO" &&
        volumeGuestStorageFinding.Summary.Contains("3D", StringComparison.OrdinalIgnoreCase) &&
        volumeGuestStorageFinding.Details.Any(item =>
            item.Contains("Mip 2:", StringComparison.Ordinal)));

    string orphanXenosAuditRoot = Path.Combine(temp, "OrphanXenosPayloadReadinessAudit");
    Directory.CreateDirectory(orphanXenosAuditRoot);
    File.WriteAllBytes(Path.Combine(orphanXenosAuditRoot, "orphan.xenos2d"), new byte[4096]);
    Xbox360PreparedPackageReadinessReport orphanXenosAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(orphanXenosAuditRoot);
    Check("Prepared-package readiness audit fails a Xenos payload with no schema-v1 layout sidecar",
        !orphanXenosAudit.IsInternallyConsistent &&
        orphanXenosAudit.ChecksFailed > 0 &&
        orphanXenosAudit.Findings.Any(item =>
            item.Category == "Xenos resource layout" &&
            item.Status == "FAIL" &&
            item.Summary.Contains("without its required schema-v1", StringComparison.Ordinal)));

    Check("Prepared-package readiness audit does not misclassify a descriptor-backed Xenos payload as orphaned",
        !guestStorageAudit.Findings.Any(item =>
            item.Category == "Xenos resource layout" &&
            item.Status == "FAIL" &&
            item.Summary.Contains("without its required schema-v1", StringComparison.Ordinal)));

    string missingXenosAuditRoot = Path.Combine(temp, "MissingXenosPayloadReadinessAudit");
    Directory.CreateDirectory(missingXenosAuditRoot);
    string missingXenosDescriptorPath = Path.Combine(
        missingXenosAuditRoot, "missing.xenos2d.layout.json");
    File.WriteAllText(missingXenosDescriptorPath,
        System.Text.Json.JsonSerializer.Serialize(
            volumeStorageAuditLayout, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }));
    Xbox360PreparedPackageReadinessReport missingXenosAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(missingXenosAuditRoot);
    Check("Prepared-package readiness audit fails a Xenos layout descriptor whose payload is missing",
        !missingXenosAudit.IsInternallyConsistent &&
        missingXenosAudit.Findings.Any(item =>
            item.Category == "Xenos resource layout" &&
            item.Status == "FAIL"));

    const int untileWidth = 5, untileHeight = 7, untileBytesPerBlock = 8;
    byte[] syntheticTiled = new byte[32 * 32 * untileBytesPerBlock];
    for (int y = 0; y < 32; y++)
    for (int x = 0; x < 32; x++)
    {
        long offset = Xbox360TextureTiling.GetTiled2DOffset(x, y, 32, untileBytesPerBlock);
        BinaryPrimitives.WriteInt32LittleEndian(
            syntheticTiled.AsSpan(checked((int)offset), 4), y * 32 + x);
    }
    byte[] syntheticLinear = Xbox360TextureTiling.Untile2D(
        syntheticTiled, untileWidth, untileHeight, 32, untileBytesPerBlock);
    bool untileOrderValid = true;
    for (int y = 0; y < untileHeight; y++)
    for (int x = 0; x < untileWidth; x++)
    {
        int actual = BinaryPrimitives.ReadInt32LittleEndian(
            syntheticLinear.AsSpan((y * untileWidth + x) * untileBytesPerBlock, 4));
        untileOrderValid &= actual == y * 32 + x;
    }
    Check("Xenos 2D untile converts padded synthetic block data into tight linear order",
        syntheticLinear.Length == untileWidth * untileHeight * untileBytesPerBlock &&
        untileOrderValid);
    byte[] retiled2D = Xbox360TextureTiling.Tile2D(
        syntheticLinear, untileWidth, untileHeight, 32, untileBytesPerBlock);
    byte[] retiled2DRoundTrip = Xbox360TextureTiling.Untile2D(
        retiled2D, untileWidth, untileHeight, 32, untileBytesPerBlock);
    Check("Xenos 2D inverse tiler round-trips tight linear blocks across tile boundaries",
        retiled2DRoundTrip.SequenceEqual(syntheticLinear) &&
        retiled2D.Length > 0);

    var xenosSurfaceDescriptor = new Xbox360Texture2DDescriptor(
        untileWidth, untileHeight, 32, untileBytesPerBlock,
        Xbox360TextureEndianMode.Swap8In16);
    byte[] convertedXenosSurface = Xbox360TextureSurfaceConverter.ConvertTiled2D(
        syntheticTiled, xenosSurfaceDescriptor);
    byte[] expectedXenosSurface = Xbox360TextureEndian.Apply(
        syntheticLinear, Xbox360TextureEndianMode.Swap8In16);
    Check("Xenos 2D surface converter composes untile and explicit endian stages",
        convertedXenosSurface.SequenceEqual(expectedXenosSurface));
    byte[] encodedXenosSurface = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
        syntheticLinear, xenosSurfaceDescriptor);
    byte[] encodedXenosSurfaceRoundTrip = Xbox360TextureSurfaceConverter.ConvertTiled2D(
        encodedXenosSurface, xenosSurfaceDescriptor);
    Check("Xenos 2D encoder and converter round-trip linear blocks with explicit endian handling",
        encodedXenosSurfaceRoundTrip.SequenceEqual(syntheticLinear));
    byte[] twoMipPayload = new byte[syntheticTiled.Length * 2];
    syntheticTiled.CopyTo(twoMipPayload, 0);
    syntheticTiled.CopyTo(twoMipPayload, syntheticTiled.Length);
    var explicitMipChain = new[]
    {
        new Xbox360TextureMipLevelDescriptor(0, syntheticTiled.Length,
            untileWidth, untileHeight, 32, untileBytesPerBlock, Xbox360TextureEndianMode.Swap8In16),
        new Xbox360TextureMipLevelDescriptor(syntheticTiled.Length, syntheticTiled.Length,
            2, 3, 32, untileBytesPerBlock, Xbox360TextureEndianMode.Swap8In16)
    };
    IReadOnlyList<byte[]> convertedMipChain =
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload, explicitMipChain);
    Check("Xenos explicit mip-chain conversion handles distinct source ranges and dimensions",
        convertedMipChain.Count == 2 &&
        convertedMipChain[0].SequenceEqual(expectedXenosSurface) &&
        convertedMipChain[1].Length == 2 * 3 * untileBytesPerBlock);

    string mipPlanPath = Path.Combine(temp, "xenos-mip-layout.json");
    File.WriteAllText(mipPlanPath, System.Text.Json.JsonSerializer.Serialize(
        new Xbox360TextureMipPackagePlan(1, new[]
        {
            new Xbox360TextureMipPackagePlanLevel(0, syntheticTiled.Length,
                untileWidth, untileHeight, 32, untileBytesPerBlock, Xbox360TextureEndianMode.Swap8In16),
            new Xbox360TextureMipPackagePlanLevel(syntheticTiled.Length, syntheticTiled.Length,
                2, 3, 32, untileBytesPerBlock, Xbox360TextureEndianMode.Swap8In16)
        }), new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        }));
    IReadOnlyList<Xbox360TextureMipLevelDescriptor> loadedMipPlan =
        new Xbox360TextureMipPackagePlanReader().Read(mipPlanPath);
    Check("Xenos mip plan reader loads bounded explicit JSON descriptors",
        loadedMipPlan.Count == explicitMipChain.Length &&
        loadedMipPlan[0] == explicitMipChain[0] &&
        loadedMipPlan[1] == explicitMipChain[1]);

    string invalidMipPlanPath = Path.Combine(temp, "xenos-mip-layout-invalid.json");
    File.WriteAllText(invalidMipPlanPath, """
        { "schemaVersion":1, "levels": [
          { "dataOffset": 0, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 8, "endianMode": "Swap8In16" },
          { "dataOffset": 64, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 8, "endianMode": "Swap8In16" }
        ] }
        """);
    bool overlappingPlanRejected = false;
    try { _ = new Xbox360TextureMipPackagePlanReader().Read(invalidMipPlanPath); }
    catch (InvalidDataException) { overlappingPlanRejected = true; }
    Check("Xenos mip plan reader rejects overlapping source ranges", overlappingPlanRejected);

    string numericEndianPlanPath = Path.Combine(temp, "xenos-mip-layout-numeric-endian.json");
    File.WriteAllText(numericEndianPlanPath, """
        { "schemaVersion":1, "levels": [
          { "dataOffset": 0, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 8, "endianMode": 1 }
        ] }
        """);
    bool numericEndianRejected = false;
    try { _ = new Xbox360TextureMipPackagePlanReader().Read(numericEndianPlanPath); }
    catch (System.Text.Json.JsonException) { numericEndianRejected = true; }
    Check("Xenos mip plan reader requires a named endian mode instead of numeric enum values",
        numericEndianRejected);

    string unknownFieldPlanPath = Path.Combine(temp, "xenos-mip-layout-unknown-field.json");
    File.WriteAllText(unknownFieldPlanPath, """
        { "schemaVersion":1, "unexpected": true, "levels": [
          { "dataOffset": 0, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 8, "endianMode": "Swap8In16" }
        ] }
        """);
    bool unknownFieldRejected = false;
    try { _ = new Xbox360TextureMipPackagePlanReader().Read(unknownFieldPlanPath); }
    catch (System.Text.Json.JsonException) { unknownFieldRejected = true; }
    Check("Xenos mip plan reader rejects unknown top-level JSON fields", unknownFieldRejected);

    string duplicatePlanPath = Path.Combine(temp, "xenos-mip-layout-duplicate-property.json");
    File.WriteAllText(duplicatePlanPath, """
        { "schemaVersion":1, "levels": [
          { "dataOffset": 0, "dataOffset": 32, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 8, "endianMode": "Swap8In16" }
        ] }
        """);
    bool duplicatePlanPropertyRejected = false;
    try { _ = new Xbox360TextureMipPackagePlanReader().Read(duplicatePlanPath); }
    catch (InvalidDataException) { duplicatePlanPropertyRejected = true; }
    Check("Xenos mip plan reader rejects duplicate JSON properties",
        duplicatePlanPropertyRejected);

    string malformedPlanPath = Path.Combine(temp, "xenos-mip-layout-malformed.json");
    File.WriteAllText(malformedPlanPath, "{ this is not valid JSON");
    bool malformedJsonRejected = false;
    try { _ = new Xbox360TextureMipPackagePlanReader().Read(malformedPlanPath); }
    catch (System.Text.Json.JsonException) { malformedJsonRejected = true; }
    Check("Xenos mip plan reader rejects malformed JSON", malformedJsonRejected);

    string mipPackageSource = Path.Combine(temp, "xenos-mip-source.bin");
    string mipPackageOutput = Path.Combine(temp, "xenos-mip-package");
    File.WriteAllBytes(mipPackageSource, twoMipPayload);
    Xbox360TextureMipPackageResult mipPackage =
        new Xbox360TextureMipPackageBuilder().Build(
            mipPackageSource, mipPackageOutput, explicitMipChain);
    byte[] mipPackageBytes = File.ReadAllBytes(mipPackage.TextureDataPath);
    string mipPackageHash = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(mipPackageBytes));
    Check("Xenos mip package builder writes converted mip payloads and a matching SHA-256 audit manifest",
        mipPackage.Manifest.Levels.Count == 2 &&
        mipPackage.Manifest.Levels.All(level => level.DepthInBlocks == 1) &&
        mipPackage.Manifest.OutputBytes == mipPackageBytes.LongLength &&
        mipPackage.Manifest.OutputSha256 == mipPackageHash &&
        mipPackageBytes.AsSpan(0, convertedMipChain[0].Length).SequenceEqual(convertedMipChain[0]) &&
        File.Exists(mipPackage.ManifestPath));

    Xbox360TextureMipPackageVerificationReport mipPackageVerification =
        new Xbox360TextureMipPackageVerifier().Verify(mipPackage.ManifestPath);
    Check("Xenos mip package verifier accepts an intact package and validates its data hash",
        mipPackageVerification.IsValid &&
        mipPackageVerification.ActualOutputBytes == mipPackage.Manifest.OutputBytes &&
        mipPackageVerification.ActualOutputSha256 == mipPackage.Manifest.OutputSha256);
    bool cancelledMipVerificationObserved = false;
    using (var cancelledMipVerification = new CancellationTokenSource())
    {
        cancelledMipVerification.Cancel();
        try
        {
            _ = new Xbox360TextureMipPackageVerifier().Verify(
                mipPackage.ManifestPath, cancelledMipVerification.Token);
        }
        catch (OperationCanceledException) { cancelledMipVerificationObserved = true; }
    }
    Check("Xenos mip package verification observes cancellation before manifest parsing",
        cancelledMipVerificationObserved);
    var legacy2DMipManifest = System.Text.Json.Nodes.JsonNode.Parse(
        File.ReadAllText(mipPackage.ManifestPath))!.AsObject();
    foreach (System.Text.Json.Nodes.JsonNode? level in legacy2DMipManifest["levels"]!.AsArray())
        level!.AsObject().Remove("depthInBlocks");
    string legacy2DMipManifestPath = Path.Combine(
        mipPackageOutput, "legacy-2d-without-depth.manifest.json");
    File.WriteAllText(legacy2DMipManifestPath, legacy2DMipManifest.ToJsonString());
    Xbox360TextureMipPackageVerificationReport legacy2DMipVerification =
        new Xbox360TextureMipPackageVerifier().Verify(legacy2DMipManifestPath);
    Check("Xenos mip package verifier preserves compatibility with 2D manifests that predate depth metadata",
        legacy2DMipVerification.IsValid &&
        legacy2DMipVerification.ActualOutputBytes == mipPackage.Manifest.OutputBytes);

    string duplicateManifestPath = Path.Combine(mipPackageOutput, "duplicate-property.manifest.json");
    string duplicateManifest = File.ReadAllText(mipPackage.ManifestPath);
    int schemaPropertyIndex = duplicateManifest.IndexOf("\"schemaVersion\":", StringComparison.Ordinal);
    int schemaPropertyEnd = schemaPropertyIndex < 0
        ? -1 : duplicateManifest.IndexOf(',', schemaPropertyIndex);
    if (schemaPropertyEnd < 0)
        throw new InvalidOperationException("Could not locate schema version in generated manifest fixture.");
    duplicateManifest = duplicateManifest.Insert(schemaPropertyEnd, ", \"schemaVersion\": 1");
    File.WriteAllText(duplicateManifestPath, duplicateManifest);
    bool duplicateManifestPropertyRejected = false;
    try { _ = new Xbox360TextureMipPackageVerifier().Verify(duplicateManifestPath); }
    catch (InvalidDataException) { duplicateManifestPropertyRejected = true; }
    Check("Xenos mip package verifier rejects duplicate JSON properties",
        duplicateManifestPropertyRejected);
    string caseVariantDuplicateManifestPath = Path.Combine(mipPackageOutput, "duplicate-case-property.manifest.json");
    string caseVariantDuplicateManifest = File.ReadAllText(mipPackage.ManifestPath)
        .Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"SchemaVersion\": 1", StringComparison.Ordinal);
    File.WriteAllText(caseVariantDuplicateManifestPath, caseVariantDuplicateManifest);
    bool caseVariantDuplicateRejectedBySourceVerifier = false;
    try
    {
        _ = new Xbox360TextureMipPackageVerifier().Verify(
            caseVariantDuplicateManifestPath, mipPackageSource);
    }
    catch (InvalidDataException) { caseVariantDuplicateRejectedBySourceVerifier = true; }
    Check("Xenos source verifier uses the validated manifest parser and rejects case-variant duplicate properties",
        caseVariantDuplicateRejectedBySourceVerifier);

    string invalidHeightManifestPath = Path.Combine(mipPackageOutput, "invalid-height.manifest.json");
    string invalidHeightManifest = File.ReadAllText(mipPackage.ManifestPath);
    int heightPropertyIndex = invalidHeightManifest.IndexOf("\"heightInBlocks\": 7", StringComparison.Ordinal);
    if (heightPropertyIndex < 0)
        throw new InvalidOperationException("Could not locate the expected mip height in the generated manifest fixture.");
    invalidHeightManifest = invalidHeightManifest.Remove(heightPropertyIndex, "\"heightInBlocks\": 7".Length)
        .Insert(heightPropertyIndex, "\"heightInBlocks\": 8193");
    File.WriteAllText(invalidHeightManifestPath, invalidHeightManifest);
    Xbox360TextureMipPackageVerificationReport invalidHeightVerification =
        new Xbox360TextureMipPackageVerifier().Verify(invalidHeightManifestPath);
    Check("Xenos mip package verifier rejects manifest mip dimensions beyond the plan-reader limit",
        !invalidHeightVerification.IsValid &&
        invalidHeightVerification.Errors.Any(error =>
            error.Contains("invalid dimensions or pitch", StringComparison.OrdinalIgnoreCase)));

    Xbox360TextureMipPackageVerificationReport sourceVerifiedMipPackage =
        new Xbox360TextureMipPackageVerifier().Verify(
            mipPackage.ManifestPath, mipPackageSource);
    Check("Xenos mip package verifier confirms the original source size and SHA-256",
        sourceVerifiedMipPackage.IsValid && sourceVerifiedMipPackage.SourceVerified &&
        sourceVerifiedMipPackage.ActualSourceBytes == mipPackage.Manifest.SourceBytes &&
        sourceVerifiedMipPackage.ActualSourceSha256 == mipPackage.Manifest.SourceSha256);

    string changedMipSource = Path.Combine(temp, "xenos-mip-source-changed.bin");
    byte[] changedMipSourceBytes = File.ReadAllBytes(mipPackageSource);
    changedMipSourceBytes[^1] ^= 0x01;
    File.WriteAllBytes(changedMipSource, changedMipSourceBytes);
    Xbox360TextureMipPackageVerificationReport changedSourceVerification =
        new Xbox360TextureMipPackageVerifier().Verify(
            mipPackage.ManifestPath, changedMipSource);
    Check("Xenos mip package verifier rejects a different original source file",
        !changedSourceVerification.IsValid && !changedSourceVerification.SourceVerified &&
        changedSourceVerification.Errors.Any(error => error.Contains("source", StringComparison.OrdinalIgnoreCase)));

    byte[] tamperedMipPackage = (byte[])mipPackageBytes.Clone();
    tamperedMipPackage[0] ^= 0xFF;
    File.WriteAllBytes(mipPackage.TextureDataPath, tamperedMipPackage);
    Xbox360TextureMipPackageVerificationReport tamperedMipVerification =
        new Xbox360TextureMipPackageVerifier().Verify(mipPackage.ManifestPath);
    File.WriteAllBytes(mipPackage.TextureDataPath, mipPackageBytes);
    Check("Xenos mip package verifier rejects data changed after manifest creation",
        !tamperedMipVerification.IsValid &&
        tamperedMipVerification.Errors.Any(error => error.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)));

    bool mipPackageOverwriteRejected = false;
    try
    {
        _ = new Xbox360TextureMipPackageBuilder().Build(
            mipPackageSource, mipPackageOutput, explicitMipChain);
    }
    catch (IOException) { mipPackageOverwriteRejected = true; }
    Check("Xenos mip package builder refuses to overwrite an existing package",
        mipPackageOverwriteRejected);

    using (var cancelledMipPackage = new CancellationTokenSource())
    {
        cancelledMipPackage.Cancel();
        bool observed = false;
        try
        {
            _ = new Xbox360TextureMipPackageBuilder().Build(
                mipPackageSource, Path.Combine(temp, "cancelled-xenos-mip-package"),
                explicitMipChain, cancelledMipPackage.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("Xenos mip package builder observes cancellation before reading source data", observed);
    }
    bool overlappingMipRangesRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload,
            new[] { explicitMipChain[0], explicitMipChain[1] with { DataOffset = syntheticTiled.Length - 1 } });
    }
    catch (ArgumentException) { overlappingMipRangesRejected = true; }
    Check("Xenos explicit mip-chain conversion rejects overlapping source ranges", overlappingMipRangesRejected);
    bool truncatedMipRangeRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(syntheticTiled,
            new[] { explicitMipChain[0] with { DataOffset = 1 } });
    }
    catch (ArgumentOutOfRangeException) { truncatedMipRangeRejected = true; }
    Check("Xenos explicit mip-chain conversion rejects source ranges beyond the payload", truncatedMipRangeRejected);
    bool emptyMipChainRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(syntheticTiled,
            Array.Empty<Xbox360TextureMipLevelDescriptor>());
    }
    catch (ArgumentOutOfRangeException) { emptyMipChainRejected = true; }
    Check("Xenos explicit mip-chain conversion rejects an empty descriptor list", emptyMipChainRejected);
    bool invalidMipDimensionsRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload,
            new[] { explicitMipChain[0] with { WidthInBlocks = 0 } });
    }
    catch (ArgumentOutOfRangeException) { invalidMipDimensionsRejected = true; }
    Check("Xenos 2D mip-chain conversion rejects invalid block dimensions",
        invalidMipDimensionsRejected);
    bool invalidMipPitchRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload,
            new[] { explicitMipChain[0] with { PitchInBlocks = 31 } });
    }
    catch (ArgumentOutOfRangeException) { invalidMipPitchRejected = true; }
    Check("Xenos 2D mip-chain conversion rejects non-aligned storage pitch",
        invalidMipPitchRejected);
    bool invalidMipBlockSizeRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload,
            new[] { explicitMipChain[0] with { BytesPerBlock = 3 } });
    }
    catch (ArgumentOutOfRangeException) { invalidMipBlockSizeRejected = true; }
    Check("Xenos 2D mip-chain conversion rejects unsupported block sizes",
        invalidMipBlockSizeRejected);
    bool invalidMipEndianRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(twoMipPayload,
            new[] { explicitMipChain[0] with { EndianMode = (Xbox360TextureEndianMode)99 } });
    }
    catch (ArgumentOutOfRangeException) { invalidMipEndianRejected = true; }
    Check("Xenos 2D mip-chain conversion rejects unknown endian modes",
        invalidMipEndianRejected);

    bool nullMipDescriptorRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(
            syntheticTiled, new Xbox360TextureMipLevelDescriptor[] { null! });
    }
    catch (ArgumentException) { nullMipDescriptorRejected = true; }
    Check("Xenos 2D mip-chain conversion rejects null level descriptors",
        nullMipDescriptorRejected);

    bool oversizedMipOutputRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiledMipChain(
            syntheticTiled,
            new[]
            {
                explicitMipChain[0] with
                {
                    WidthInBlocks = 8192,
                    HeightInBlocks = 8192,
                    PitchInBlocks = 8192,
                    BytesPerBlock = 16
                }
            });
    }
    catch (ArgumentOutOfRangeException) { oversizedMipOutputRejected = true; }
    Check("Xenos 2D mip-chain conversion enforces the combined output allocation limit",
        oversizedMipOutputRejected);

    using (var canceledMipChain = new CancellationTokenSource())
    {
        canceledMipChain.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureSurfaceConverter.ConvertTiledMipChain(
                twoMipPayload, explicitMipChain, canceledMipChain.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 2D mip-chain conversion honors cancellation before processing",
            cancellationObserved);
    }

    bool invalidDescriptorRejectedBeforeUntile = false;
    try
    {
        Xbox360TextureSurfaceConverter.ConvertTiled2D(
            Array.Empty<byte>(),
            xenosSurfaceDescriptor with { EndianMode = (Xbox360TextureEndianMode)99 });
    }
    catch (ArgumentOutOfRangeException) { invalidDescriptorRejectedBeforeUntile = true; }
    Check("Xenos surface converter rejects unknown descriptor endian mode before reading source data",
        invalidDescriptorRejectedBeforeUntile);

    using (var canceledXenosConversion = new CancellationTokenSource())
    {
        canceledXenosConversion.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureSurfaceConverter.ConvertTiled2D(
                syntheticTiled, xenosSurfaceDescriptor, canceledXenosConversion.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 2D surface conversion honors cancellation before processing",
            cancellationObserved);
    }

    using (var canceledEndianTransform = new CancellationTokenSource())
    {
        canceledEndianTransform.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureEndian.Apply(
                syntheticLinear, Xbox360TextureEndianMode.Swap8In16,
                canceledEndianTransform.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos endian transformation honors cancellation before allocating its output",
            cancellationObserved);
    }

    bool truncatedXenosPayloadRejected = false;
    try
    {
        Xbox360TextureTiling.Untile2D(
            syntheticTiled.AsSpan(0, 1),
            untileWidth, untileHeight, 32, untileBytesPerBlock);
    }
    catch (InvalidDataException) { truncatedXenosPayloadRejected = true; }
    Check("Xenos 2D untile rejects a source allocation shorter than its referenced addresses",
        truncatedXenosPayloadRejected);

    bool unalignedXenosPitchRejected = false;
    try { Xbox360TextureTiling.GetTiled2DOffset(0, 0, 48, 8); }
    catch (ArgumentOutOfRangeException) { unalignedXenosPitchRejected = true; }
    Check("Xenos 2D address calculation rejects non-32-block-aligned pitches",
        unalignedXenosPitchRejected);

    bool lowBitDepthUntileValid = true;
    foreach (var layout in new[] { (Bytes: 1, AddressPeriod: 128), (Bytes: 2, AddressPeriod: 64) })
    {
        byte[] source = new byte[4096];
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
        {
            long offset = Xbox360TextureTiling.GetTiled2DOffset(
                x, y, 32, layout.Bytes);
            for (int b = 0; b < layout.Bytes; b++)
                source[checked((int)offset) + b] = (byte)(y * 17 + x * 3 + b);
        }

        byte[] output = Xbox360TextureTiling.Untile2D(
            source, 3, 3, 32, layout.Bytes);
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
        for (int b = 0; b < layout.Bytes; b++)
            lowBitDepthUntileValid &= output[(y * 3 + x) * layout.Bytes + b] ==
                (byte)(y * 17 + x * 3 + b);
        lowBitDepthUntileValid &= layout.AddressPeriod == (layout.Bytes == 1 ? 128 : 64);
    }
    Check("Xenos 1- and 2-byte surfaces use 32-block pitch while retaining larger address periods",
        lowBitDepthUntileValid);

    bool undersizedLowBitDepthStorageRejected = false;
    try
    {
        Xbox360TextureTiling.Untile2D(new byte[16], 3, 3, 32, 2);
    }
    catch (InvalidDataException) { undersizedLowBitDepthStorageRejected = true; }
    Check("Xenos untile rejects a source allocation shorter than its highest interleaved address",
        undersizedLowBitDepthStorageRejected);

    bool xenos3DAddressPeriodsValid = true;
    foreach (int bytesPerBlock in new[] { 1, 2, 4, 8, 16 })
    {
        int tileWidth = bytesPerBlock == 1 ? 64 : 32;
        var addresses = new HashSet<long>();
        bool inBounds = true;
        for (int z = 0; z < 8; z++)
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < tileWidth; x++)
        {
            long address = Xbox360Texture3DTiling.GetTiled3DOffset(
                x, y, z, tileWidth, 32, bytesPerBlock);
            addresses.Add(address);
            inBounds &= address >= 0 &&
                address <= (long)tileWidth * 32 * 8 * bytesPerBlock - bytesPerBlock;
        }
        xenos3DAddressPeriodsValid &= addresses.Count == tileWidth * 32 * 8 && inBounds;
    }
    Check("Xenos 3D address mapping is bijective and bounded for every supported block size",
        xenos3DAddressPeriodsValid);

    bool xenia3DReferenceMatches = true;
    foreach (int bytesPerBlock in new[] { 1, 2, 4, 8, 16 })
    {
        int tileWidth = bytesPerBlock == 1 ? 64 : 32;
        for (int z = 0; z < 8; z++)
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < tileWidth; x++)
        {
            long actual = Xbox360Texture3DTiling.GetTiled3DOffset(
                x, y, z, tileWidth, 32, bytesPerBlock);
            long reference = ReferenceXeniaTiled3DOffset(
                x, y, z, tileWidth, 32, bytesPerBlock);
            xenia3DReferenceMatches &= actual == reference;
        }
    }
    Check("Xenos 3D address mapping matches an independent Xenia Tiled3D reference across block sizes and slice boundaries",
        xenia3DReferenceMatches);

    const int volumeWidth = 40, volumeHeight = 20, volumeDepth = 9;
    const int volumePitch = 64, volumePaddedHeight = 32, volumePaddedDepth = 12;
    byte[] syntheticVolume = new byte[volumePitch * volumePaddedHeight * volumePaddedDepth * 4];
    for (int z = 0; z < volumeDepth; z++)
    for (int y = 0; y < volumeHeight; y++)
    for (int x = 0; x < volumeWidth; x++)
    {
        long offset = Xbox360Texture3DTiling.GetTiled3DOffset(
            x, y, z, volumePitch, volumePaddedHeight, 4);
        BinaryPrimitives.WriteInt32LittleEndian(
            syntheticVolume.AsSpan(checked((int)offset), 4), z * 10_000 + y * 100 + x);
    }
    byte[] linearVolume = Xbox360Texture3DTiling.Untile3D(
        syntheticVolume, volumeWidth, volumeHeight, volumeDepth, volumePitch, 4);
    bool volumeOrderValid = true;
    for (int z = 0; z < volumeDepth; z++)
    for (int y = 0; y < volumeHeight; y++)
    for (int x = 0; x < volumeWidth; x++)
    {
        int actual = BinaryPrimitives.ReadInt32LittleEndian(
            linearVolume.AsSpan(((z * volumeHeight + y) * volumeWidth + x) * 4, 4));
        volumeOrderValid &= actual == z * 10_000 + y * 100 + x;
    }
    Check("Xenos 3D untile reconstructs a multi-macro-tile volume across X/Y/Z boundaries",
        volumeOrderValid);
    byte[] retiled3D = Xbox360Texture3DTiling.Tile3D(
        linearVolume, volumeWidth, volumeHeight, volumeDepth,
        volumePitch, 4);
    byte[] retiled3DRoundTrip = Xbox360Texture3DTiling.Untile3D(
        retiled3D, volumeWidth, volumeHeight, volumeDepth, volumePitch, 4);
    Check("Xenos 3D inverse tiler round-trips linear volume blocks across X/Y/Z macro-tile boundaries",
        retiled3DRoundTrip.SequenceEqual(linearVolume) &&
        retiled3D.Length > 0);

    var xenos3DDescriptor = new Xbox360Texture3DDescriptor(
        volumeWidth, volumeHeight, volumeDepth, volumePitch, 4,
        Xbox360TextureEndianMode.Swap8In32);
    byte[] convertedVolume = Xbox360TextureSurfaceConverter3D.ConvertTiled3D(
        syntheticVolume, xenos3DDescriptor);
    Check("Xenos 3D surface converter composes untile and endian stages",
        convertedVolume.SequenceEqual(Xbox360TextureEndian.Apply(
            linearVolume, Xbox360TextureEndianMode.Swap8In32)));
    byte[] encodedVolume = Xbox360TextureSurfaceEncoder.EncodeTiled3D(
        linearVolume, xenos3DDescriptor);
    byte[] encodedVolumeRoundTrip = Xbox360TextureSurfaceConverter3D.ConvertTiled3D(
        encodedVolume, xenos3DDescriptor);
    Check("Xenos 3D encoder and converter round-trip volume blocks with explicit endian handling",
        encodedVolumeRoundTrip.SequenceEqual(linearVolume));
    const int smallVolumeWidth = 8, smallVolumeHeight = 8, smallVolumeDepth = 4;
    const int smallVolumePitch = 32, smallVolumeBytesPerBlock = 4;
    byte[] smallTiledVolume = new byte[smallVolumePitch * 32 * 4 * smallVolumeBytesPerBlock];
    for (int z = 0; z < smallVolumeDepth; z++)
    for (int y = 0; y < smallVolumeHeight; y++)
    for (int x = 0; x < smallVolumeWidth; x++)
    {
        long offset = Xbox360Texture3DTiling.GetTiled3DOffset(
            x, y, z, smallVolumePitch, 32, smallVolumeBytesPerBlock);
        BinaryPrimitives.WriteInt32LittleEndian(
            smallTiledVolume.AsSpan(checked((int)offset), 4), 700_000 + z * 100 + y * 10 + x);
    }
    byte[] volumeMipPayload = new byte[syntheticVolume.Length + smallTiledVolume.Length];
    syntheticVolume.CopyTo(volumeMipPayload, 0);
    smallTiledVolume.CopyTo(volumeMipPayload, syntheticVolume.Length);
    var explicitVolumeMips = new[]
    {
        new Xbox360Texture3DMipLevelDescriptor(0, syntheticVolume.Length,
            volumeWidth, volumeHeight, volumeDepth, volumePitch, 4, Xbox360TextureEndianMode.Swap8In32),
        new Xbox360Texture3DMipLevelDescriptor(syntheticVolume.Length, smallTiledVolume.Length,
            smallVolumeWidth, smallVolumeHeight, smallVolumeDepth, smallVolumePitch,
            smallVolumeBytesPerBlock, Xbox360TextureEndianMode.Swap8In32)
    };
    string volumePlanPath = Path.Combine(temp, "xenos-3d-mip-layout.json");
    File.WriteAllText(volumePlanPath, """
        {
          "schemaVersion":1,
          "levels": [
            { "dataOffset": 0, "dataLength": 98304, "widthInBlocks": 40, "heightInBlocks": 20, "depthInBlocks": 9, "pitchInBlocks": 64, "bytesPerBlock": 4, "endianMode": "Swap8In32" },
            { "dataOffset": 98304, "dataLength": 16384, "widthInBlocks": 8, "heightInBlocks": 8, "depthInBlocks": 4, "pitchInBlocks": 32, "bytesPerBlock": 4, "endianMode": "Swap8In32" }
          ]
        }
        """);
    IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> readVolumePlan =
        new Xbox360Texture3DMipPackagePlanReader().Read(volumePlanPath);
    Check("Xenos 3D mip plan reader loads explicit depth-aware mip descriptors",
        readVolumePlan.SequenceEqual(explicitVolumeMips));
    string duplicateVolumePlanPath = Path.Combine(temp, "xenos-3d-mip-layout-duplicate.json");
    File.WriteAllText(duplicateVolumePlanPath, """
        { "schemaVersion":1, "levels": [
          { "dataOffset": 0, "dataOffset": 1, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "depthInBlocks": 2, "pitchInBlocks": 32, "bytesPerBlock": 4, "endianMode": "None" }
        ] }
        """);
    bool duplicateVolumePlanRejected = false;
    try { _ = new Xbox360Texture3DMipPackagePlanReader().Read(duplicateVolumePlanPath); }
    catch (InvalidDataException) { duplicateVolumePlanRejected = true; }
    Check("Xenos 3D mip plan reader rejects duplicate JSON properties",
        duplicateVolumePlanRejected);
    string invalidVolumePlanPath = Path.Combine(temp, "xenos-3d-mip-layout-invalid-depth.json");
    File.WriteAllText(invalidVolumePlanPath, """
        { "schemaVersion":1, "levels": [
          { "dataOffset": 0, "dataLength": 128, "widthInBlocks": 4, "heightInBlocks": 4, "depthInBlocks": 1025, "pitchInBlocks": 32, "bytesPerBlock": 4, "endianMode": "None" }
        ] }
        """);
    bool invalidVolumePlanRejected = false;
    try { _ = new Xbox360Texture3DMipPackagePlanReader().Read(invalidVolumePlanPath); }
    catch (InvalidDataException) { invalidVolumePlanRejected = true; }
    Check("Xenos 3D mip plan reader rejects depth beyond the supported limit",
        invalidVolumePlanRejected);
    IReadOnlyList<byte[]> convertedVolumeMips =
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(volumeMipPayload, explicitVolumeMips);
    byte[] expectedSmallVolume = Xbox360TextureEndian.Apply(
        Xbox360Texture3DTiling.Untile3D(smallTiledVolume, smallVolumeWidth, smallVolumeHeight,
            smallVolumeDepth, smallVolumePitch, smallVolumeBytesPerBlock),
        Xbox360TextureEndianMode.Swap8In32);
    Check("Xenos 3D explicit mip-chain conversion handles independent volume subresources",
        convertedVolumeMips.Count == 2 &&
        convertedVolumeMips[0].SequenceEqual(convertedVolume) &&
        convertedVolumeMips[1].SequenceEqual(expectedSmallVolume));
    string volumePackageSource = Path.Combine(temp, "xenos-volume-mip-source.bin");
    File.WriteAllBytes(volumePackageSource, volumeMipPayload);
    string volumePackageOutput = Path.Combine(temp, "xenos-volume-mip-package");
    Xbox360TextureMipPackageResult volumePackage =
        new Xbox360Texture3DMipPackageBuilder().Build(
            volumePackageSource, volumePackageOutput, explicitVolumeMips);
    Xbox360TextureMipPackageVerificationReport volumePackageVerification =
        new Xbox360TextureMipPackageVerifier().Verify(
            volumePackage.ManifestPath, volumePackageSource);
    byte[] expectedVolumePackageBytes = convertedVolumeMips.SelectMany(level => level).ToArray();
    Check("Xenos 3D mip package builder publishes depth-aware volume data and verifies source/output hashes",
        volumePackage.Manifest.Levels.Count == 2 &&
        volumePackage.Manifest.Levels[0].DepthInBlocks == volumeDepth &&
        volumePackage.Manifest.Levels[1].DepthInBlocks == smallVolumeDepth &&
        File.ReadAllBytes(volumePackage.TextureDataPath).SequenceEqual(expectedVolumePackageBytes) &&
        volumePackageVerification.IsValid && volumePackageVerification.SourceVerified);
    string invalidVolumeManifestPath = Path.Combine(volumePackageOutput, "invalid-depth.manifest.json");
    string invalidVolumeManifest = File.ReadAllText(volumePackage.ManifestPath)
        .Replace("\"depthInBlocks\": 9", "\"depthInBlocks\": 1025", StringComparison.Ordinal);
    File.WriteAllText(invalidVolumeManifestPath, invalidVolumeManifest);
    Xbox360TextureMipPackageVerificationReport invalidVolumeManifestVerification =
        new Xbox360TextureMipPackageVerifier().Verify(invalidVolumeManifestPath);
    Check("Xenos 3D mip package verifier rejects manifest depth beyond the supported limit",
        !invalidVolumeManifestVerification.IsValid &&
        invalidVolumeManifestVerification.Errors.Any(error =>
            error.Contains("invalid dimensions or pitch/depth", StringComparison.OrdinalIgnoreCase)));
    bool cancelled3DMipPackageObserved = false;
    using (var cancelled3DMipPackage = new CancellationTokenSource())
    {
        cancelled3DMipPackage.Cancel();
        try
        {
            _ = new Xbox360Texture3DMipPackageBuilder().Build(
                volumePackageSource, Path.Combine(temp, "cancelled-xenos-volume-package"),
                explicitVolumeMips, cancelled3DMipPackage.Token);
        }
        catch (OperationCanceledException) { cancelled3DMipPackageObserved = true; }
    }
    Check("Xenos 3D mip package builder observes cancellation before source reads",
        cancelled3DMipPackageObserved);
    bool overlappingVolumeMipRangesRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(volumeMipPayload,
            new[] { explicitVolumeMips[0], explicitVolumeMips[1] with { DataOffset = syntheticVolume.Length - 1 } });
    }
    catch (ArgumentException) { overlappingVolumeMipRangesRejected = true; }
    Check("Xenos 3D explicit mip-chain conversion rejects overlapping source ranges",
        overlappingVolumeMipRangesRejected);
    bool invalidVolumeMipDimensionsRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(volumeMipPayload,
            new[] { explicitVolumeMips[0] with { DepthInBlocks = 0 } });
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeMipDimensionsRejected = true; }
    Check("Xenos 3D explicit mip-chain conversion rejects invalid volume dimensions",
        invalidVolumeMipDimensionsRejected);
    bool invalidVolumeMipPitchRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(volumeMipPayload,
            new[] { explicitVolumeMips[0] with { PitchInBlocks = 31 } });
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeMipPitchRejected = true; }
    Check("Xenos 3D explicit mip-chain conversion rejects non-aligned storage pitch",
        invalidVolumeMipPitchRejected);

    bool nullVolumeMipDescriptorRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(
            volumeMipPayload, new Xbox360Texture3DMipLevelDescriptor[] { null! });
    }
    catch (ArgumentException) { nullVolumeMipDescriptorRejected = true; }
    Check("Xenos 3D mip-chain conversion rejects null level descriptors",
        nullVolumeMipDescriptorRejected);

    bool oversizedVolumeMipOutputRejected = false;
    try
    {
        Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(
            volumeMipPayload,
            new[]
            {
                explicitVolumeMips[0] with
                {
                    WidthInBlocks = 2048,
                    HeightInBlocks = 2048,
                    DepthInBlocks = 1024,
                    PitchInBlocks = 2048,
                    BytesPerBlock = 16
                }
            });
    }
    catch (ArgumentOutOfRangeException) { oversizedVolumeMipOutputRejected = true; }
    Check("Xenos 3D mip-chain conversion enforces the combined output allocation limit",
        oversizedVolumeMipOutputRejected);

    using (var canceledVolumeMipChain = new CancellationTokenSource())
    {
        canceledVolumeMipChain.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(
                volumeMipPayload, explicitVolumeMips, canceledVolumeMipChain.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 3D mip-chain conversion honors cancellation before processing",
            cancellationObserved);
    }

    bool truncatedVolumeRejected = false;
    try
    {
        Xbox360Texture3DTiling.Untile3D(
            syntheticVolume.AsSpan(0, 8), volumeWidth, volumeHeight, volumeDepth, volumePitch, 4);
    }
    catch (InvalidDataException) { truncatedVolumeRejected = true; }
    Check("Xenos 3D untile rejects truncated interleaved source allocation",
        truncatedVolumeRejected);

    using (var canceledVolumeConversion = new CancellationTokenSource())
    {
        canceledVolumeConversion.Cancel();
        bool volumeCancellationObserved = false;
        try
        {
            Xbox360Texture3DTiling.Untile3D(
                syntheticVolume, volumeWidth, volumeHeight, volumeDepth, volumePitch, 4,
                canceledVolumeConversion.Token);
        }
        catch (OperationCanceledException) { volumeCancellationObserved = true; }
        Check("Xenos 3D volume untile honors cancellation", volumeCancellationObserved);
    }

    byte[] endianInput = { 0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef };
    byte[] endianNone = Xbox360TextureEndian.Apply(endianInput, Xbox360TextureEndianMode.None);
    byte[] endian8In16 = Xbox360TextureEndian.Apply(endianInput, Xbox360TextureEndianMode.Swap8In16);
    byte[] endian8In32 = Xbox360TextureEndian.Apply(endianInput, Xbox360TextureEndianMode.Swap8In32);
    byte[] endian16In32 = Xbox360TextureEndian.Apply(endianInput, Xbox360TextureEndianMode.Swap16In32);
    Check("Xenos endian NONE preserves the source bytes",
        endianNone.SequenceEqual(endianInput));
    Check("Xenos endian 8-in-16 swaps bytes within each 16-bit word",
        endian8In16.SequenceEqual(new byte[] { 0x23, 0x01, 0x67, 0x45, 0xab, 0x89, 0xef, 0xcd }));
    Check("Xenos endian 8-in-32 reverses bytes within each 32-bit word",
        endian8In32.SequenceEqual(new byte[] { 0x67, 0x45, 0x23, 0x01, 0xef, 0xcd, 0xab, 0x89 }));
    Check("Xenos endian 16-in-32 swaps 16-bit halves within each 32-bit word",
        endian16In32.SequenceEqual(new byte[] { 0x45, 0x67, 0x01, 0x23, 0xcd, 0xef, 0x89, 0xab }));

    bool invalidEndianLengthRejected = false;
    try
    {
        Xbox360TextureEndian.Apply(new byte[] { 1, 2, 3 }, Xbox360TextureEndianMode.Swap8In32);
    }
    catch (InvalidDataException) { invalidEndianLengthRejected = true; }
    Check("Xenos endian conversion rejects partial words", invalidEndianLengthRejected);

    using (var canceledEndianConversion = new CancellationTokenSource())
    {
        canceledEndianConversion.Cancel();
        bool endianCancellationObserved = false;
        try
        {
            Xbox360TextureEndian.Apply(endianInput, Xbox360TextureEndianMode.Swap8In16,
                canceledEndianConversion.Token);
        }
        catch (OperationCanceledException) { endianCancellationObserved = true; }
        Check("Xenos endian conversion honors cancellation", endianCancellationObserved);
    }

    bool unsupportedEndianModeRejected = false;
    try
    {
        Xbox360TextureEndian.Apply(endianInput, (Xbox360TextureEndianMode)99);
    }
    catch (ArgumentOutOfRangeException) { unsupportedEndianModeRejected = true; }
    Check("Xenos endian conversion rejects unknown mode values", unsupportedEndianModeRejected);

    bool unsupportedBlockSizeRejected = false;
    try { Xbox360TextureTiling.GetTiled2DOffset(0, 0, 32, 3); }
    catch (ArgumentOutOfRangeException) { unsupportedBlockSizeRejected = true; }
    Check("Xenos tiled address calculation rejects unsupported non-power-of-two block sizes",
        unsupportedBlockSizeRejected);

    bool undersizedPitchRejected = false;
    try { Xbox360TextureTiling.Untile2D(new byte[32 * 32 * 4], 33, 1, 32, 4); }
    catch (ArgumentOutOfRangeException) { undersizedPitchRejected = true; }
    Check("Xenos untile rejects pitch smaller than the logical width", undersizedPitchRejected);

    bool invalidBlockSizeRejectedBeforeAllocation = false;
    try
    {
        Xbox360TextureTiling.Untile2D(
            Array.Empty<byte>(), 8192, 8192, 8192, 3);
    }
    catch (ArgumentOutOfRangeException) { invalidBlockSizeRejectedBeforeAllocation = true; }
    Check("Xenos 2D untile rejects invalid block sizes before allocating large output buffers",
        invalidBlockSizeRejectedBeforeAllocation);

    bool invalidBlockSizeRejectedForEmptySurface = false;
    try
    {
        Xbox360TextureTiling.Untile2D(
            Array.Empty<byte>(), 1, 1, 32, 3);
    }
    catch (ArgumentOutOfRangeException) { invalidBlockSizeRejectedForEmptySurface = true; }
    Check("Xenos 2D untile validates block size even when no source blocks are available",
        invalidBlockSizeRejectedForEmptySurface);

    if (args.Length > 0 && Directory.Exists(args[0]))
    {
        string suppliedDemo = Path.GetFullPath(args[0]);
        ScanReport suppliedScan = await new DirectoryAnalyzer().AnalyzeAsync(suppliedDemo);
        Check("Supplied demo project directory scan", suppliedScan.Files.Count == 5);
        string suppliedObj = Path.Combine(suppliedDemo, "Models", "DemoCube.obj");
        ObjInspectionReport suppliedGeometry = new ObjModelInspector().Inspect(suppliedObj);
        Check("Supplied DemoCube OBJ geometry", suppliedGeometry.VertexCount == 8 && suppliedGeometry.FaceCount == 6 && suppliedGeometry.TriangleCount == 12 && suppliedGeometry.InvalidFaceCount == 0);
        Check("Supplied DemoCube missing UV/normal references detected", suppliedGeometry.MissingUvReferenceCount > 0 && suppliedGeometry.MissingNormalReferenceCount > 0);
        PpmInspectionReport suppliedTexture = new PpmTextureInspector().Inspect(Path.Combine(suppliedDemo, "Textures", "DemoTexture.ppm"));
        Check("Supplied demo PPM texture", suppliedTexture.Width == 4 && suppliedTexture.Height == 4 && suppliedTexture.RgbPixels.Length == 48);
        CompatibilityReport suppliedReport = new CompatibilityAnalyzer().Analyze(suppliedScan, CompatibilityProfile.BuiltIns[0]);
        Check("Supplied demo game.json manifest references",
            !suppliedReport.Issues.Any(i =>
                string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase)));
        Check("Supplied demo material dependencies", suppliedReport.MissingMaterialLibraries == 0 && suppliedReport.MissingMaterialDefinitions == 0 && suppliedReport.MissingMaterialTextures == 0);
        ObjPreparationResult suppliedPrep = await new ObjPreparationService().PrepareAsync(suppliedObj, suppliedDemo, Path.Combine(temp, "SuppliedDemoPrepared"));
        Check("Supplied demo OBJ preparation and dependency copy", suppliedPrep.Success && suppliedPrep.TrianglesWritten == 12 && suppliedPrep.DependenciesCopied >= 2);
    }
    else Console.WriteLine("INFO  Supplied demo folder not passed; synthetic regression fixture will still run.");

    using (var preCancelledPreparation = new CancellationTokenSource())
    {
        preCancelledPreparation.Cancel();
        bool preparationCancellationObserved = false;
        try
        {
            await new ObjPreparationService().PrepareAsync(
                Path.Combine(temp, "not-opened.obj"),
                temp,
                Path.Combine(temp, "CancelledPreparation"),
                preCancelledPreparation.Token);
        }
        catch (OperationCanceledException) { preparationCancellationObserved = true; }
        Check("OBJ preparation observes cancellation before touching source and output paths",
            preparationCancellationObserved &&
            !Directory.Exists(Path.Combine(temp, "CancelledPreparation")));
    }

    using (var preCancelledPackageBuild = new CancellationTokenSource())
    {
        preCancelledPackageBuild.Cancel();
        bool packageCancellationObserved = false;
        try
        {
            await new PreparedAssetPackageBuilder().BuildAsync(
                Array.Empty<string>(), temp,
                Path.Combine(temp, "CancelledPackage"),
                preCancelledPackageBuild.Token);
        }
        catch (OperationCanceledException) { packageCancellationObserved = true; }
        catch (ArgumentException) { /* Empty model list is validated before work starts. */ }
        Check("Prepared package builder does not create output for an already-cancelled operation",
            packageCancellationObserved &&
            !Directory.Exists(Path.Combine(temp, "CancelledPackage")));
    }

    string project = Path.Combine(temp, "DemoGame"); Directory.CreateDirectory(project);
    Directory.CreateDirectory(Path.Combine(project, "Models")); Directory.CreateDirectory(Path.Combine(project, "Textures"));
    string ppm = Path.Combine(project, "Textures", "tiny.ppm");
    File.WriteAllText(ppm, "P3\n2 2\n255\n255 0 0  0 255 0\n0 0 255  255 255 255\n");
    string mtl = Path.Combine(project, "Models", "tiny.mtl");
    File.WriteAllText(mtl, "newmtl Demo\nKa 0 0 0\nKd 1 1 1\nKs 0 0 0\nNs 20\nNi 1.45\nTf 0.1 0.2 0.3\nsharpness 60\nPr 0.35\nPm 0.8\nmap_Kd ../Textures/tiny.ppm\nmap_Pr ../Textures/tiny.ppm\n");
    string traversalProject = Path.Combine(temp, "TraversalProject");
    Directory.CreateDirectory(Path.Combine(traversalProject, "Models"));
    string traversalMtl = Path.Combine(traversalProject, "Models", "traversal.mtl");
    File.WriteAllText(traversalMtl, "newmtl Unsafe\nKd 1 1 1\nmap_Kd ../../outside-project.ppm\n");
    Dictionary<string, ObjMaterialDefinition> traversalMaterials =
        new ObjMaterialLoader().Load(new[] { traversalMtl }, traversalProject);
    Check("MTL loader rejects texture paths that escape the project directory",
        traversalMaterials.TryGetValue("Unsafe", out ObjMaterialDefinition? unsafeMaterial) &&
        unsafeMaterial.DiffuseTexturePath is null);

    string objMaterialOptionRoot = Path.Combine(temp, "ObjMaterialOptionProject");
    Directory.CreateDirectory(Path.Combine(objMaterialOptionRoot, "Models"));
    Directory.CreateDirectory(Path.Combine(objMaterialOptionRoot, "Textures"));
    File.WriteAllText(Path.Combine(objMaterialOptionRoot, "Textures", "tiny.ppm"), "fixture");
    string objLoaderUnknownMapSwitchMtl = Path.Combine(objMaterialOptionRoot, "Models", "unsupported-map-option.mtl");
    File.WriteAllText(objLoaderUnknownMapSwitchMtl,
        "newmtl UnsupportedSwitch\nmap_Kd -halo \"../Textures/tiny.ppm\"\n" +
        "newmtl SupportedSwitches\nmap_Kd -clamp on -bm 0.2 \"../Textures/tiny.ppm\"\n" +
        "newmtl HaloMaterial\nd -halo 0.35\n" +
        "newmtl UnterminatedQuote\nmap_Kd \"../Textures/tiny.ppm\n");
    Dictionary<string, ObjMaterialDefinition> objLoaderMapOptionMaterials =
        new ObjMaterialLoader().Load(new[] { objLoaderUnknownMapSwitchMtl }, objMaterialOptionRoot);
    Check("OBJ material loader rejects unknown map switches without treating their arguments as texture paths",
        objLoaderMapOptionMaterials.TryGetValue("UnsupportedSwitch", out ObjMaterialDefinition? objLoaderUnsupportedSwitch) &&
        objLoaderUnsupportedSwitch.DiffuseTexturePath is null);
    Check("OBJ material loader still resolves supported MTL map switches and quoted texture paths",
        objLoaderMapOptionMaterials.TryGetValue("SupportedSwitches", out ObjMaterialDefinition? supportedSwitch) &&
        supportedSwitch.DiffuseTexturePath == Path.Combine(objMaterialOptionRoot, "Textures", "tiny.ppm"));
    string incompleteMapOptionsMtl = Path.Combine(objMaterialOptionRoot, "Models", "incomplete-map-options.mtl");
    File.WriteAllText(incompleteMapOptionsMtl,
        "newmtl MissingOffsetArguments\nmap_Kd -o \"../Textures/tiny.ppm\"\n" +
        "newmtl MissingMinMaxArguments\nmap_Kd -mm 0.2 \"../Textures/tiny.ppm\"\n");
    Dictionary<string, ObjMaterialDefinition> incompleteMapOptionMaterials =
        new ObjMaterialLoader().Load(new[] { incompleteMapOptionsMtl }, objMaterialOptionRoot);
    Check("OBJ material loader rejects map options with missing numeric arguments",
        incompleteMapOptionMaterials.TryGetValue("MissingOffsetArguments", out ObjMaterialDefinition? missingOffset) &&
        missingOffset.DiffuseTexturePath is null &&
        incompleteMapOptionMaterials.TryGetValue("MissingMinMaxArguments", out ObjMaterialDefinition? missingMinMax) &&
        missingMinMax.DiffuseTexturePath is null);
    Check("OBJ material loader preserves d -halo independently from constant opacity",
        objLoaderMapOptionMaterials.TryGetValue("HaloMaterial", out ObjMaterialDefinition? haloMaterial) &&
        haloMaterial.Opacity == 1.0 &&
        haloMaterial.HaloDissolveFactor == 0.35);
    Check("OBJ material loader rejects unterminated quoted texture paths",
        objLoaderMapOptionMaterials.TryGetValue("UnterminatedQuote", out ObjMaterialDefinition? unterminatedQuote) &&
        unterminatedQuote.DiffuseTexturePath is null);

    string obj = Path.Combine(project, "Models", "tiny.obj");
    File.WriteAllText(obj, "mtllib tiny.mtl\no Quad\ng Front\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nvn 0 0 1\nusemtl Demo\nf -4/-4/-1 -3/-3/-1 -2/-2/-1 -1/-1/-1\n");
    File.WriteAllText(Path.Combine(project, "empty.bin"), "");
    File.WriteAllText(Path.Combine(project, "copy.txt"), "same"); Directory.CreateDirectory(Path.Combine(project, "other")); File.WriteAllText(Path.Combine(project, "other", "copy.txt"), "same");
    File.WriteAllText(Path.Combine(project, "opaque.fbx"), "synthetic unsupported model fixture");

    var scanner = new DirectoryAnalyzer();
    ScanReport scan = await scanner.AnalyzeAsync(project);
    Check("Directory scanning", scan.Files.Count == 7);

    var inspector = new ObjModelInspector();
    ObjInspectionReport geometry = inspector.Inspect(obj);
    Check("OBJ parsing and negative indices", geometry.VertexCount == 4 && geometry.FaceCount == 1 && geometry.TriangleCount == 2 && geometry.InvalidFaceCount == 0);
    Check("UV and normal references", geometry.MissingUvReferenceCount == 0 && geometry.MissingNormalReferenceCount == 0);

    ObjMeshPart tangentPart = new ObjMeshLoader().Load(obj).Parts[0];
    Check("OBJ import generates one normalized tangent frame per render vertex",
        tangentPart.Tangents is { Count: > 0 } &&
        tangentPart.Tangents.Count == tangentPart.Mesh.Positions.Count &&
        tangentPart.Tangents.Select((tangent, index) => (tangent, index)).All(pair =>
            double.IsFinite(pair.tangent.Direction.X) &&
            double.IsFinite(pair.tangent.Direction.Y) &&
            double.IsFinite(pair.tangent.Direction.Z) &&
            Math.Abs(pair.tangent.Direction.Length - 1.0) < 0.000001 &&
            Math.Abs(Vector3D.DotProduct(pair.tangent.Direction, tangentPart.Mesh.Normals[pair.index])) < 0.000001 &&
            pair.tangent.Handedness is -1.0 or 1.0));
    Check("Object/group/material declarations", geometry.ObjectDeclarationCount == 1 && geometry.GroupDeclarationCount == 1 && geometry.MaterialAssignmentCount == 1);

    string concaveObj = Path.Combine(project, "Models", "concave.obj");
    File.WriteAllText(concaveObj,
        "v 0 0 0\nv 3 0 0\nv 3 1 0\nv 1 1 0\nv 1 2 0\nv 3 2 0\nv 3 3 0\nv 0 3 0\nf 1 2 3 4 5 6 7 8\n");
    ObjMeshData concaveMesh = new ObjMeshLoader().Load(concaveObj);
    MeshGeometry3D concaveGeometry = concaveMesh.Parts[0].Mesh;
    double concaveTriangleArea = 0;
    for (int i = 0; i < concaveGeometry.TriangleIndices.Count; i += 3)
    {
        Point3D a = concaveGeometry.Positions[concaveGeometry.TriangleIndices[i]];
        Point3D b = concaveGeometry.Positions[concaveGeometry.TriangleIndices[i + 1]];
        Point3D d = concaveGeometry.Positions[concaveGeometry.TriangleIndices[i + 2]];
        concaveTriangleArea += Math.Abs(Vector3D.CrossProduct(b - a, d - a).Z) / 2.0;
    }
    Check("OBJ ear clipping triangulates concave polygons without filling the notch",
        concaveGeometry.TriangleIndices.Count == 18 &&
        Math.Abs(concaveTriangleArea - 7.0) < 0.000001);

    ObjPreparationResult concavePreparation = await new ObjPreparationService().PrepareAsync(
        concaveObj, project, Path.Combine(temp, "ConcavePrepared"));
    ObjMeshData preparedConcaveMesh = new ObjMeshLoader().Load(concavePreparation.Output);
    MeshGeometry3D preparedConcaveGeometry = preparedConcaveMesh.Parts[0].Mesh;
    double preparedConcaveArea = 0;
    for (int i = 0; i < preparedConcaveGeometry.TriangleIndices.Count; i += 3)
    {
        Point3D a = preparedConcaveGeometry.Positions[preparedConcaveGeometry.TriangleIndices[i]];
        Point3D b = preparedConcaveGeometry.Positions[preparedConcaveGeometry.TriangleIndices[i + 1]];
        Point3D d = preparedConcaveGeometry.Positions[preparedConcaveGeometry.TriangleIndices[i + 2]];
        preparedConcaveArea += Math.Abs(Vector3D.CrossProduct(b - a, d - a).Z) / 2.0;
    }
    Check("OBJ preparation uses ear clipping for concave polygons without filling the notch",
        concavePreparation.TrianglesWritten == 6 &&
        preparedConcaveGeometry.TriangleIndices.Count == 18 &&
        Math.Abs(preparedConcaveArea - 7.0) < 0.000001);

    string tinyConcaveObj = Path.Combine(project, "Models", "concave-tiny.obj");
    File.WriteAllText(tinyConcaveObj,
        "v 0 0 0\nv 3e-7 0 0\nv 3e-7 1e-7 0\nv 1e-7 1e-7 0\n" +
        "v 1e-7 2e-7 0\nv 3e-7 2e-7 0\nv 3e-7 3e-7 0\nv 0 3e-7 0\n" +
        "f 1 2 3 4 5 6 7 8\n");
    ObjMeshData tinyConcaveMesh = new ObjMeshLoader().Load(tinyConcaveObj);
    MeshRepairResult tinyConcaveRepair = await new MeshRepairOptimizationService().RepairAsync(
        tinyConcaveObj, Path.Combine(temp, "MeshRepair", "concave-tiny-repaired.obj"));
    Check("OBJ importer triangulates tiny concave polygons without a fixed world-unit cutoff",
        tinyConcaveMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 18);
    Check("OBJ importer generates correctly oriented normals for tiny concave polygons",
        tinyConcaveMesh.Parts.SelectMany(part => part.Mesh.Normals).All(normal => Math.Abs(normal.Z) > 0.99));
    Check("Mesh repair triangulates tiny concave polygons without invalid-face fallbacks",
        tinyConcaveRepair.OutputTriangles == 6 &&
        tinyConcaveRepair.InvalidFacesPreservedAsComments == 0);

    string hugeCoordinatesObj = Path.Combine(project, "Models", "huge-coordinates.obj");
    File.WriteAllText(hugeCoordinatesObj,
        "v 0 0 0\nv 1e200 0 0\nv 1e200 1e200 0\nv 0 1e200 0\nf 1 2 3 4\n");
    ObjMeshData hugeCoordinatesMesh = new ObjMeshLoader().Load(hugeCoordinatesObj);
    Check("OBJ importer triangulates large finite coordinates without normal overflow",
        hugeCoordinatesMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 6 &&
        hugeCoordinatesMesh.Parts.SelectMany(part => part.Mesh.Normals).All(normal =>
            double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z) &&
            Math.Abs(normal.Z) > 0.99));

    string homogeneousVertexObj = Path.Combine(project, "Models", "homogeneous-vertices.obj");
    File.WriteAllText(homogeneousVertexObj,
        "v 2 0 0 2 1 0 0\nv 0 2 0 1 0 0\nv 0 0 2 1 1 1\nf 1 2 3\n");
    ObjMeshData homogeneousVertexMesh = new ObjMeshLoader().Load(homogeneousVertexObj);
    Point3D[] homogeneousPositions = homogeneousVertexMesh.Parts.SelectMany(part => part.Mesh.Positions).ToArray();
    Check("OBJ importer divides homogeneous xyz by w while preserving extended vertex-color xyz",
        homogeneousPositions.Any(p => p.X == 1 && p.Y == 0 && p.Z == 0) &&
        homogeneousPositions.Any(p => p.X == 0 && p.Y == 2 && p.Z == 0) &&
        homogeneousPositions.Any(p => p.X == 0 && p.Y == 0 && p.Z == 2));

    string homogeneousRepairPath = Path.Combine(project, "Models", "homogeneous-vertices.repaired.obj");
    MeshRepairResult homogeneousRepair = new MeshRepairOptimizationService().Repair(
        homogeneousVertexObj, homogeneousRepairPath, new MeshRepairOptions(QualityPercent: 100));
    ObjMeshData homogeneousRepairedMesh = new ObjMeshLoader().Load(homogeneousRepairPath);
    Check("Mesh repair uses homogeneous Cartesian positions and preserves a valid weighted OBJ output",
        homogeneousRepair.OutputTriangles == 1 &&
        homogeneousRepairedMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 3 &&
        homogeneousRepairedMesh.Parts.SelectMany(part => part.Mesh.Positions).Any(p => p.X == 1 && p.Y == 0 && p.Z == 0));

    string tinyToleranceRepairSource = Path.Combine(project, "Models", "repair-tiny-tolerance.obj");
    File.WriteAllText(tinyToleranceRepairSource,
        "v 0 0 0\nv 1.5e-200 0 0\nv 0 1.5e-200 0\nf 1 2 3\n");
    MeshRepairResult tinyToleranceRepair = new MeshRepairOptimizationService().Repair(
        tinyToleranceRepairSource,
        Path.Combine(project, "Models", "repair-tiny-tolerance-output.obj"),
        new MeshRepairOptions(DuplicateTolerance: 1e-200));
    Check("Mesh repair does not merge vertices farther than tolerance when squared distances underflow",
        tinyToleranceRepair.DuplicateVerticesMerged == 0 &&
        tinyToleranceRepair.OutputVertices == 3 &&
        tinyToleranceRepair.OutputTriangles == 1);

    string hugeToleranceRepairSource = Path.Combine(project, "Models", "repair-huge-tolerance.obj");
    File.WriteAllText(hugeToleranceRepairSource,
        "v 0 0 0\nv 1.5e200 0 0\nv 0 1.5e200 0\nf 1 2 3\n");
    MeshRepairResult hugeToleranceRepair = new MeshRepairOptimizationService().Repair(
        hugeToleranceRepairSource,
        Path.Combine(project, "Models", "repair-huge-tolerance-output.obj"),
        new MeshRepairOptions(DuplicateTolerance: 1e200));
    Check("Mesh repair does not merge vertices farther than tolerance when squared distances overflow",
        hugeToleranceRepair.DuplicateVerticesMerged == 0 &&
        hugeToleranceRepair.OutputVertices == 3 &&
        hugeToleranceRepair.OutputTriangles == 1);

    string tinyDefaultToleranceSource = Path.Combine(project, "Models", "repair-tiny-default-tolerance.obj");
    File.WriteAllText(tinyDefaultToleranceSource,
        "v 0 0 0\nv 1e-200 0 0\nv 0 1e-200 0\n" +
        "v 1.0000001e-200 0 0\nv 1e-200 1e-200 0\n" +
        "f 1 2 3\nf 4 5 3\n");
    MeshRepairResult tinyDefaultToleranceRepair = new MeshRepairOptimizationService().Repair(
        tinyDefaultToleranceSource,
        Path.Combine(project, "Models", "repair-tiny-default-tolerance-output.obj"),
        new MeshRepairOptions());
    Check("Mesh repair derives a non-zero default welding tolerance for tiny finite models",
        tinyDefaultToleranceRepair.DuplicateVerticesMerged == 1 &&
        tinyDefaultToleranceRepair.OutputTriangles == 2);

    string hugeDefaultToleranceSource = Path.Combine(project, "Models", "repair-huge-default-tolerance.obj");
    File.WriteAllText(hugeDefaultToleranceSource,
        "v 0 0 0\nv 1e200 0 0\nv 0 1e200 0\n" +
        "v 1.0000001e200 0 0\nv 1e200 1e200 0\n" +
        "f 1 2 3\nf 4 5 3\n");
    MeshRepairResult hugeDefaultToleranceRepair = new MeshRepairOptimizationService().Repair(
        hugeDefaultToleranceSource,
        Path.Combine(project, "Models", "repair-huge-default-tolerance-output.obj"),
        new MeshRepairOptions());
    Check("Mesh repair derives a finite default welding tolerance for huge finite models",
        hugeDefaultToleranceRepair.DuplicateVerticesMerged == 1 &&
        hugeDefaultToleranceRepair.OutputTriangles == 2);



    string extremeNormalsObj = Path.Combine(project, "Models", "extreme-normals.obj");
    File.WriteAllText(extremeNormalsObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 2 0 0\nv 3 0 0\nv 2 1 0\n" +
        "vn 1e308 0 0\nvn 1e-300 0 0\nf 1//1 2//1 3//1\nf 4//2 5//2 6//2\n");
    ObjMeshData extremeNormalsMesh = new ObjMeshLoader().Load(extremeNormalsObj);
    Check("OBJ importer normalizes huge and tiny explicit normals without overflow or underflow",
        extremeNormalsMesh.Parts.SelectMany(part => part.Mesh.Normals).All(normal =>
            double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z) &&
            Math.Abs(normal.X - 1.0) < 0.000001 && Math.Abs(normal.Y) < 0.000001 && Math.Abs(normal.Z) < 0.000001));

    string oversizedLineObj = Path.Combine(project, "Models", "oversized-line.obj");
    File.WriteAllText(oversizedLineObj,
        "#" + new string('x', 8 * 1024 * 1024) + "\n" +
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    ObjMeshData oversizedLineMesh = new ObjMeshLoader().Load(oversizedLineObj);
    Check("OBJ importer skips oversized lines safely and continues parsing",
        oversizedLineMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 3 &&
        oversizedLineMesh.Warnings.Any(warning => warning.Contains("safety limit", StringComparison.OrdinalIgnoreCase)));

    string oversizedObj = Path.Combine(project, "Models", "oversized-file.obj");
    using (var oversizedStream = new FileStream(oversizedObj, FileMode.CreateNew, FileAccess.Write))
        oversizedStream.SetLength(512L * 1024 * 1024 + 1);
    bool oversizedFileRejected = false;
    try { new ObjMeshLoader().Load(oversizedObj); }
    catch (InvalidDataException) { oversizedFileRejected = true; }
    Check("OBJ importer rejects files above its 512 MiB safety limit", oversizedFileRejected);
    bool oversizedQualityFileRejected = false;
    try { new MeshQualityAnalyzer().Analyze(oversizedObj); }
    catch (InvalidDataException) { oversizedQualityFileRejected = true; }
    Check("Mesh quality analysis rejects files above its 512 MiB safety limit", oversizedQualityFileRejected);

    bool oversizedQualityLineRejected = false;
    try { new MeshQualityAnalyzer().Analyze(oversizedLineObj); }
    catch (InvalidDataException) { oversizedQualityLineRejected = true; }
    Check("Mesh quality analysis rejects lines above its 8 MiB safety limit", oversizedQualityLineRejected);

    string excessiveTopologyObj = Path.Combine(project, "Models", "excessive-topology.obj");
    using (var topologyWriter = new StreamWriter(excessiveTopologyObj))
    {
        for (int i = 0; i < 10; i++)
            topologyWriter.WriteLine($"v {i} 0 0");
        for (int i = 0; i < 100_001; i++)
            topologyWriter.WriteLine("f 1 2 3 4 5 6 7 8 9 10");
    }
    bool excessiveTopologyRejected = false;
    try { new MeshQualityAnalyzer().Analyze(excessiveTopologyObj); }
    catch (InvalidDataException) { excessiveTopologyRejected = true; }
    Check("Mesh quality analysis bounds aggregate face corners before allocating topology data", excessiveTopologyRejected);
    bool oversizedRepairFileRejected = false;
    try
    {
        new MeshRepairOptimizationService().Repair(
            oversizedObj,
            Path.Combine(project, "Models", "oversized-file.repaired.obj"),
            new MeshRepairOptions());
    }
    catch (InvalidDataException) { oversizedRepairFileRejected = true; }
    Check("Mesh repair rejects files above its 512 MiB safety limit before reading them", oversizedRepairFileRejected);

    bool oversizedRepairLineRejected = false;
    try
    {
        new MeshRepairOptimizationService().Repair(
            oversizedLineObj,
            Path.Combine(project, "Models", "oversized-line.repaired.obj"),
            new MeshRepairOptions());
    }
    catch (InvalidDataException) { oversizedRepairLineRejected = true; }
    Check("Mesh repair rejects individual lines above its 8 MiB safety limit", oversizedRepairLineRejected);


    string excessiveLineCountObj = Path.Combine(project, "Models", "excessive-line-count.obj");
    File.WriteAllText(excessiveLineCountObj, new string('\n', 4_000_001));
    bool excessiveObjLinesRejected = false;
    try { new ObjMeshLoader().Load(excessiveLineCountObj); }
    catch (InvalidDataException ex) { excessiveObjLinesRejected = ex.Message.Contains("line-count", StringComparison.OrdinalIgnoreCase); }
    Check("OBJ importer rejects files above its four-million-line safety limit", excessiveObjLinesRejected);

    string oversizedPolygonObj = Path.Combine(project, "Models", "oversized-polygon.obj");
    var oversizedPolygonText = new System.Text.StringBuilder();
    for (int i = 0; i < 257; i++)
    {
        double angle = 2.0 * Math.PI * i / 257;
        oversizedPolygonText.Append("v ")
            .Append(Math.Cos(angle).ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(' ')
            .Append(Math.Sin(angle).ToString("R", System.Globalization.CultureInfo.InvariantCulture))
            .Append(" 0\n");
    }
    oversizedPolygonText.Append("f 1 2 3\n");
    oversizedPolygonText.Append("f");
    for (int i = 1; i <= 257; i++) oversizedPolygonText.Append(' ').Append(i);
    oversizedPolygonText.Append('\n');
    File.WriteAllText(oversizedPolygonObj, oversizedPolygonText.ToString());
    ObjMeshData oversizedPolygonMesh = new ObjMeshLoader().Load(oversizedPolygonObj);
    Check("OBJ importer rejects polygons above the 256-corner triangulation safety limit",
        oversizedPolygonMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 3 &&
        oversizedPolygonMesh.Warnings.Any(warning => warning.Contains("number of vertices", StringComparison.OrdinalIgnoreCase)));

    MeshRepairResult oversizedPolygonRepair = new MeshRepairOptimizationService().Repair(
        oversizedPolygonObj,
        Path.Combine(project, "Models", "oversized-polygon.repaired.obj"),
        new MeshRepairOptions());
    string oversizedPolygonOutput = File.ReadAllText(oversizedPolygonRepair.OutputPath);
    Check("Mesh repair preserves polygons above the 256-corner safety limit as comments",
        oversizedPolygonRepair.InvalidFacesPreservedAsComments == 1 &&
        oversizedPolygonOutput.Contains("invalid source face preserved as comment", StringComparison.OrdinalIgnoreCase));

    string tinyUvObj = Path.Combine(project, "Models", "tiny-generated-uv.obj");
    File.WriteAllText(tinyUvObj,
        "v 0 0 0\nv 0.000000001 0 0\nv 0 0.000000001 0\nf 1 2 3\n");
    ObjMeshData tinyUvMesh = new ObjMeshLoader().Load(tinyUvObj);
    var tinyUvs = tinyUvMesh.Parts.SelectMany(part => part.Mesh.TextureCoordinates).ToArray();
    Check("OBJ importer generates non-collapsed UVs for tiny-scale geometry",
        tinyUvs.Length == 3 &&
        tinyUvs.Max(uv => uv.X) - tinyUvs.Min(uv => uv.X) > 0.5 &&
        tinyUvs.Max(uv => uv.Y) - tinyUvs.Min(uv => uv.Y) > 0.5);

    string offsetConcaveObj = Path.Combine(project, "Models", "concave-large-offset.obj");
    File.WriteAllText(offsetConcaveObj,
        "v 1000000000000 1000000000000 0\n" +
        "v 1000000000003 1000000000000 0\n" +
        "v 1000000000003 1000000000001 0\n" +
        "v 1000000000001 1000000000001 0\n" +
        "v 1000000000001 1000000000002 0\n" +
        "v 1000000000003 1000000000002 0\n" +
        "v 1000000000003 1000000000003 0\n" +
        "v 1000000000000 1000000000003 0\n" +
        "f 1 2 3 4 5 6 7 8\n");
    ObjMeshData offsetConcaveMesh = new ObjMeshLoader().Load(offsetConcaveObj);
    MeshRepairResult offsetConcaveRepair = await new MeshRepairOptimizationService().RepairAsync(
        offsetConcaveObj, Path.Combine(temp, "MeshRepair", "concave-large-offset-repaired.obj"));
    Check("Concave triangulation remains stable at large world-coordinate offsets",
        offsetConcaveMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 18 &&
        offsetConcaveRepair.OutputTriangles == 6 &&
        offsetConcaveRepair.InvalidFacesPreservedAsComments == 0);

    string malformedLoaderObj = Path.Combine(project, "Models", "malformed-face-corners.obj");
    File.WriteAllText(malformedLoaderObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvn 0 0 1\n" +
        "f 1 2 3\nf 1/ 2/1 3/1\nf 1// 2//1 3//1\nf 1/1/1/2 2/1/1 3/1/1\n");
    ObjMeshData malformedLoaderMesh = new ObjMeshLoader().Load(malformedLoaderObj);
    Check("OBJ loader rejects malformed face-corner forms while keeping valid geometry",
        malformedLoaderMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 3 &&
        malformedLoaderMesh.Warnings.Any(w => w.Contains("invalid face", StringComparison.OrdinalIgnoreCase)));

    string concaveRepairOutput = Path.Combine(temp, "MeshRepair", "concave-repaired.obj");
    MeshRepairResult concaveRepair = await new MeshRepairOptimizationService().RepairAsync(concaveObj, concaveRepairOutput);
    MeshGeometry3D repairedConcaveGeometry = new ObjMeshLoader().Load(concaveRepairOutput).Parts[0].Mesh;
    double repairedConcaveArea = 0;
    for (int i = 0; i < repairedConcaveGeometry.TriangleIndices.Count; i += 3)
    {
        Point3D a = repairedConcaveGeometry.Positions[repairedConcaveGeometry.TriangleIndices[i]];
        Point3D b = repairedConcaveGeometry.Positions[repairedConcaveGeometry.TriangleIndices[i + 1]];
        Point3D c = repairedConcaveGeometry.Positions[repairedConcaveGeometry.TriangleIndices[i + 2]];
        repairedConcaveArea += Math.Abs(Vector3D.CrossProduct(b - a, c - a).Z) / 2.0;
    }
    Check("Mesh repair ear-clips concave polygons without filling the notch",
        concaveRepair.OutputTriangles == 6 &&
        repairedConcaveGeometry.TriangleIndices.Count == 18 &&
        Math.Abs(repairedConcaveArea - 7.0) < 0.000001);

    string selfIntersectingRepairSource = Path.Combine(project, "Models", "repair-self-intersecting.obj");
    File.WriteAllText(selfIntersectingRepairSource,
        "v 0 0 0\nv 2 2 0\nv 0 2 0\nv 2 0 0\nf 1 2 3 4\n");
    string selfIntersectingRepairOutput = Path.Combine(temp, "MeshRepair", "repair-self-intersecting-output.obj");
    MeshRepairResult selfIntersectingRepair = await new MeshRepairOptimizationService().RepairAsync(
        selfIntersectingRepairSource, selfIntersectingRepairOutput);
    Check("Mesh repair rejects self-intersecting polygons without emitting invalid triangles",
        selfIntersectingRepair.OutputTriangles == 0 &&
        selfIntersectingRepair.InvalidFacesPreservedAsComments == 1 &&
        File.ReadAllText(selfIntersectingRepairOutput).Contains("invalid source face preserved as comment"));

    MeshTopologyResult concaveTopology = new MeshTopologyAnalyzer().Analyze(concaveObj);
    Check("Topology analysis uses the same concave ear-clipped triangles as OBJ loading",
        concaveTopology.TriangleCount == 6 &&
        concaveTopology.BoundaryEdgeCount == 8 &&
        concaveTopology.NonManifoldEdgeCount == 0);

    string clockwiseConcaveObj = Path.Combine(project, "Models", "concave-clockwise.obj");
    File.WriteAllText(clockwiseConcaveObj,
        "v 0 3 0\nv 3 3 0\nv 3 2 0\nv 1 2 0\nv 1 1 0\nv 3 1 0\nv 3 0 0\nv 0 0 0\nf 1 2 3 4 5 6 7 8\n");
    ObjMeshData clockwiseConcaveMesh = new ObjMeshLoader().Load(clockwiseConcaveObj);
    Check("OBJ ear clipping preserves clockwise polygon winding",
        clockwiseConcaveMesh.Parts[0].Mesh.TriangleIndices.Count == 18 &&
        clockwiseConcaveMesh.Parts[0].Mesh.Normals.All(n => n.Z < -0.99));

    string selfIntersectingObj = Path.Combine(project, "Models", "self-intersecting.obj");
    File.WriteAllText(selfIntersectingObj,
        "v -1 0 0\nv 0 1 0\nv 1 0 0\n" +
        "v 0 0 0\nv 3 3 0\nv 0 3 0\nv 3 0 0\nv 1 2 0\n" +
        "f 1 2 3\nf 4 5 6 7 8\n");
    ObjMeshData selfIntersectingMesh = new ObjMeshLoader().Load(selfIntersectingObj);
    Check("OBJ importer skips self-intersecting polygons with a warning",
        selfIntersectingMesh.Parts.Sum(part => part.Mesh.TriangleIndices.Count) == 3 &&
        selfIntersectingMesh.Warnings.Any(w => w.Contains("could not be triangulated safely", StringComparison.OrdinalIgnoreCase)));

    string duplicateCornerObj = Path.Combine(project, "Models", "duplicate-corner.obj");
    File.WriteAllText(duplicateCornerObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 2 3 4\n");
    bool duplicateCornerRejected = false;
    try { new ObjMeshLoader().Load(duplicateCornerObj); }
    catch (InvalidDataException) { duplicateCornerRejected = true; }
    Check("OBJ importer rejects polygons with consecutive duplicate corners", duplicateCornerRejected);

    string qualityObj = Path.Combine(project, "Models", "quality.obj");
    File.WriteAllText(qualityObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 0\nf 1 2 3\nf 1 1 4\n");
    MeshQualityResult quality = new MeshQualityAnalyzer().Analyze(qualityObj);

using (var cancelledObjQuality = new CancellationTokenSource())
{
    cancelledObjQuality.Cancel();
    bool cancellationObserved = false;
    try { new MeshQualityAnalyzer().Analyze(qualityObj, cancelledObjQuality.Token); }
    catch (OperationCanceledException) { cancellationObserved = true; }
    Check("OBJ mesh quality analysis honors pre-cancelled tokens", cancellationObserved);
}
    Check("Mesh quality detects duplicate positions", quality.DuplicatePositionCount == 1 && quality.UniquePositionCount == 3);
    Check("Mesh quality detects degenerate triangles", quality.DegenerateTriangleCount == 1 && quality.TriangleCount == 2);

// Additional mesh quality tolerance and winding regression tests.
string toleranceObj = Path.Combine(project, "Models", "quality-tolerance.obj");
File.WriteAllText(toleranceObj,
    "v 0 0 0\nv 0.0000009 0 0\nv 1 0 0\nf 1 2 3\n");
MeshQualityResult toleranceQuality = new MeshQualityAnalyzer().Analyze(toleranceObj);
Check("Mesh quality detects close vertices across spatial buckets",
    toleranceQuality.DuplicatePositionCount == 1);

string outsideToleranceObj = Path.Combine(project, "Models", "quality-outside-tolerance.obj");
File.WriteAllText(outsideToleranceObj,
    "v 0 0 0\nv 0.0000011 0 0\nv 1 0 0\nf 1 2 3\n");
MeshQualityResult outsideToleranceQuality = new MeshQualityAnalyzer().Analyze(outsideToleranceObj);
Check("Mesh quality preserves vertices outside tolerance",
    outsideToleranceQuality.DuplicatePositionCount == 0);

string consistentWindingObj = Path.Combine(project, "Models", "quality-consistent-winding.obj");
File.WriteAllText(consistentWindingObj,
    "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\n");
MeshQualityResult consistentWinding = new MeshQualityAnalyzer().Analyze(consistentWindingObj);
Check("Mesh quality accepts consistent adjacent face winding",
    consistentWinding.InconsistentWindingEdgeCount == 0);

string inconsistentWindingObj = Path.Combine(project, "Models", "quality-inconsistent-winding.obj");
File.WriteAllText(inconsistentWindingObj,
    "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3\nf 1 4 3\n");
MeshQualityResult inconsistentWinding = new MeshQualityAnalyzer().Analyze(inconsistentWindingObj);
Check("Mesh quality detects inconsistent adjacent face winding",
    inconsistentWinding.InconsistentWindingEdgeCount == 1);

string nonManifoldWindingObj = Path.Combine(project, "Models", "quality-nonmanifold-winding.obj");
File.WriteAllText(nonManifoldWindingObj,
    "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 -1 0\nv 0 0 1\nf 1 2 3\nf 1 2 4\nf 1 2 5\n");
MeshQualityResult nonManifoldWinding = new MeshQualityAnalyzer().Analyze(nonManifoldWindingObj);
Check("Mesh quality excludes edges shared by more than two faces from winding count",
    nonManifoldWinding.InconsistentWindingEdgeCount == 0);
Check("Mesh quality separately detects non-manifold edges shared by three faces",
    nonManifoldWinding.NonManifoldEdgeCount == 1);

string malformedQualityObj = Path.Combine(project, "Models", "quality-malformed.obj");
File.WriteAllText(malformedQualityObj,
    "v 0 0 0\nv NaN 1 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\nf 0 2 3\n");
MeshQualityResult malformedQuality = new MeshQualityAnalyzer().Analyze(malformedQualityObj);
Check("Mesh quality tolerates malformed vertex declarations and counts invalid faces",
    malformedQuality.VertexCount == 3 && malformedQuality.InvalidFaceCount == 2 && malformedQuality.TriangleCount == 1);

string scaleInvariantQualityObj = Path.Combine(project, "Models", "quality-scale-invariant.obj");
File.WriteAllText(scaleInvariantQualityObj,
    "v 0 0 0\nv 1e-100 0 0\nv 0 1e-100 0\n" +
    "v 0 0 0\nv 1e200 0 0\nv 0 1e200 0\n" +
    "f 1 2 3\nf 4 5 6\n");
MeshQualityResult scaleInvariantQuality = new MeshQualityAnalyzer().Analyze(scaleInvariantQualityObj);
Check("Mesh quality accepts tiny and huge finite triangles without scale-based false degeneracy",
    scaleInvariantQuality.VertexCount == 6 &&
    scaleInvariantQuality.TriangleCount == 2 &&
    scaleInvariantQuality.DegenerateTriangleCount == 0);

string homogeneousQualityObj = Path.Combine(project, "Models", "quality-homogeneous.obj");
File.WriteAllText(homogeneousQualityObj,
    "v 1 2 3\nv 2 4 6 2\nv 0 0 0 0\n");
MeshQualityResult homogeneousQuality = new MeshQualityAnalyzer().Analyze(homogeneousQualityObj);
Check("Mesh quality analyzer normalizes OBJ homogeneous coordinates and rejects zero weights",
    homogeneousQuality.VertexCount == 2 && homogeneousQuality.DuplicatePositionCount == 1);

string homogeneousColorQualityObj = Path.Combine(project, "Models", "quality-homogeneous-color.obj");
File.WriteAllText(homogeneousColorQualityObj,
    "v 1 2 3\nv 2 4 6 2 1 0 0\n");
MeshQualityResult homogeneousColorQuality = new MeshQualityAnalyzer().Analyze(homogeneousColorQualityObj);
Check("Mesh quality normalizes homogeneous OBJ vertices followed by RGB color components",
    homogeneousColorQuality.VertexCount == 2 && homogeneousColorQuality.DuplicatePositionCount == 1);

string extremeBucketQualityObj = Path.Combine(project, "Models", "quality-extreme-bucket.obj");
File.WriteAllText(extremeBucketQualityObj,
    "v 1e305 0 0\nv 1e305 0 0\nv -1e305 0 0\nv 0 1 0\nf 1 3 4\n");
MeshQualityResult extremeBucketQuality = new MeshQualityAnalyzer().Analyze(extremeBucketQualityObj);
Check("Mesh quality buckets extreme finite coordinates without collapsing unrelated positions",
    extremeBucketQuality.VertexCount == 4 &&
    extremeBucketQuality.DuplicatePositionCount == 1 &&
    extremeBucketQuality.UniquePositionCount == 3);

string largerQualityObj = Path.Combine(project, "Models", "quality-larger.obj");
using (var largeWriter = new StreamWriter(largerQualityObj))
{
    for (int i = 0; i < 10000; i++)
        largeWriter.WriteLine($"v {i} 0 0");
    largeWriter.WriteLine("f 1 2 3");
}
MeshQualityResult largerQuality = new MeshQualityAnalyzer().Analyze(largerQualityObj);
Check("Mesh quality processes a larger 10,000-vertex OBJ fixture",
    largerQuality.VertexCount == 10000 && largerQuality.TriangleCount == 1 && largerQuality.InvalidFaceCount == 0);

ScanReport windingScan = await new DirectoryAnalyzer().AnalyzeAsync(project);
CompatibilityReport windingReport = new CompatibilityAnalyzer().Analyze(windingScan, CompatibilityProfile.BuiltIns[0]);
Check("Compatibility report exposes per-asset winding findings",
    windingReport.Assets.Any(a => a.Asset.EndsWith("quality-inconsistent-winding.obj", StringComparison.OrdinalIgnoreCase) && a.InconsistentWindingEdgeCount == 1));
Check("Compatibility analyzer emits actionable winding warning",
    windingReport.Issues.Any(i => i.Category == "Inconsistent face winding" && i.Severity == "Warning" && i.Recommendation.Contains("recalculate", StringComparison.OrdinalIgnoreCase)));
Check("Compatibility report aggregates winding findings",
    windingReport.TotalInconsistentWindingEdges >= 1);
Check("Compatibility report exposes non-manifold edge counts and warnings",
    windingReport.TotalNonManifoldEdges >= 1 &&
    windingReport.Assets.Any(a => a.Asset.EndsWith("quality-nonmanifold-winding.obj", StringComparison.OrdinalIgnoreCase) && a.NonManifoldEdgeCount == 1) &&
    windingReport.Issues.Any(i => i.Category == "Non-manifold mesh edges" && i.Severity == "Warning"));
string windingJson = Path.Combine(temp, "winding-report.json");
string windingHtml = Path.Combine(temp, "winding-report.html");
CompatibilityReportExporter.ExportJson(windingReport, windingJson);
CompatibilityReportExporter.ExportHtml(windingReport, windingHtml);
Check("JSON report includes winding analysis", File.ReadAllText(windingJson).Contains("InconsistentWindingEdgeCount"));
Check("HTML report includes winding analysis", File.ReadAllText(windingHtml).Contains("Inconsistent winding edges"));

    // Advanced mesh topology regression tests.
    string topologyBoundaryObj = Path.Combine(project, "Models", "topology-boundary.obj");
    File.WriteAllText(topologyBoundaryObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\n");
    MeshTopologyResult boundaryTopology = new MeshTopologyAnalyzer().Analyze(topologyBoundaryObj);
    Check("Topology detects boundary edges", boundaryTopology.BoundaryEdgeCount == 4);
    Check("Topology recognizes shared manifold edge", boundaryTopology.NonManifoldEdgeCount == 0);

    string topologyPrecisionObj = Path.Combine(project, "Models", "topology-double-precision.obj");
    File.WriteAllText(topologyPrecisionObj,
        "v 1000000000000 1000000000000 0\nv 1000000000001 1000000000000 0\nv 1000000000000 1000000000001 0\nf 1 2 3\n");
    MeshTopologyResult precisionTopology = new MeshTopologyAnalyzer().Analyze(topologyPrecisionObj);
    Check("Topology preserves double-precision coordinates at large world offsets",
        precisionTopology.VertexCount == 3 &&
        precisionTopology.TriangleCount == 1 &&
        precisionTopology.BoundaryEdgeCount == 3 &&
        precisionTopology.ZeroLengthEdgeCount == 0);

    string topologyNonManifoldObj = Path.Combine(project, "Models", "topology-nonmanifold.obj");
    File.WriteAllText(topologyNonManifoldObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 -1 0\nv 0 0 1\nf 1 2 3\nf 2 1 4\nf 1 2 5\n");
    MeshTopologyResult nonManifoldTopology = new MeshTopologyAnalyzer().Analyze(topologyNonManifoldObj);
    Check("Topology detects non-manifold edges", nonManifoldTopology.NonManifoldEdgeCount == 1);
    Check("Topology reports non-manifold severity as Error",
        nonManifoldTopology.Issues.Any(i => i.Name == "Non-manifold edges" && i.Severity == "Error"));

    string topologyDuplicateObj = Path.Combine(project, "Models", "topology-duplicate.obj");
    File.WriteAllText(topologyDuplicateObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 3 2 1\n");
    MeshTopologyResult duplicateTopology = new MeshTopologyAnalyzer().Analyze(topologyDuplicateObj);
    Check("Topology detects duplicate faces", duplicateTopology.DuplicateFaceCount == 1);

    string topologyIsolatedObj = Path.Combine(project, "Models", "topology-isolated.obj");
    File.WriteAllText(topologyIsolatedObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 9 9 9\nf 1 2 3\n");
    MeshTopologyResult isolatedTopology = new MeshTopologyAnalyzer().Analyze(topologyIsolatedObj);
    Check("Topology detects isolated vertices", isolatedTopology.IsolatedVertexCount == 1);

    string topologyZeroEdgeObj = Path.Combine(project, "Models", "topology-zero-edge.obj");
    File.WriteAllText(topologyZeroEdgeObj,
        "v 0 0 0\nv 0 0 0\nv 0 1 0\nf 1 2 3\n");
    MeshTopologyResult zeroEdgeTopology = new MeshTopologyAnalyzer().Analyze(topologyZeroEdgeObj);
    Check("Topology detects zero-length edges", zeroEdgeTopology.ZeroLengthEdgeCount == 1);
    Check("Topology reports zero-length edges as Error",
        zeroEdgeTopology.Issues.Any(i => i.Name == "Zero-length triangle edges" && i.Severity == "Error"));

    string topologySharedZeroEdgeObj = Path.Combine(project, "Models", "topology-shared-zero-edge.obj");
    File.WriteAllText(topologySharedZeroEdgeObj,
        "v 0 0 0\nv 0 0 0\nv 0 1 0\nv 1 0 0\nf 1 2 3\nf 2 1 4\n");
    MeshTopologyResult sharedZeroEdgeTopology =
        new MeshTopologyAnalyzer().Analyze(topologySharedZeroEdgeObj);
    Check("Topology counts a shared zero-length edge only once",
        sharedZeroEdgeTopology.ZeroLengthEdgeCount == 1);

    string topologyTinyEdgesObj = Path.Combine(project, "Models", "topology-tiny-edges.obj");
    File.WriteAllText(topologyTinyEdgesObj,
        "v 0 0 0\nv 0.000000000001 0 0\nv 0 0.000000000001 0\nf 1 2 3\n");
    MeshTopologyResult tinyEdgeTopology = new MeshTopologyAnalyzer().Analyze(topologyTinyEdgesObj);
    Check("Topology does not mistake tiny non-zero edges for zero-length edges",
        tinyEdgeTopology.TriangleCount == 1 && tinyEdgeTopology.ZeroLengthEdgeCount == 0);

    string topologyNegativePolygonObj = Path.Combine(project, "Models", "topology-negative-polygon.obj");
    File.WriteAllText(topologyNegativePolygonObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf -4 -3 -2 -1\nv 9 9 9\n");
    MeshTopologyResult negativePolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyNegativePolygonObj);
    Check("Topology handles negative OBJ indices in polygon faces",
        negativePolygonTopology.VertexCount == 5 &&
        negativePolygonTopology.TriangleCount == 2 &&
        negativePolygonTopology.BoundaryEdgeCount == 4 &&
        negativePolygonTopology.IsolatedVertexCount == 1 &&
        negativePolygonTopology.ZeroLengthEdgeCount == 0);

    string topologyPositivePolygonObj = Path.Combine(project, "Models", "topology-positive-polygon.obj");
    File.WriteAllText(topologyPositivePolygonObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3 4\n");
    MeshTopologyResult positivePolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyPositivePolygonObj);
    Check("Topology triangulates a four-sided polygon into two triangles",
        positivePolygonTopology.TriangleCount == 2 &&
        positivePolygonTopology.BoundaryEdgeCount == 4);
    string topologyDisconnectedObj = Path.Combine(project, "Models", "topology-disconnected.obj");
    File.WriteAllText(topologyDisconnectedObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 3 0 0\nv 4 0 0\nv 3 1 0\nf 1 2 3\nf 4 5 6\n");
    MeshTopologyResult disconnectedTopology =
        new MeshTopologyAnalyzer().Analyze(topologyDisconnectedObj);
    Check("Topology reports independent triangle components without merging them",
        disconnectedTopology.TriangleCount == 2 &&
        disconnectedTopology.ConnectedComponentCount == 2 &&
        disconnectedTopology.Issues.Any(issue => issue.Name == "Disconnected mesh components" && issue.Count == 1));

    string coincidentDisconnectedObj = Path.Combine(project, "Models", "topology-coincident-disconnected.obj");
    File.WriteAllText(coincidentDisconnectedObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 0\nv -1 0 0\nv 0 -1 0\nf 1 2 3\nf 4 5 6\n");
    MeshTopologyResult coincidentDisconnectedTopology =
        new MeshTopologyAnalyzer().Analyze(coincidentDisconnectedObj);
    Check("Topology keeps separate OBJ vertex identities distinct when coordinates coincide",
        coincidentDisconnectedTopology.TriangleCount == 2 &&
        coincidentDisconnectedTopology.ConnectedComponentCount == 2);

    string materialSplitConnectedObj = Path.Combine(project, "Models", "topology-material-split-connected.obj");
    File.WriteAllText(materialSplitConnectedObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 -1 0\nusemtl Upper\nf 1 2 3\nusemtl Lower\nf 2 1 4\n");
    ObjMeshData materialSplitData = new ObjMeshLoader().Load(materialSplitConnectedObj);
    MeshTopologyResult materialSplitTopology =
        new MeshTopologyAnalyzer().Analyze(materialSplitConnectedObj);
    Check("Topology joins faces that share original OBJ indices across material submeshes",
        materialSplitData.Parts.Count == 2 &&
        materialSplitData.Parts.All(part => part.SourcePositionIndices?.Count == part.Mesh.Positions.Count) &&
        materialSplitTopology.ConnectedComponentCount == 1);

    string coincidentUnusedObj = Path.Combine(project, "Models", "topology-coincident-unused.obj");
    File.WriteAllText(coincidentUnusedObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 0\nf 1 2 3\n");
    MeshTopologyResult coincidentUnusedTopology =
        new MeshTopologyAnalyzer().Analyze(coincidentUnusedObj);
    Check("Topology does not hide an unused vertex merely because another vertex has identical coordinates",
        coincidentUnusedTopology.IsolatedVertexCount == 1);

    string overlongTopologyObj = Path.Combine(project, "Models", "topology-overlong-line.obj");
    File.WriteAllText(overlongTopologyObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
        "v " + new string('9', 8 * 1024 * 1024) + "\n" +
        "f 1 2 3\n");
    MeshTopologyResult overlongTopology = new MeshTopologyAnalyzer().Analyze(overlongTopologyObj);
    Check("Topology source scans skip overlong OBJ lines consistently with the production loader",
        overlongTopology.VertexCount == 3 && overlongTopology.TriangleCount == 1);

    string homogeneousTopologyObj = Path.Combine(project, "Models", "topology-homogeneous-zero-edge.obj");
    File.WriteAllText(homogeneousTopologyObj,
        "v 2 0 0 2\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    MeshTopologyResult homogeneousTopology = new MeshTopologyAnalyzer().Analyze(homogeneousTopologyObj);
    Check("Topology compares homogeneous OBJ vertices in normalized Cartesian space",
        homogeneousTopology.ZeroLengthEdgeCount == 1);
    string homogeneousColorTopologyObj = Path.Combine(project, "Models", "topology-homogeneous-color.obj");
    File.WriteAllText(homogeneousColorTopologyObj,
        "v 2 0 0 2 1 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    MeshTopologyResult homogeneousColorTopology = new MeshTopologyAnalyzer().Analyze(homogeneousColorTopologyObj);
    Check("Topology normalizes homogeneous OBJ vertices followed by RGB color components",
        homogeneousColorTopology.ZeroLengthEdgeCount == 1);
    MeshQualityResult homogeneousTopologyQuality = new MeshQualityAnalyzer().Analyze(homogeneousTopologyObj);
    Check("Mesh quality detects duplicate positions after homogeneous coordinate normalization",
        homogeneousTopologyQuality.DuplicatePositionCount == 1);


    string invalidObj = Path.Combine(project, "Models", "invalid.obj");
    File.WriteAllText(invalidObj, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 99\n");
    ObjInspectionReport invalid = inspector.Inspect(invalidObj);
    Check("Invalid geometry detection", invalid.InvalidFaceCount == 1 && invalid.TriangleCount == 0);

    Check("Exact mip-chain calculation", CompatibilityAnalyzer.CalculateMipChainBytes(3, 5, 4) == 72 && CompatibilityAnalyzer.CalculateMipChainBytes(1, 1, 4) == 4);
    PpmInspectionReport texture = new PpmTextureInspector().Inspect(ppm);
    Check("PPM P3 inspection", texture.Width == 2 && texture.Height == 2 && texture.UniqueColors == 4 && texture.RgbPixels.Length == 12);
    string ppm6 = Path.Combine(project, "Textures", "tiny-binary.ppm");
    byte[] p6Header = System.Text.Encoding.ASCII.GetBytes("P6\n2 1\n255\n");
    File.WriteAllBytes(ppm6, p6Header.Concat(new byte[] { 255, 0, 0, 0, 255, 0 }).ToArray());
    PpmInspectionReport binaryTexture = new PpmTextureInspector().Inspect(ppm6);
    Check("PPM P6 inspection", binaryTexture.Width == 2 && binaryTexture.Height == 1 && binaryTexture.RgbPixels.Length == 6);

    var analyzer = new CompatibilityAnalyzer();
    CompatibilityReport report = analyzer.Analyze(scan, CompatibilityProfile.BuiltIns[0]);
    Check("Compatibility profile applied", report.ProfileId == "xbox360-conservative" && report.ProfileName.Contains("Xbox 360"));
    Check("Compatibility scoring and asset inventory", report.ReadinessScore is >= 0 and <= 100 && report.Assets.Count >= 2);
    Check("MTL dependency resolution", report.MissingMaterialLibraries == 0 && report.MissingMaterialTextures == 0 && report.MissingMaterialDefinitions == 0);
    Check("Unsupported model format marked unknown", report.Issues.Any(i => i.Severity == "Unknown" && i.Asset.EndsWith("opaque.fbx", StringComparison.OrdinalIgnoreCase)));
    string compatibilityDdsPath = Path.Combine(project, "Textures", "compatibility-test.dds");
    byte[] compatibilityDds = new byte[136];
    "DDS "u8.CopyTo(compatibilityDds);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(4, 4), 124);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(12, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(16, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(76, 4), 32);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(80, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(compatibilityDds.AsSpan(84, 4), 0x31545844);
    File.WriteAllBytes(compatibilityDdsPath, compatibilityDds);
    ScanReport ddsScan = await new DirectoryAnalyzer().AnalyzeAsync(project);
    CompatibilityReport ddsCompatibility = analyzer.Analyze(ddsScan, CompatibilityProfile.BuiltIns[0]);
    AssetValidationResult? ddsAsset = ddsCompatibility.Assets.FirstOrDefault(x => x.Asset.EndsWith("compatibility-test.dds", StringComparison.OrdinalIgnoreCase));
    Check("Compatibility analysis uses DDS metadata instead of marking supported DDS as unknown",
        ddsAsset is not null && ddsAsset.Width == 4 && ddsAsset.Height == 4 &&
        ddsAsset.StructuralStatus == "Metadata inspected" &&
        !ddsCompatibility.Issues.Any(x => x.Asset.EndsWith("compatibility-test.dds", StringComparison.OrdinalIgnoreCase) &&
            x.Category == "Texture format unverified"));

    // Game manifest validation regression tests.
    CompatibilityReport validManifest = await AnalyzeManifestFixture(
        temp, "ManifestValid",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"hero.obj\",\"albedo.ppm\"]}",
        "Models/hero.obj", "Textures/albedo.ppm");

    Check("Manifest valid filename-only references",
        !validManifest.Issues.Any(i => string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase)));

    CompatibilityReport missingManifestAsset = await AnalyzeManifestFixture(
        temp, "ManifestMissing",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"Models/missing.obj\"]}",
        "Models/hero.obj");

    Check("Manifest missing asset detected",
        missingManifestAsset.Issues.Any(i =>
            string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase) &&
            i.Message.Contains("could not be found", StringComparison.OrdinalIgnoreCase)));

    CompatibilityReport wrongFolderManifestAsset = await AnalyzeManifestFixture(
        temp, "ManifestWrongFolder",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"Models/B/hero.obj\"]}",
        "Models/A/hero.obj");

    Check("Manifest full relative path must match exact folder",
        wrongFolderManifestAsset.Issues.Any(i =>
            string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase) &&
            i.Message.Contains("could not be found", StringComparison.OrdinalIgnoreCase)));
    CompatibilityReport ambiguousManifestAsset = await AnalyzeManifestFixture(
        temp, "ManifestAmbiguous",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"shared.obj\"]}",
        "Models/A/shared.obj", "Models/B/shared.obj");

    Check("Manifest ambiguous filename detected",
        ambiguousManifestAsset.Issues.Any(i =>
            string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase) &&
            i.Message.Contains("matches multiple", StringComparison.OrdinalIgnoreCase)));

    CompatibilityReport unsafeManifestAsset = await AnalyzeManifestFixture(
        temp, "ManifestUnsafe",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"../outside.obj\"]}",
        "Models/hero.obj");

    Check("Manifest unsafe path rejected",
        unsafeManifestAsset.Issues.Any(i =>
            string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase) &&
            i.Message.Contains("escapes the project directory", StringComparison.OrdinalIgnoreCase)));

    CompatibilityReport malformedManifest = await AnalyzeManifestFixture(
        temp, "ManifestMalformed",
        "{\"gameName\":",
        "Models/hero.obj");

    Check("Manifest invalid JSON detected",
        malformedManifest.Issues.Any(i =>
            string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase) &&
            i.Message.Contains("could not be parsed", StringComparison.OrdinalIgnoreCase)));
    string json = Path.Combine(temp, "report.json"), html = Path.Combine(temp, "report.html");
    CompatibilityReportExporter.ExportJson(report, json); CompatibilityReportExporter.ExportHtml(report, html);
    Check("JSON report generation", File.Exists(json) && File.ReadAllText(json).Contains("ProfileName"));
    Check("HTML report generation", File.Exists(html) && File.ReadAllText(html).Contains("Checks not performed"));

    var rasterHeaderInspector = new RasterTextureHeaderInspector();
    byte[] pngHeader = new byte[29];
    new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(pngHeader, 0);
    BinaryPrimitives.WriteUInt32BigEndian(pngHeader.AsSpan(8, 4), 13);
    "IHDR"u8.CopyTo(pngHeader.AsSpan(12, 4));
    BinaryPrimitives.WriteUInt32BigEndian(pngHeader.AsSpan(16, 4), 640);
    BinaryPrimitives.WriteUInt32BigEndian(pngHeader.AsSpan(20, 4), 480);
    pngHeader[24] = 8;
    pngHeader[25] = 6;
    string pngHeaderPath = Path.Combine(temp, "header-only.png");
    File.WriteAllBytes(pngHeaderPath, pngHeader);
    RasterTextureHeader pngHeaderResult = rasterHeaderInspector.Inspect(pngHeaderPath);
    Check("Raster header inspector reads bounded PNG IHDR dimensions",
        pngHeaderResult.Format == "PNG" && pngHeaderResult.Width == 640 && pngHeaderResult.Height == 480);

    pngHeader[24] = 3;
    File.WriteAllBytes(pngHeaderPath, pngHeader);
    bool invalidPngEncodingRejected = false;
    try { rasterHeaderInspector.Inspect(pngHeaderPath); }
    catch (InvalidDataException) { invalidPngEncodingRejected = true; }
    Check("Raster header inspector rejects invalid PNG bit-depth and color-type combinations",
        invalidPngEncodingRejected);

    byte[] bmpHeader = new byte[54];
    bmpHeader[0] = (byte)'B'; bmpHeader[1] = (byte)'M';
    BinaryPrimitives.WriteUInt32LittleEndian(bmpHeader.AsSpan(14, 4), 40);
    BinaryPrimitives.WriteInt32LittleEndian(bmpHeader.AsSpan(18, 4), 320);
    BinaryPrimitives.WriteInt32LittleEndian(bmpHeader.AsSpan(22, 4), 200);
    BinaryPrimitives.WriteUInt16LittleEndian(bmpHeader.AsSpan(26, 2), 1);
    string bmpHeaderPath = Path.Combine(temp, "header-only.bmp");
    File.WriteAllBytes(bmpHeaderPath, bmpHeader);
    RasterTextureHeader bmpHeaderResult = rasterHeaderInspector.Inspect(bmpHeaderPath);
    Check("Raster header inspector reads bounded BMP dimensions",
        bmpHeaderResult.Format == "BMP" && bmpHeaderResult.Width == 320 && bmpHeaderResult.Height == 200);

    byte[] tgaHeader = new byte[18];
    tgaHeader[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaHeader.AsSpan(12, 2), 256);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaHeader.AsSpan(14, 2), 128);
    tgaHeader[16] = 24;
    string tgaHeaderPath = Path.Combine(temp, "header-only.tga");
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    RasterTextureHeader tgaHeaderResult = rasterHeaderInspector.Inspect(tgaHeaderPath);
    Check("Raster header inspector reads bounded uncompressed true-color TGA dimensions",
        tgaHeaderResult.Format == "TGA" && tgaHeaderResult.Width == 256 && tgaHeaderResult.Height == 128);
    tgaHeader[16] = 15;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    RasterTextureHeader fifteenBitTgaHeaderResult = rasterHeaderInspector.Inspect(tgaHeaderPath);
    Check("Raster header inspector accepts 15-bit true-color TGA headers",
        fifteenBitTgaHeaderResult.Format == "TGA" &&
        fifteenBitTgaHeaderResult.Width == 256 && fifteenBitTgaHeaderResult.Height == 128);
    tgaHeader[16] = 24;

    tgaHeader[2] = 10;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    RasterTextureHeader rleTgaResult = rasterHeaderInspector.Inspect(tgaHeaderPath);
    Check("Raster header inspector accepts bounded RLE true-color TGA headers",
        rleTgaResult.Format == "TGA" && rleTgaResult.Width == 256 && rleTgaResult.Height == 128);

    tgaHeader[2] = 11;
    tgaHeader[16] = 8;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    RasterTextureHeader grayscaleTgaResult = rasterHeaderInspector.Inspect(tgaHeaderPath);
    Check("Raster header inspector accepts bounded RLE grayscale TGA headers",
        grayscaleTgaResult.Format == "TGA" && grayscaleTgaResult.Width == 256 && grayscaleTgaResult.Height == 128);

    byte[] colorMappedTgaHeader = (byte[])tgaHeader.Clone();
    colorMappedTgaHeader[1] = 1;
    colorMappedTgaHeader[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(colorMappedTgaHeader.AsSpan(3, 2), 5);
    BinaryPrimitives.WriteUInt16LittleEndian(colorMappedTgaHeader.AsSpan(5, 2), 2);
    colorMappedTgaHeader[7] = 24;
    colorMappedTgaHeader[16] = 8;
    string colorMappedTgaPath = Path.Combine(temp, "color-mapped.tga");
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[6]).ToArray());
    RasterTextureHeader colorMappedTgaResult = rasterHeaderInspector.Inspect(colorMappedTgaPath);
    Check("Raster header inspector accepts structurally bounded uncompressed color-mapped TGA",
        colorMappedTgaResult.Format == "TGA" &&
        colorMappedTgaResult.Width == 256 && colorMappedTgaResult.Height == 128);

    colorMappedTgaHeader[2] = 9;
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[6]).ToArray());
    RasterTextureHeader rleColorMappedTgaResult = rasterHeaderInspector.Inspect(colorMappedTgaPath);
    Check("Raster header inspector accepts structurally bounded RLE color-mapped TGA",
        rleColorMappedTgaResult.Format == "TGA" &&
        rleColorMappedTgaResult.Width == 256 && rleColorMappedTgaResult.Height == 128);

    colorMappedTgaHeader[17] = 1;
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[6]).ToArray());
    bool invalidColorMapAttributesRejected = false;
    try { rasterHeaderInspector.Inspect(colorMappedTgaPath); }
    catch (InvalidDataException) { invalidColorMapAttributesRejected = true; }
    Check("Raster header inspector rejects attribute bits unsupported by 24-bit TGA palette entries",
        invalidColorMapAttributesRejected);
    colorMappedTgaHeader[17] = 0;

    colorMappedTgaHeader[7] = 8;
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[6]).ToArray());
    bool invalidColorMapDepthRejected = false;
    try { rasterHeaderInspector.Inspect(colorMappedTgaPath); }
    catch (InvalidDataException) { invalidColorMapDepthRejected = true; }
    Check("Raster header inspector rejects invalid color-mapped TGA palette depths",
        invalidColorMapDepthRejected);

    colorMappedTgaHeader[7] = 24;
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[5]).ToArray());
    bool truncatedColorMapRejected = false;
    try { rasterHeaderInspector.Inspect(colorMappedTgaPath); }
    catch (InvalidDataException) { truncatedColorMapRejected = true; }
    Check("Raster header inspector rejects truncated TGA palette payloads",
        truncatedColorMapRejected);

    colorMappedTgaHeader[2] = 2;
    colorMappedTgaHeader[1] = 1;
    File.WriteAllBytes(colorMappedTgaPath, colorMappedTgaHeader.Concat(new byte[6]).ToArray());
    bool unexpectedColorMapRejected = false;
    try { rasterHeaderInspector.Inspect(colorMappedTgaPath); }
    catch (NotSupportedException) { unexpectedColorMapRejected = true; }
    Check("Raster header inspector rejects palette declarations on non-indexed TGA variants",
        unexpectedColorMapRejected);

    tgaHeader[2] = 2;
    tgaHeader[16] = 24;
    tgaHeader[1] = 1;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    bool colorMappedTgaRejected = false;
    try { rasterHeaderInspector.Inspect(tgaHeaderPath); }
    catch (NotSupportedException) { colorMappedTgaRejected = true; }
    Check("Raster header inspector rejects color-mapped TGA rather than guessing its storage",
        colorMappedTgaRejected);

    tgaHeader[1] = 0;
    tgaHeader[2] = 3;
    tgaHeader[16] = 8;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    RasterTextureHeader grayscaleTgaRawResult = rasterHeaderInspector.Inspect(tgaHeaderPath);
    Check("Raster header inspector accepts uncompressed grayscale TGA headers",
        grayscaleTgaRawResult.Format == "TGA" &&
        grayscaleTgaRawResult.Width == 256 && grayscaleTgaRawResult.Height == 128);

    tgaHeader[2] = 2;
    tgaHeader[16] = 24;
    tgaHeader[17] = 0x40;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    bool reservedTgaDescriptorRejected = false;
    try { rasterHeaderInspector.Inspect(tgaHeaderPath); }
    catch (NotSupportedException) { reservedTgaDescriptorRejected = true; }
    Check("Raster header inspector rejects reserved TGA descriptor bits",
        reservedTgaDescriptorRejected);

    tgaHeader[17] = 1;
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    bool unsupportedTrueColorAttributesRejected = false;
    try { rasterHeaderInspector.Inspect(tgaHeaderPath); }
    catch (InvalidDataException) { unsupportedTrueColorAttributesRejected = true; }
    Check("Raster header inspector classifies unsupported true-color attribute bits as malformed data",
        unsupportedTrueColorAttributesRejected);

    tgaHeader[17] = 0;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaHeader.AsSpan(12, 2), 0);
    File.WriteAllBytes(tgaHeaderPath, tgaHeader);
    bool zeroDimensionTgaRejected = false;
    try { rasterHeaderInspector.Inspect(tgaHeaderPath); }
    catch (InvalidDataException) { zeroDimensionTgaRejected = true; }
    Check("Raster header inspector rejects zero-dimension TGA headers",
        zeroDimensionTgaRejected);

    byte[] truncatedImageIdTga = (byte[])tgaHeader.Clone();
    truncatedImageIdTga[0] = 4;
    string truncatedImageIdPath = Path.Combine(temp, "truncated-image-id.tga");
    File.WriteAllBytes(truncatedImageIdPath, truncatedImageIdTga);
    bool truncatedImageIdHeaderRejected = false;
    try { rasterHeaderInspector.Inspect(truncatedImageIdPath); }
    catch (InvalidDataException) { truncatedImageIdHeaderRejected = true; }
    Check("Raster header inspector rejects a TGA image ID length beyond the available file bytes",
        truncatedImageIdHeaderRejected);
    bool truncatedImageIdDecodeRejected = false;
    try { new TgaTextureDecoder().Decode(truncatedImageIdPath); }
    catch (InvalidDataException) { truncatedImageIdDecodeRejected = true; }
    Check("TGA decoder rejects a truncated image ID before reading pixel data",
        truncatedImageIdDecodeRejected);

    string disguisedTgaPath = Path.Combine(temp, "not-a-tga.bin");
    File.WriteAllBytes(disguisedTgaPath, tgaHeader);
    bool signaturelessNonTgaRejected = false;
    try { rasterHeaderInspector.Inspect(disguisedTgaPath); }
    catch (NotSupportedException) { signaturelessNonTgaRejected = true; }
    Check("Raster header inspector does not treat arbitrary signatureless files as TGA",
        signaturelessNonTgaRejected);

    File.WriteAllBytes(tgaHeaderPath, tgaHeader.AsSpan(0, 17).ToArray());
    bool truncatedTgaRejected = false;
    try { rasterHeaderInspector.Inspect(tgaHeaderPath); }
    catch (InvalidDataException) { truncatedTgaRejected = true; }
    Check("Raster header inspector rejects truncated TGA headers",
        truncatedTgaRejected);

    byte[] jpegHeader = { 0xff, 0xd8, 0xff, 0xc0, 0x00, 0x0b, 0x08, 0x00, 0xc8, 0x01, 0x40, 0x01, 0x01, 0x11, 0x00 };
    byte[] indexedTga = new byte[26];
    indexedTga[1] = 1;
    indexedTga[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(indexedTga.AsSpan(3, 2), 5);
    BinaryPrimitives.WriteUInt16LittleEndian(indexedTga.AsSpan(5, 2), 2);
    indexedTga[7] = 24;
    BinaryPrimitives.WriteUInt16LittleEndian(indexedTga.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(indexedTga.AsSpan(14, 2), 1);
    indexedTga[16] = 8;
    indexedTga[17] = 0x20;
    indexedTga[18] = 0; indexedTga[19] = 0; indexedTga[20] = 255;
    indexedTga[21] = 0; indexedTga[22] = 255; indexedTga[23] = 0;
    indexedTga[24] = 5; indexedTga[25] = 6;
    string indexedTgaDecodePath = Path.Combine(temp, "indexed-decode.tga");
    File.WriteAllBytes(indexedTgaDecodePath, indexedTga);
    TgaDecodedTexture indexedTgaDecoded = new TgaTextureDecoder().Decode(indexedTgaDecodePath);
    Check("TGA decoder expands indexed 24-bit palette entries to BGRA pixels",
        indexedTgaDecoded.Width == 2 && indexedTgaDecoded.Height == 1 &&
        indexedTgaDecoded.BgraPixels.SequenceEqual(new byte[]
        {
            0, 0, 255, 255, 0, 255, 0, 255
        }));

    byte[] rleIndexedTga = (byte[])indexedTga.Clone();
    rleIndexedTga[2] = 9;
    rleIndexedTga = rleIndexedTga[..24].Concat(new byte[] { 0x81, 5 }).ToArray();
    string rleIndexedTgaPath = Path.Combine(temp, "indexed-rle.tga");
    File.WriteAllBytes(rleIndexedTgaPath, rleIndexedTga);
    TgaDecodedTexture rleIndexedTgaDecoded = new TgaTextureDecoder().Decode(rleIndexedTgaPath);
    Check("TGA decoder expands RLE color-map packets to the declared pixel count",
        rleIndexedTgaDecoded.Width == 2 && rleIndexedTgaDecoded.Height == 1 &&
        rleIndexedTgaDecoded.BgraPixels.SequenceEqual(new byte[]
        {
            0, 0, 255, 255, 0, 0, 255, 255
        }));

    byte[] rawPacketTga = (byte[])indexedTga.Clone();
    rawPacketTga[2] = 9;
    rawPacketTga = rawPacketTga[..24].Concat(new byte[] { 0x01, 5, 6 }).ToArray();
    string rawPacketTgaPath = Path.Combine(temp, "indexed-rle-raw-packet.tga");
    File.WriteAllBytes(rawPacketTgaPath, rawPacketTga);
    TgaDecodedTexture rawPacketTgaDecoded = new TgaTextureDecoder().Decode(rawPacketTgaPath);
    Check("TGA decoder expands raw RLE packets without changing palette indices",
        rawPacketTgaDecoded.BgraPixels.SequenceEqual(indexedTgaDecoded.BgraPixels));

    byte[] oversizedRleTga = (byte[])indexedTga.Clone();
    oversizedRleTga[2] = 9;
    oversizedRleTga = oversizedRleTga[..24].Concat(new byte[] { 0x82, 5 }).ToArray();
    string oversizedRleTgaPath = Path.Combine(temp, "indexed-rle-overflow.tga");
    File.WriteAllBytes(oversizedRleTgaPath, oversizedRleTga);
    bool oversizedRlePacketRejected = false;
    try { new TgaTextureDecoder().Decode(oversizedRleTgaPath); }
    catch (InvalidDataException) { oversizedRlePacketRejected = true; }
    Check("TGA decoder rejects RLE packets that expand beyond image dimensions",
        oversizedRlePacketRejected);

    byte[] truncatedRleTga = (byte[])indexedTga.Clone();
    truncatedRleTga[2] = 9;
    truncatedRleTga = truncatedRleTga[..24].Concat(new byte[] { 0x81 }).ToArray();
    string truncatedRleTgaPath = Path.Combine(temp, "indexed-rle-truncated.tga");
    File.WriteAllBytes(truncatedRleTgaPath, truncatedRleTga);
    bool truncatedRlePacketRejected = false;
    try { new TgaTextureDecoder().Decode(truncatedRleTgaPath); }
    catch (InvalidDataException) { truncatedRlePacketRejected = true; }
    Check("TGA decoder rejects truncated repeated RLE pixel payloads",
        truncatedRlePacketRejected);

    byte[] invalidIndexedTga = (byte[])indexedTga.Clone();
    invalidIndexedTga[24] = 7;
    File.WriteAllBytes(indexedTgaDecodePath, invalidIndexedTga);
    bool outOfRangeTgaIndexRejected = false;
    try { new TgaTextureDecoder().Decode(indexedTgaDecodePath); }
    catch (InvalidDataException) { outOfRangeTgaIndexRejected = true; }
    Check("TGA decoder rejects pixel indices outside the declared palette range",
        outOfRangeTgaIndexRejected);

    byte[] truncatedTgaPixels = indexedTga[..25];
    File.WriteAllBytes(indexedTgaDecodePath, truncatedTgaPixels);
    bool truncatedTgaPixelsRejected = false;
    try { new TgaTextureDecoder().Decode(indexedTgaDecodePath); }
    catch (InvalidDataException) { truncatedTgaPixelsRejected = true; }
    Check("TGA decoder rejects truncated indexed pixel data",
        truncatedTgaPixelsRejected);

    byte[] trueColorTga = new byte[21];
    trueColorTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(trueColorTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(trueColorTga.AsSpan(14, 2), 1);
    trueColorTga[16] = 24;
    trueColorTga[17] = 0x20;
    trueColorTga[18] = 10; trueColorTga[19] = 20; trueColorTga[20] = 30;
    string trueColorTgaPath = Path.Combine(temp, "true-color.tga");
    File.WriteAllBytes(trueColorTgaPath, trueColorTga);
    TgaDecodedTexture trueColorTgaDecoded = new TgaTextureDecoder().Decode(trueColorTgaPath);
    Check("TGA decoder converts raw 24-bit BGR pixels to opaque BGRA",
        trueColorTgaDecoded.BgraPixels.SequenceEqual(new byte[] { 10, 20, 30, 255 }));

    byte[] fifteenBitTga = new byte[20];
    fifteenBitTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(fifteenBitTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(fifteenBitTga.AsSpan(14, 2), 1);
    fifteenBitTga[16] = 15;
    fifteenBitTga[17] = 0x20;
    BinaryPrimitives.WriteUInt16LittleEndian(fifteenBitTga.AsSpan(18, 2), 0x7c00);
    string fifteenBitTgaPath = Path.Combine(temp, "true-color-15-bit.tga");
    File.WriteAllBytes(fifteenBitTgaPath, fifteenBitTga);
    TgaDecodedTexture fifteenBitDecoded = new TgaTextureDecoder().Decode(fifteenBitTgaPath);
    Check("TGA decoder expands raw 15-bit true-color pixels to opaque BGRA",
        fifteenBitDecoded.BgraPixels.SequenceEqual(new byte[] { 0, 0, 255, 255 }));

    byte[] grayscaleTga = new byte[19];
    grayscaleTga[2] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(grayscaleTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(grayscaleTga.AsSpan(14, 2), 1);
    grayscaleTga[16] = 8;
    grayscaleTga[17] = 0x20;
    grayscaleTga[18] = 77;
    string grayscaleTgaPath = Path.Combine(temp, "grayscale.tga");
    File.WriteAllBytes(grayscaleTgaPath, grayscaleTga);
    TgaDecodedTexture grayscaleTgaDecoded = new TgaTextureDecoder().Decode(grayscaleTgaPath);
    Check("TGA decoder expands raw 8-bit grayscale to opaque BGRA",
        grayscaleTgaDecoded.BgraPixels.SequenceEqual(new byte[] { 77, 77, 77, 255 }));

    byte[] rightOriginTga = (byte[])trueColorTga.Clone();
    rightOriginTga[12] = 2;
    rightOriginTga[17] = 0x30;
    rightOriginTga = rightOriginTga[..18].Concat(new byte[]
    {
        0, 0, 255, 0, 255, 0
    }).ToArray();
    string rightOriginTgaPath = Path.Combine(temp, "right-origin.tga");
    File.WriteAllBytes(rightOriginTgaPath, rightOriginTga);
    TgaDecodedTexture rightOriginDecoded = new TgaTextureDecoder().Decode(rightOriginTgaPath);
    Check("TGA decoder normalizes right-origin image columns to left-to-right output",
        rightOriginDecoded.BgraPixels.SequenceEqual(new byte[]
        {
            0, 255, 0, 255, 0, 0, 255, 255
        }));

    byte[] alphaTga = new byte[22];
    alphaTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(alphaTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(alphaTga.AsSpan(14, 2), 1);
    alphaTga[16] = 32;
    alphaTga[17] = 0x28;
    alphaTga[18] = 10; alphaTga[19] = 20; alphaTga[20] = 30; alphaTga[21] = 64;
    string alphaTgaPath = Path.Combine(temp, "alpha.tga");
    File.WriteAllBytes(alphaTgaPath, alphaTga);
    TgaDecodedTexture alphaTgaDecoded = new TgaTextureDecoder().Decode(alphaTgaPath);
    Check("TGA decoder preserves declared 8-bit alpha in 32-bit true-color pixels",
        alphaTgaDecoded.BgraPixels.SequenceEqual(new byte[] { 10, 20, 30, 64 }));

    byte[] sixteenBitAlphaTga = new byte[20];
    sixteenBitAlphaTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(sixteenBitAlphaTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(sixteenBitAlphaTga.AsSpan(14, 2), 1);
    sixteenBitAlphaTga[16] = 16;
    sixteenBitAlphaTga[17] = 0x21;
    BinaryPrimitives.WriteUInt16LittleEndian(sixteenBitAlphaTga.AsSpan(18, 2), 0xfc00);
    string sixteenBitAlphaPath = Path.Combine(temp, "true-color-16-bit-alpha.tga");
    File.WriteAllBytes(sixteenBitAlphaPath, sixteenBitAlphaTga);
    TgaDecodedTexture sixteenBitAlphaDecoded = new TgaTextureDecoder().Decode(sixteenBitAlphaPath);
    Check("TGA decoder preserves the set one-bit alpha flag in 16-bit true-color pixels",
        sixteenBitAlphaDecoded.BgraPixels.SequenceEqual(new byte[] { 0, 0, 255, 255 }));
    BinaryPrimitives.WriteUInt16LittleEndian(sixteenBitAlphaTga.AsSpan(18, 2), 0x7c00);
    File.WriteAllBytes(sixteenBitAlphaPath, sixteenBitAlphaTga);
    TgaDecodedTexture sixteenBitTransparentDecoded = new TgaTextureDecoder().Decode(sixteenBitAlphaPath);
    Check("TGA decoder maps a cleared one-bit alpha flag to transparency",
        sixteenBitTransparentDecoded.BgraPixels.SequenceEqual(new byte[] { 0, 0, 255, 0 }));

    byte[] grayscaleAlphaTga = new byte[20];
    grayscaleAlphaTga[2] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(grayscaleAlphaTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(grayscaleAlphaTga.AsSpan(14, 2), 1);
    grayscaleAlphaTga[16] = 16;
    grayscaleAlphaTga[17] = 0x28;
    grayscaleAlphaTga[18] = 91;
    grayscaleAlphaTga[19] = 37;
    string grayscaleAlphaPath = Path.Combine(temp, "grayscale-alpha.tga");
    File.WriteAllBytes(grayscaleAlphaPath, grayscaleAlphaTga);
    TgaDecodedTexture grayscaleAlphaDecoded = new TgaTextureDecoder().Decode(grayscaleAlphaPath);
    Check("TGA decoder expands 16-bit grayscale-plus-alpha pixels to BGRA",
        grayscaleAlphaDecoded.BgraPixels.SequenceEqual(new byte[] { 91, 91, 91, 37 }));

    byte[] paletteAlphaTga = new byte[24];
    paletteAlphaTga[1] = 1;
    paletteAlphaTga[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(paletteAlphaTga.AsSpan(3, 2), 9);
    BinaryPrimitives.WriteUInt16LittleEndian(paletteAlphaTga.AsSpan(5, 2), 1);
    paletteAlphaTga[7] = 32;
    BinaryPrimitives.WriteUInt16LittleEndian(paletteAlphaTga.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(paletteAlphaTga.AsSpan(14, 2), 1);
    paletteAlphaTga[16] = 8;
    paletteAlphaTga[17] = 0x28;
    paletteAlphaTga[18] = 11;
    paletteAlphaTga[19] = 22;
    paletteAlphaTga[20] = 33;
    paletteAlphaTga[21] = 44;
    paletteAlphaTga[22] = 9;
    string paletteAlphaPath = Path.Combine(temp, "palette-alpha.tga");
    File.WriteAllBytes(paletteAlphaPath, paletteAlphaTga);
    TgaDecodedTexture paletteAlphaDecoded = new TgaTextureDecoder().Decode(paletteAlphaPath);
    Check("TGA decoder preserves 8-bit alpha from 32-bit indexed palette entries",
        paletteAlphaDecoded.BgraPixels.SequenceEqual(new byte[] { 11, 22, 33, 44 }));

    byte[] bottomOriginTga = new byte[30];
    bottomOriginTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(bottomOriginTga.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(bottomOriginTga.AsSpan(14, 2), 2);
    bottomOriginTga[16] = 24;
    byte[] bottomOriginPixels =
    [
        0, 0, 255, 0, 255, 0,
        255, 0, 0, 255, 255, 255
    ];
    bottomOriginPixels.CopyTo(bottomOriginTga, 18);
    string bottomOriginTgaPath = Path.Combine(temp, "bottom-origin.tga");
    File.WriteAllBytes(bottomOriginTgaPath, bottomOriginTga);
    TgaDecodedTexture bottomOriginDecoded = new TgaTextureDecoder().Decode(bottomOriginTgaPath);
    Check("TGA decoder normalizes bottom-origin image rows to top-left output",
        bottomOriginDecoded.BgraPixels.SequenceEqual(new byte[]
        {
            255, 0, 0, 255, 255, 255, 255, 255,
            0, 0, 255, 255, 0, 255, 0, 255
        }));

    string jpegHeaderPath = Path.Combine(temp, "header-only.jpg");
    File.WriteAllBytes(jpegHeaderPath, jpegHeader);
    RasterTextureHeader jpegHeaderResult = rasterHeaderInspector.Inspect(jpegHeaderPath);
    Check("Raster header inspector reads bounded JPEG SOF dimensions",
        jpegHeaderResult.Format == "JPEG" && jpegHeaderResult.Width == 320 && jpegHeaderResult.Height == 200);

    jpegHeader[5] = 8;
    File.WriteAllBytes(jpegHeaderPath, jpegHeader);
    bool invalidJpegFrameRejected = false;
    try { rasterHeaderInspector.Inspect(jpegHeaderPath); }
    catch (InvalidDataException) { invalidJpegFrameRejected = true; }
    Check("Raster header inspector rejects inconsistent JPEG frame segment lengths",
        invalidJpegFrameRejected);

    bool unsupportedRasterRejected = false;
    try { rasterHeaderInspector.Inspect(ppm); }
    catch (NotSupportedException) { unsupportedRasterRejected = true; }
    Check("Raster header inspector rejects unsupported signatures instead of guessing",
        unsupportedRasterRejected);

    string tgaConversionPath = Path.Combine(project, "indexed-conversion.tga");
    File.WriteAllBytes(tgaConversionPath, indexedTga);
    string tgaConversionOutput = Path.Combine(temp, "ConvertedTga");
    var tgaConversion = await new TextureConversionService().ConvertBatchAsync(
        [tgaConversionPath], tgaConversionOutput, project, "PNG");
    Check("Texture conversion imports indexed TGA sources into PNG",
        tgaConversion.Count == 1 && tgaConversion[0].Success &&
        tgaConversion[0].Width == 2 && tgaConversion[0].Height == 1 &&
        File.Exists(tgaConversion[0].Output));

    TgaXbox360TiledSurfaceResult tgaXenosSurface =
        new TgaToXbox360TiledSurfaceEncoder().Encode(
            tgaConversionPath, 32, Xbox360TextureEndianMode.None);
    byte[] tgaXenosLinear = Xbox360TextureSurfaceConverter.ConvertTiled2D(
        tgaXenosSurface.TiledData,
        new Xbox360Texture2DDescriptor(2, 1, 32, 4, Xbox360TextureEndianMode.None));
    Check("TGA-to-Xenos RGBA8 encoder produces an auditable tiled surface that round-trips to RGBA pixels",
        tgaXenosSurface.Width == 2 && tgaXenosSurface.Height == 1 &&
        tgaXenosSurface.PitchInBlocks == 32 &&
        tgaXenosSurface.SourceSha256 == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tgaConversionPath))) &&
        tgaXenosSurface.OutputSha256 == Convert.ToHexString(SHA256.HashData(tgaXenosSurface.TiledData)) &&
        tgaXenosLinear.SequenceEqual(new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 255
        }) &&
        tgaXenosSurface.Limitations.Count >= 3);

    TgaXbox360TiledSurfaceResult tgaXenosEndianSurface =
        new TgaToXbox360TiledSurfaceEncoder().Encode(
            tgaConversionPath, 32, Xbox360TextureEndianMode.Swap8In32);
    byte[] tgaXenosEndianRoundTrip = Xbox360TextureSurfaceConverter.ConvertTiled2D(
        tgaXenosEndianSurface.TiledData,
        new Xbox360Texture2DDescriptor(2, 1, 32, 4, Xbox360TextureEndianMode.Swap8In32));
    Check("TGA-to-Xenos encoder applies the selected 8-in-32 endian mode and reverses it on read-back",
        tgaXenosEndianRoundTrip.SequenceEqual(new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 255
        }) &&
        !string.Equals(tgaXenosEndianSurface.OutputSha256, tgaXenosSurface.OutputSha256,
            StringComparison.Ordinal));

    bool invalidTgaXenosPitchRejected = false;
    try
    {
        new TgaToXbox360TiledSurfaceEncoder().Encode(
            tgaConversionPath, 2, Xbox360TextureEndianMode.None);
    }
    catch (ArgumentOutOfRangeException) { invalidTgaXenosPitchRejected = true; }
    Check("TGA-to-Xenos encoder rejects a pitch that is not aligned to 32 pixels",
        invalidTgaXenosPitchRejected);

    using (var cancelledTgaXenos = new CancellationTokenSource())
    {
        cancelledTgaXenos.Cancel();
        bool observed = false;
        try
        {
            new TgaToXbox360TiledSurfaceEncoder().Encode(
                tgaConversionPath, 32, Xbox360TextureEndianMode.None,
                cancelledTgaXenos.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("TGA-to-Xenos encoder observes cancellation before opening the source",
            observed);
    }

    string tgaXenosPackageDirectory = Path.Combine(temp, "TgaXenosPackage");
    TgaXbox360TexturePackageResult tgaXenosPackage =
        new TgaXbox360TexturePackageBuilder().Build(
            tgaConversionPath, tgaXenosPackageDirectory, 32,
            Xbox360TextureEndianMode.None);
    TgaXbox360TextureVerificationReport tgaXenosPackageVerification =
        new TgaXbox360TexturePackageVerifier().Verify(
            tgaXenosPackage.ManifestPath, tgaConversionPath);
    Check("TGA Xenos package builder writes a manifest and verifier replays the original source",
        File.Exists(tgaXenosPackage.TextureDataPath) &&
        File.Exists(tgaXenosPackage.ManifestPath) &&
        tgaXenosPackageVerification.IsValid &&
        tgaXenosPackageVerification.SourceVerified &&
        tgaXenosPackageVerification.ConversionReplayed &&
        tgaXenosPackageVerification.ActualOutputSha256 == tgaXenosPackage.Manifest.OutputSha256);

    string tgaResourceLayoutPath = Path.Combine(
        tgaXenosPackageDirectory,
        Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName);
    Xbox360TextureResourceLayout generatedTgaResourceLayout =
        new Xbox360TextureResourceLayoutReader().Read(tgaResourceLayoutPath);
    Xbox360TextureResourceAddressAuditReport generatedTgaAddressAudit =
        new Xbox360TextureResourceAddressAuditor().Audit(generatedTgaResourceLayout);
    Xbox360TextureResourcePackageVerificationReport generatedTgaPackageAudit =
        new Xbox360TextureResourcePackageVerifier().Verify(
            tgaResourceLayoutPath, tgaXenosPackage.TextureDataPath);
    Check("Verified TGA Xenos exports generate a schema-v1 RGBA8 resource descriptor",
        File.Exists(tgaResourceLayoutPath) &&
        generatedTgaResourceLayout.Dimension == Xbox360TextureResourceDimension.Texture2D &&
        generatedTgaResourceLayout.Format == Xbox360TextureResourceFormat.RGBA8 &&
        generatedTgaResourceLayout.Subresources.Count == 1 &&
        generatedTgaResourceLayout.Subresources[0].DataLength == tgaXenosPackage.Manifest.OutputBytes);
    Check("Generated TGA resource descriptor passes package verification and tiled-address assessment",
        generatedTgaPackageAudit.IsValid &&
        generatedTgaAddressAudit.LayoutIsStructurallyValid &&
        generatedTgaAddressAudit.AllSubresourcesAssessable);
    bool duplicateTgaResourceLayoutRejected = false;
    try
    {
        new Xbox360TextureResourceLayoutDescriptorWriter()
            .WriteTgaRgba8Surface(tgaXenosPackageDirectory, tgaXenosPackage.Manifest);
    }
    catch (IOException) { duplicateTgaResourceLayoutRejected = true; }
    Check("TGA resource descriptor writer refuses to overwrite an existing sidecar",
        duplicateTgaResourceLayoutRejected);

    byte[] originalTgaXenosPackageBytes = File.ReadAllBytes(tgaXenosPackage.TextureDataPath);
    File.WriteAllBytes(tgaXenosPackage.TextureDataPath,
        originalTgaXenosPackageBytes.Concat(new byte[] { 0x5a }).ToArray());
    TgaXbox360TextureVerificationReport tamperedTgaXenosPackage =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosPackage.ManifestPath);
    Check("TGA Xenos package verifier detects output payload tampering",
        !tamperedTgaXenosPackage.IsValid &&
        tamperedTgaXenosPackage.Issues.Any(issue =>
            issue.Contains("length", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(tgaXenosPackage.TextureDataPath, originalTgaXenosPackageBytes);

    byte[] sameLengthTamperedTgaXenosBytes = originalTgaXenosPackageBytes.ToArray();
    sameLengthTamperedTgaXenosBytes[0] ^= 0x01;
    File.WriteAllBytes(tgaXenosPackage.TextureDataPath, sameLengthTamperedTgaXenosBytes);
    TgaXbox360TextureVerificationReport sameLengthTamperedTgaXenosPackage =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosPackage.ManifestPath);
    Check("TGA Xenos package verifier detects same-length payload tampering by SHA-256",
        !sameLengthTamperedTgaXenosPackage.IsValid &&
        sameLengthTamperedTgaXenosPackage.Issues.Any(issue =>
            issue.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(tgaXenosPackage.TextureDataPath, originalTgaXenosPackageBytes);

    byte[] originalTgaXenosManifestBytes = File.ReadAllBytes(tgaXenosPackage.ManifestPath);
    string tgaXenosManifestText = System.Text.Encoding.UTF8.GetString(originalTgaXenosManifestBytes);
    string duplicateSchemaManifest = tgaXenosManifestText.Replace(
        "\"schemaVersion\": 1,",
        "\"schemaVersion\": 1,\n  \"schemaVersion\": 1,",
        StringComparison.Ordinal);
    File.WriteAllText(tgaXenosPackage.ManifestPath, duplicateSchemaManifest);
    TgaXbox360TextureVerificationReport duplicateTgaXenosManifest =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects duplicate manifest properties",
        !duplicateTgaXenosManifest.IsValid &&
        duplicateTgaXenosManifest.Issues.Any(issue =>
            issue.Contains("duplicate JSON property", StringComparison.OrdinalIgnoreCase)));

    string caseVariantDuplicateTgaManifest = tgaXenosManifestText.Replace(
        "\"schemaVersion\": 1,",
        "\"schemaVersion\": 1,\n  \"SchemaVersion\": 1,",
        StringComparison.Ordinal);
    File.WriteAllText(tgaXenosPackage.ManifestPath, caseVariantDuplicateTgaManifest);
    TgaXbox360TextureVerificationReport caseVariantDuplicateTgaVerification =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects case-variant duplicate manifest properties",
        !caseVariantDuplicateTgaVerification.IsValid &&
        caseVariantDuplicateTgaVerification.Issues.Any(issue =>
            issue.Contains("duplicate JSON property", StringComparison.OrdinalIgnoreCase)));

    string unknownTgaManifest = tgaXenosManifestText.Replace(
        "\"schemaVersion\": 1,",
        "\"schemaVersion\": 1,\n  \"untrustedExtra\": true,",
        StringComparison.Ordinal);
    File.WriteAllText(tgaXenosPackage.ManifestPath, unknownTgaManifest);
    TgaXbox360TextureVerificationReport unknownTgaManifestVerification =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosPackage.ManifestPath);
    Check("TGA Xenos package verifier rejects undeclared manifest properties",
        !unknownTgaManifestVerification.IsValid &&
        unknownTgaManifestVerification.Issues.Any(issue =>
            issue.Contains("untrustedExtra", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(tgaXenosPackage.ManifestPath, originalTgaXenosManifestBytes);

    bool duplicateTgaXenosPackageRejected = false;
    try
    {
        new TgaXbox360TexturePackageBuilder().Build(
            tgaConversionPath, tgaXenosPackageDirectory, 32,
            Xbox360TextureEndianMode.None);
    }
    catch (IOException) { duplicateTgaXenosPackageRejected = true; }
    Check("TGA Xenos package builder refuses to overwrite an existing package",
        duplicateTgaXenosPackageRejected);

    using (var cancelledTgaXenosPackage = new CancellationTokenSource())
    {
        cancelledTgaXenosPackage.Cancel();
        bool observed = false;
        try
        {
            new TgaXbox360TexturePackageBuilder().Build(
                tgaConversionPath, Path.Combine(temp, "CancelledTgaXenosPackage"), 32,
                Xbox360TextureEndianMode.None, cancelledTgaXenosPackage.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("TGA Xenos package builder observes cancellation before creating output",
            observed && !Directory.Exists(Path.Combine(temp, "CancelledTgaXenosPackage")));
    }

    string converted = Path.Combine(temp, "Converted");
    var converter = new TextureConversionService();
    bool textureSafetyBlocked = false;
    try { await converter.ConvertBatchAsync([ppm], project, project, "PNG"); } catch (InvalidOperationException) { textureSafetyBlocked = true; }
    Check("Texture conversion blocks using source root as output", textureSafetyBlocked && File.Exists(ppm));
    var generatedTextureSources = new List<(string Format, string Path)>();
    foreach (string format in new[] { "PNG", "BMP", "JPEG", "TIFF" })
    {
        string output = Path.Combine(converted, format);
        var results = await converter.ConvertBatchAsync([ppm], output, project, format, maximumDimension: 1);
        Check($"Texture conversion {format}", results.Count == 1 && results[0].Success && File.Exists(results[0].Output) && results[0].Width == 1 && results[0].Height == 1);
        if (results.Count == 1 && results[0].Success) generatedTextureSources.Add((format, results[0].Output));
    }

    foreach (var generated in generatedTextureSources)
    {
        string sourceDirectory = Path.GetDirectoryName(generated.Path)!;
        string importOutput = Path.Combine(temp, "ImportedTextures", generated.Format);
        var imported = await converter.ConvertBatchAsync(
            [generated.Path], importOutput, sourceDirectory, "PNG");
        Check($"Texture conversion reads {generated.Format} source",
            imported.Count == 1 && imported[0].Success &&
            File.Exists(imported[0].Output) && imported[0].Width == 1 && imported[0].Height == 1);
    }

    foreach (string ddsFourCc in new[] { "DXT1", "DXT3", "DXT5" })
    {
        byte[] ddsSourceBytes = new byte[128 + (ddsFourCc == "DXT1" ? 8 : 16)];
        "DDS "u8.CopyTo(ddsSourceBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(ddsSourceBytes.AsSpan(80), 4);
        System.Text.Encoding.ASCII.GetBytes(ddsFourCc).CopyTo(ddsSourceBytes, 84);
        int colorOffset = ddsFourCc == "DXT1" ? 128 : 136;
        if (ddsFourCc == "DXT3")
            for (int i = 0; i < 8; i++) ddsSourceBytes[128 + i] = 0xFF;
        if (ddsFourCc == "DXT5")
        {
            ddsSourceBytes[128] = 255;
            ddsSourceBytes[129] = 0;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(ddsSourceBytes.AsSpan(colorOffset), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(ddsSourceBytes.AsSpan(colorOffset + 2), 0x07E0);
        string ddsSource = Path.Combine(project, $"convert-{ddsFourCc}.dds");
        File.WriteAllBytes(ddsSource, ddsSourceBytes);
        string ddsOutput = Path.Combine(temp, "ConvertedDDS", ddsFourCc);
        var ddsConverted = await converter.ConvertBatchAsync(
            [ddsSource], ddsOutput, project, "PNG");
        Check($"Texture conversion exports {ddsFourCc} DDS to validated PNG",
            ddsConverted.Count == 1 && ddsConverted[0].Success &&
            File.Exists(ddsConverted[0].Output) && ddsConverted[0].Width == 4 &&
            ddsConverted[0].Height == 4 && ddsConverted[0].Validation.Contains("verified", StringComparison.OrdinalIgnoreCase));
    }

    {
        byte[] floatDds = new byte[156];
        "DDS "u8.CopyTo(floatDds);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(20), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(80), 4);
        "DX10"u8.CopyTo(floatDds.AsSpan(84, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(128), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(132), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(floatDds.AsSpan(140), 1);
        byte[] floatPixel = [0x00, 0x38, 0x00, 0x3C, 0x00, 0x34, 0x00, 0x3C];
        floatPixel.CopyTo(floatDds, 148);
        string floatDdsPath = Path.Combine(project, "linear-dxgi-r16g16b16a16-float.dds");
        File.WriteAllBytes(floatDdsPath, floatDds);
        DdsLinearDecodedTexture floatDecoded = new DdsLinearDecoder().DecodeTopMip(floatDdsPath);
        Check("DXGI R16G16B16A16_FLOAT decodes half-float channels for preview",
            floatDecoded.RgbaPixels.SequenceEqual(new byte[] { 128, 255, 64, 255 }));
        string floatOutput = Path.Combine(temp, "ConvertedFloatDDS");
        var floatConverted = await converter.ConvertBatchAsync([floatDdsPath], floatOutput, project, "PNG");
        Check("DXGI R16G16B16A16_FLOAT exports to a validated PNG",
            floatConverted.Count == 1 && floatConverted[0].Success &&
            File.Exists(floatConverted[0].Output) &&
            floatConverted[0].Width == 1 && floatConverted[0].Height == 1);

        foreach ((uint format, byte[] payload, byte[] expected, string label) in new[]
        {
            (54u, new byte[] { 0x00, 0x38 }, new byte[] { 128, 128, 128, 255 }, "R16_FLOAT"),
            (34u, new byte[] { 0x00, 0x38, 0x00, 0x34 }, new byte[] { 128, 64, 0, 255 }, "R16G16_FLOAT")
        })
        {
            byte[] halfDds = new byte[148 + payload.Length];
            "DDS "u8.CopyTo(halfDds);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(4), 124);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(8), 0x000A1007);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(16), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(20), (uint)payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(76), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(80), 4);
            "DX10"u8.CopyTo(halfDds.AsSpan(84, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(128), format);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(132), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(halfDds.AsSpan(140), 1);
            payload.CopyTo(halfDds, 148);
            string halfPath = Path.Combine(project, $"linear-dxgi-{label}.dds");
            File.WriteAllBytes(halfPath, halfDds);
            DdsTextureInspectionReport halfInspection = new DdsTextureInspector().Inspect(halfPath);
            DdsLinearDecodedTexture halfDecoded = new DdsLinearDecoder().DecodeTopMip(halfPath);
            Check($"DXGI {label} metadata and half-float preview decode",
                halfInspection.PixelFormat == $"DXGI {label}" &&
                halfDecoded.RgbaPixels.SequenceEqual(expected));
            string halfOutput = Path.Combine(temp, $"Converted{label.Replace("G", string.Empty)}");
            var halfConverted = await converter.ConvertBatchAsync([halfPath], halfOutput, project, "PNG");
            Check($"DXGI {label} exports to a read-back-validated PNG",
                halfConverted.Count == 1 && halfConverted[0].Success &&
                File.Exists(halfConverted[0].Output) &&
                halfConverted[0].Width == 1 && halfConverted[0].Height == 1);

            int halfBytesPerPixel = format == 54 ? 2 : 4;
            int halfRowBytes = halfBytesPerPixel * 2;
            int halfPitch = halfRowBytes + 4;
            byte[] paddedHalfDds = new byte[148 + halfPitch];
            halfDds.AsSpan(0, 148).CopyTo(paddedHalfDds);
            BinaryPrimitives.WriteUInt32LittleEndian(paddedHalfDds.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(paddedHalfDds.AsSpan(16), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(paddedHalfDds.AsSpan(20), (uint)halfPitch);
            byte[] paddedHalfPayload = format == 54
                ? new byte[] { 0x00, 0x40, 0x00, 0x7E, 0, 0, 0, 0 }
                : new byte[] { 0x00, 0x40, 0x00, 0xBC, 0x00, 0x7E, 0x00, 0x38, 0, 0, 0, 0 };
            paddedHalfPayload.CopyTo(paddedHalfDds, 148);
            string paddedHalfPath = Path.Combine(project, $"linear-padded-{label}.dds");
            File.WriteAllBytes(paddedHalfPath, paddedHalfDds);
            DdsLinearDecodedTexture paddedHalfDecoded = new DdsLinearDecoder().DecodeTopMip(paddedHalfPath);
            byte[] paddedHalfExpected = format == 54
                ? new byte[] { 255, 255, 255, 255, 0, 0, 0, 255 }
                : new byte[] { 255, 0, 0, 255, 0, 128, 0, 255 };
            Check($"DXGI {label} honors padded pitch and clamps non-finite/out-of-range channels",
                paddedHalfDecoded.Width == 2 && paddedHalfDecoded.Height == 1 &&
                paddedHalfDecoded.RgbaPixels.SequenceEqual(paddedHalfExpected));

            byte[] shortPitchHalfDds = paddedHalfDds.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(shortPitchHalfDds.AsSpan(20), (uint)(halfRowBytes - 1));
            string shortPitchHalfPath = Path.Combine(project, $"linear-short-pitch-{label}.dds");
            File.WriteAllBytes(shortPitchHalfPath, shortPitchHalfDds);
            bool shortPitchRejected = false;
            try { _ = new DdsLinearDecoder().DecodeTopMip(shortPitchHalfPath); }
            catch (InvalidDataException) { shortPitchRejected = true; }
            Check($"DXGI {label} rejects a row pitch shorter than its pixel row", shortPitchRejected);

            byte[] truncatedHalfDds = paddedHalfDds.AsSpan(0, 148 + halfRowBytes - 1).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(truncatedHalfDds.AsSpan(20), (uint)halfRowBytes);
            string truncatedHalfPath = Path.Combine(project, $"linear-truncated-{label}.dds");
            File.WriteAllBytes(truncatedHalfPath, truncatedHalfDds);
            bool truncatedHalfRejected = false;
            try { _ = new DdsLinearDecoder().DecodeTopMip(truncatedHalfPath); }
            catch (InvalidDataException) { truncatedHalfRejected = true; }
            Check($"DXGI {label} rejects a truncated top-mip row", truncatedHalfRejected);
        }
    }

    foreach (uint linearFormat in new uint[] { 28, 87 })
    {
        bool bgra = linearFormat == 87;
        byte[] linearDds = new byte[148 + 8];
        "DDS "u8.CopyTo(linearDds);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(20), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(80), 4);
        "DX10"u8.CopyTo(linearDds.AsSpan(84, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(128), linearFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(132), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(linearDds.AsSpan(140), 1);
        byte[] expectedRgba = [10, 20, 30, 40, 50, 60, 70, 80];
        if (bgra)
        {
            byte[] sourceBgra = [30, 20, 10, 40, 70, 60, 50, 80];
            sourceBgra.CopyTo(linearDds, 148);
        }
        else
        {
            expectedRgba.CopyTo(linearDds, 148);
        }

        string linearPath = Path.Combine(project, $"linear-dxgi-{linearFormat}.dds");
        File.WriteAllBytes(linearPath, linearDds);
        DdsLinearDecodedTexture linearDecoded = new DdsLinearDecoder().DecodeTopMip(linearPath);
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} linear DDS channel decode",
            linearDecoded.Width == 2 && linearDecoded.Height == 1 &&
            linearDecoded.RgbaPixels.SequenceEqual(expectedRgba));

        byte[] paddedRows = new byte[148 + 16];
        linearDds.AsSpan(0, 148).CopyTo(paddedRows);
        BinaryPrimitives.WriteUInt32LittleEndian(paddedRows.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(paddedRows.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(paddedRows.AsSpan(20), 8);
        if (bgra)
        {
            byte[] rows = [30, 20, 10, 40, 0, 0, 0, 0, 70, 60, 50, 80, 0, 0, 0, 0];
            rows.CopyTo(paddedRows, 148);
        }
        else
        {
            byte[] rows = [10, 20, 30, 40, 0, 0, 0, 0, 50, 60, 70, 80, 0, 0, 0, 0];
            rows.CopyTo(paddedRows, 148);
        }
        string paddedPath = Path.Combine(project, $"linear-padded-{linearFormat}.dds");
        File.WriteAllBytes(paddedPath, paddedRows);
        DdsLinearDecodedTexture paddedDecoded = new DdsLinearDecoder().DecodeTopMip(paddedPath);
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} decoder honors padded row pitch",
            paddedDecoded.Width == 1 && paddedDecoded.Height == 2 &&
            paddedDecoded.RgbaPixels.SequenceEqual(expectedRgba));

        string linearOutput = Path.Combine(temp, "ConvertedLinearDDS", linearFormat.ToString());
        var linearConverted = await converter.ConvertBatchAsync([linearPath], linearOutput, project, "PNG");
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} linear DDS exports to validated PNG",
            linearConverted.Count == 1 && linearConverted[0].Success &&
            File.Exists(linearConverted[0].Output) &&
            linearConverted[0].Width == 2 && linearConverted[0].Height == 1);

        byte[] arrayTexture = linearDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(arrayTexture.AsSpan(140), 2);
        string arrayTexturePath = Path.Combine(project, $"linear-array-{linearFormat}.dds");
        File.WriteAllBytes(arrayTexturePath, arrayTexture);
        bool arrayRejected = false;
        try { _ = new DdsLinearDecoder().DecodeTopMip(arrayTexturePath); }
        catch (NotSupportedException) { arrayRejected = true; }
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} decoder rejects texture arrays",
            arrayRejected);

        byte[] invalidAlphaMode = linearDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(invalidAlphaMode.AsSpan(144), 5);
        string invalidAlphaPath = Path.Combine(project, $"linear-invalid-alpha-{linearFormat}.dds");
        File.WriteAllBytes(invalidAlphaPath, invalidAlphaMode);
        bool invalidAlphaRejected = false;
        try { _ = new DdsLinearDecoder().DecodeTopMip(invalidAlphaPath); }
        catch (InvalidDataException) { invalidAlphaRejected = true; }
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} decoder rejects reserved alpha modes",
            invalidAlphaRejected);

        byte[] impossibleLinearMipChain = linearDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(impossibleLinearMipChain.AsSpan(28), 3);
        string impossibleLinearMipPath = Path.Combine(project, $"linear-impossible-mips-{linearFormat}.dds");
        File.WriteAllBytes(impossibleLinearMipPath, impossibleLinearMipChain);
        bool impossibleLinearMipRejected = false;
        try { _ = new DdsLinearDecoder().DecodeTopMip(impossibleLinearMipPath); }
        catch (InvalidDataException) { impossibleLinearMipRejected = true; }
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} decoder rejects impossible mip-chain lengths",
            impossibleLinearMipRejected);

        byte[] overflowingRowPitch = linearDds.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(overflowingRowPitch.AsSpan(20), uint.MaxValue);
        string overflowingPitchPath = Path.Combine(project, $"linear-overflowing-pitch-{linearFormat}.dds");
        File.WriteAllBytes(overflowingPitchPath, overflowingRowPitch);
        bool overflowingPitchRejected = false;
        try { _ = new DdsLinearDecoder().DecodeTopMip(overflowingPitchPath); }
        catch (InvalidDataException) { overflowingPitchRejected = true; }
        Check($"DXGI {(bgra ? "BGRA8" : "RGBA8")} decoder rejects overflowing row-pitch metadata",
            overflowingPitchRejected);
    }

    foreach (string bcFormat in new[] { "ATI1", "ATI2" })
    {
        int blockLength = bcFormat == "ATI1" ? 8 : 16;
        byte[] bcBytes = new byte[128 + blockLength];
        "DDS "u8.CopyTo(bcBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bcBytes.AsSpan(80), 4);
        Encoding.ASCII.GetBytes(bcFormat).CopyTo(bcBytes, 84);
        bcBytes[128] = 255; bcBytes[129] = 0;
        if (bcFormat == "ATI2") { bcBytes[136] = 0; bcBytes[137] = 255; }
        string bcPath = Path.Combine(project, $"fixture-{bcFormat}.dds");
        File.WriteAllBytes(bcPath, bcBytes);
        DdsBc45DecodedTexture decoded = new DdsBc45Decoder().DecodeTopMip(bcPath);
        bool channelsValid = bcFormat == "ATI1"
            ? decoded.RgbaPixels[0] == 255 && decoded.RgbaPixels[1] == 255 && decoded.RgbaPixels[2] == 255
            : decoded.RgbaPixels[0] == 255 && decoded.RgbaPixels[1] == 0 && decoded.RgbaPixels[2] == 255;
        Check($"{bcFormat} BC4/BC5 UNORM top-mip decode", decoded.RgbaPixels.Length == 64 && channelsValid && decoded.RgbaPixels[3] == 255);
        string bcOutput = Path.Combine(temp, "ConvertedBC45", bcFormat);
        var bcConverted = await converter.ConvertBatchAsync([bcPath], bcOutput, project, "PNG");
        Check($"{bcFormat} DDS exports to validated PNG", bcConverted.Count == 1 && bcConverted[0].Success && File.Exists(bcConverted[0].Output) && bcConverted[0].Width == 4 && bcConverted[0].Height == 4);
    }
    foreach (string signedFormat in new[] { "BC4_SNORM", "BC5_SNORM" })
    {
        bool signedBc5 = signedFormat == "BC5_SNORM";
        int blockLength = signedBc5 ? 16 : 8;
        byte[] dx10Bytes = new byte[148 + blockLength];
        "DDS "u8.CopyTo(dx10Bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(80), 4);
        Encoding.ASCII.GetBytes("DX10").CopyTo(dx10Bytes, 84);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(128), signedBc5 ? 84u : 81u);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(132), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(dx10Bytes.AsSpan(140), 1);
        dx10Bytes[148] = 0x7F; dx10Bytes[149] = 0x81;
        if (signedBc5) { dx10Bytes[156] = 0x81; dx10Bytes[157] = 0x7F; }
        string signedPath = Path.Combine(project, $"fixture-{signedFormat}.dds");
        File.WriteAllBytes(signedPath, dx10Bytes);
        DdsBc45DecodedTexture signedDecoded = new DdsBc45Decoder().DecodeTopMip(signedPath);
        bool signedChannels = signedBc5
            ? signedDecoded.RgbaPixels[0] == 255 && signedDecoded.RgbaPixels[1] == 0
            : signedDecoded.RgbaPixels[0] == 255 && signedDecoded.RgbaPixels[1] == 255;
        Check($"{signedFormat} DXGI signed channel decode", signedDecoded.SourceFormat.Contains(signedFormat, StringComparison.OrdinalIgnoreCase) && signedChannels && signedDecoded.RgbaPixels[3] == 255);
        string signedOutput = Path.Combine(temp, "ConvertedBC45Signed", signedFormat);
        var signedConverted = await converter.ConvertBatchAsync([signedPath], signedOutput, project, "PNG");
        Check($"{signedFormat} DDS exports to validated PNG", signedConverted.Count == 1 && signedConverted[0].Success && File.Exists(signedConverted[0].Output));
    }
    foreach (string legacySignedFormat in new[] { "BC4S", "BC5S" })
    {
        bool legacySignedBc5 = legacySignedFormat == "BC5S";
        int legacyBlockLength = legacySignedBc5 ? 16 : 8;
        byte[] legacySignedBytes = new byte[128 + legacyBlockLength];
        "DDS "u8.CopyTo(legacySignedBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(8), 0x000A1007);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(legacySignedBytes.AsSpan(80), 4);
        Encoding.ASCII.GetBytes(legacySignedFormat).CopyTo(legacySignedBytes, 84);
        legacySignedBytes[128] = 0x7F; legacySignedBytes[129] = 0x81;
        if (legacySignedBc5) { legacySignedBytes[136] = 0x81; legacySignedBytes[137] = 0x7F; }
        string legacySignedPath = Path.Combine(project, $"fixture-{legacySignedFormat}.dds");
        File.WriteAllBytes(legacySignedPath, legacySignedBytes);
        DdsTextureInspectionReport legacySignedReport = new DdsTextureInspector().Inspect(legacySignedPath);
        Check($"{legacySignedFormat} legacy signed format inspection",
            legacySignedReport.PixelFormat == (legacySignedBc5 ? "BC5_SNORM" : "BC4_SNORM") &&
            legacySignedReport.IsBlockCompressed && legacySignedReport.EstimatedPayloadBytes == legacyBlockLength);
        DdsBc45DecodedTexture legacySignedDecoded = new DdsBc45Decoder().DecodeTopMip(legacySignedPath);
        bool legacySignedChannels = legacySignedBc5
            ? legacySignedDecoded.RgbaPixels[0] == 255 && legacySignedDecoded.RgbaPixels[1] == 0
            : legacySignedDecoded.RgbaPixels[0] == 255 && legacySignedDecoded.RgbaPixels[1] == 255;
        Check($"{legacySignedFormat} legacy signed top-mip decode",
            legacySignedDecoded.RgbaPixels.Length == 64 && legacySignedChannels && legacySignedDecoded.RgbaPixels[3] == 255);
        string legacySignedOutput = Path.Combine(temp, "ConvertedBC45LegacySigned", legacySignedFormat);
        var legacySignedConverted = await converter.ConvertBatchAsync([legacySignedPath], legacySignedOutput, project, "PNG");
        Check($"{legacySignedFormat} legacy signed DDS exports to validated PNG",
            legacySignedConverted.Count == 1 && legacySignedConverted[0].Success &&
            File.Exists(legacySignedConverted[0].Output) && legacySignedConverted[0].Width == 4 &&
            legacySignedConverted[0].Height == 4);
    }
    string invalidPng = Path.Combine(project, "invalid-texture.png");
    File.WriteAllText(invalidPng, "not an image");
    var invalidImageResult = await converter.ConvertBatchAsync(
        [invalidPng], Path.Combine(temp, "InvalidTextureOutput"), project, "PNG");
    Check("Texture conversion rejects malformed raster source",
        invalidImageResult.Count == 1 && !invalidImageResult[0].Success &&
        !Directory.GetFiles(Path.Combine(temp, "InvalidTextureOutput"), "*.png").Any());

    string prepared = Path.Combine(temp, "Prepared");
    ObjPreparationResult prep = await new ObjPreparationService().PrepareAsync(obj, project, prepared);
    Check("OBJ triangulation and dependency copying", prep.Success && prep.TrianglesWritten == 2 && prep.InvalidFaces == 0 && prep.DependenciesCopied >= 2 && File.Exists(prep.Output));

    string oversizedPreparationObj = Path.Combine(project, "Models", "oversized-preparation-face.obj");
    var oversizedPreparation = new System.Text.StringBuilder();
    for (int vertex = 0; vertex < 257; vertex++)
        oversizedPreparation.Append("v ").Append(vertex).Append(" 0 0\n");
    oversizedPreparation.Append("f ").Append(string.Join(" ", Enumerable.Range(1, 257))).Append('\n');
    File.WriteAllText(oversizedPreparationObj, oversizedPreparation.ToString());
    string oversizedPreparationOutput = Path.Combine(temp, "OversizedPreparation");
    ObjPreparationResult oversizedPreparationResult = await new ObjPreparationService().PrepareAsync(
        oversizedPreparationObj, project, oversizedPreparationOutput);
    Check("OBJ preparation rejects polygons above the 256-corner safety limit",
        oversizedPreparationResult.InvalidFaces == 1 &&
        oversizedPreparationResult.TrianglesWritten == 0 &&
        File.ReadAllText(oversizedPreparationResult.Output).Contains("skipped invalid face"));

    string indexedMeshPath = Path.Combine(temp, "IndexedMesh", "tiny.psmb");
    // Keep the reference document in the source coordinate system. The following
    // coordinate-conversion tests compare transformed exports against this baseline.
    IndexedMeshExportResult indexedExport = new IndexedMeshBufferExporter().Export(
        obj, indexedMeshPath);
    bool indexedHeaderValid = false;
    bool indexedCountsValid = false;
    bool indexedPayloadValid = false;
    using (var indexedStream = File.OpenRead(indexedMeshPath))
    using (var indexedReader = new BinaryReader(indexedStream))
    {
        indexedHeaderValid =
            System.Text.Encoding.ASCII.GetString(indexedReader.ReadBytes(4)) == "PSMB" &&
            indexedReader.ReadUInt16() == 2;
        indexedReader.ReadUInt16(); // Reserved header flags.
        int submeshCount = indexedReader.ReadInt32();
        string materialName = indexedReader.ReadString();
        int vertexCount = indexedReader.ReadInt32();
        int indexCount = indexedReader.ReadInt32();
        byte indexSize = indexedReader.ReadByte();
        indexedReader.ReadByte();
        indexedReader.ReadUInt16();
        indexedCountsValid =
            submeshCount == 1 && materialName == "Demo" &&
            vertexCount == 4 && indexCount == 6 && indexSize == 2;
        float firstX = indexedReader.ReadSingle();
        float firstY = indexedReader.ReadSingle();
        float firstZ = indexedReader.ReadSingle();
        indexedPayloadValid =
            float.IsFinite(firstX) && float.IsFinite(firstY) && float.IsFinite(firstZ);
    }
    Check("Indexed mesh exporter writes versioned PSMB header", indexedExport.PartsWritten == 1 && indexedHeaderValid);
    Check("Indexed mesh exporter writes material, vertex/index counts and compact index format", indexedCountsValid && indexedExport.TriangleCount == 2 && indexedExport.IndexCount == 6);
    Check("Indexed mesh exporter writes finite interleaved vertex payload", indexedPayloadValid && new FileInfo(indexedMeshPath).Length > 32);

    string xboxMaterialPackagePath = Path.Combine(temp, "Xbox360MaterialPipeline");
    Xbox360MaterialAssetPipelineResult xboxMaterialPackage =
        new Xbox360MaterialAssetPipeline().GenerateAndWrite(
            mtl, indexedMeshPath, xboxMaterialPackagePath, project);
    Xbox360MaterialAssetPackageVerificationResult verifiedXboxMaterialPackage =
        Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath);
    Check("Xbox 360 material package verifier validates the published package and all referenced files",
        verifiedXboxMaterialPackage.MaterialsVerified == 1 &&
        verifiedXboxMaterialPackage.TexturesVerified == 1 &&
        verifiedXboxMaterialPackage.TextureBytesVerified == new FileInfo(
            Path.Combine(xboxMaterialPackagePath, "textures", "texture_0000.ppm")).Length &&
        verifiedXboxMaterialPackage.ShaderFilesVerified > 0 &&
        verifiedXboxMaterialPackage.SubmeshesVerified == 1);
    using (var cancelledMaterialPackageVerification = new CancellationTokenSource())
    {
        cancelledMaterialPackageVerification.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360MaterialAssetPackageVerifier.Verify(
                xboxMaterialPackagePath, cancelledMaterialPackageVerification.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xbox 360 material package verification observes cancellation before reading package files",
            cancellationObserved);
    }
    using (System.Text.Json.JsonDocument xboxMaterialManifest =
        System.Text.Json.JsonDocument.Parse(File.ReadAllText(xboxMaterialPackage.ManifestPath)))
    {
        System.Text.Json.JsonElement manifestRoot = xboxMaterialManifest.RootElement;
        System.Text.Json.JsonElement sourceAssets = manifestRoot.GetProperty("SourceAssets");
        System.Text.Json.JsonElement textureFiles = manifestRoot.GetProperty("TextureFiles");
        bool sourceHashesMatch =
            sourceAssets.GetProperty("Mtl").GetProperty("Sha256").GetString() ==
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mtl))) &&
            sourceAssets.GetProperty("Psmb").GetProperty("Sha256").GetString() ==
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(indexedMeshPath)));
        bool bundledTextureMatches = textureFiles.GetArrayLength() == 1 &&
            textureFiles[0].GetProperty("Sha256").GetString() ==
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    File.ReadAllBytes(Path.Combine(xboxMaterialPackagePath, "textures", "texture_0000.ppm"))));
        Check("Xbox 360 material pipeline writes matched shader bindings and bundled textures",
            xboxMaterialPackage.MatchedSubmeshes == 1 &&
            xboxMaterialPackage.Materials == 1 &&
            xboxMaterialPackage.BundledTextures == 1 &&
            xboxMaterialPackage.ShaderFiles > 0 &&
            File.Exists(Path.Combine(xboxMaterialPackagePath, "material-bindings.json")) &&
            File.Exists(xboxMaterialPackage.ManifestPath));
        Check("Xbox 360 material package manifest hashes the exact MTL, PSMB and bundled texture payloads",
            sourceHashesMatch && bundledTextureMatches);
    }
    string bundledMaterialTexture = Path.Combine(
        xboxMaterialPackagePath, "textures", "texture_0000.ppm");
    string xboxMaterialManifestPath = xboxMaterialPackage.ManifestPath;
    string originalXboxMaterialManifest = File.ReadAllText(xboxMaterialManifestPath);
    File.WriteAllText(xboxMaterialManifestPath,
        originalXboxMaterialManifest.Replace(
            "\"TextureIntegrityAlgorithm\": \"SHA-256\"",
            "\"TextureIntegrityAlgorithm\": \"MD5\"",
            StringComparison.Ordinal));
    bool unsupportedMaterialIntegrityAlgorithmRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { unsupportedMaterialIntegrityAlgorithmRejected = true; }
    Check("Xbox 360 material package verifier rejects unsupported integrity algorithm declarations",
        unsupportedMaterialIntegrityAlgorithmRejected);
    File.WriteAllText(xboxMaterialManifestPath, originalXboxMaterialManifest);
    string duplicateMaterialPackageManifestText = originalXboxMaterialManifest.Replace(
        "\"Schema\": \"PortingStudio.Xbox360MaterialAssetPipeline.v1\"",
        "\"Schema\": \"PortingStudio.Xbox360MaterialAssetPipeline.v1\", \"Schema\": \"PortingStudio.Xbox360MaterialAssetPipeline.v1\"",
        StringComparison.Ordinal);
    File.WriteAllText(xboxMaterialManifestPath, duplicateMaterialPackageManifestText);
    bool duplicateMaterialManifestPropertyRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { duplicateMaterialManifestPropertyRejected = true; }
    Check("Xbox 360 material package verifier rejects duplicate JSON properties",
        duplicateMaterialManifestPropertyRejected);
    File.WriteAllText(xboxMaterialManifestPath, originalXboxMaterialManifest);
    File.WriteAllText(xboxMaterialManifestPath,
        originalXboxMaterialManifest.Replace(
            "textures/texture_0000.ppm", "../texture_0000.ppm", StringComparison.Ordinal));
    bool traversalMaterialPathRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { traversalMaterialPathRejected = true; }
    Check("Xbox 360 material package verifier rejects manifest texture paths escaping the package",
        traversalMaterialPathRejected);
    File.WriteAllText(xboxMaterialManifestPath, originalXboxMaterialManifest);
    string bindingsManifestPath = Path.Combine(xboxMaterialPackagePath, "material-bindings.json");
    string originalBindingsManifest = File.ReadAllText(bindingsManifestPath);
    string duplicateBindingsManifest = originalBindingsManifest.Replace(
        "\"Schema\": \"PortingStudio.Xbox360MaterialBindings.v1\"",
        "\"Schema\": \"PortingStudio.Xbox360MaterialBindings.v1\", \"Schema\": \"PortingStudio.Xbox360MaterialBindings.v1\"",
        StringComparison.Ordinal);
    File.WriteAllText(bindingsManifestPath, duplicateBindingsManifest);
    bool duplicateBindingsPropertyRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { duplicateBindingsPropertyRejected = true; }
    Check("Xbox 360 material package verifier rejects duplicate shader-binding JSON properties",
        duplicateBindingsPropertyRejected);
    using (var cancelledMaterialVerification = new CancellationTokenSource())
    {
        cancelledMaterialVerification.Cancel();
        bool materialVerificationCancellationObserved = false;
        try
        {
            Xbox360MaterialAssetPackageVerifier.Verify(
                xboxMaterialPackagePath, cancelledMaterialVerification.Token);
        }
        catch (OperationCanceledException) { materialVerificationCancellationObserved = true; }
        Check("Xbox 360 material package verification honors cancellation before manifest parsing",
            materialVerificationCancellationObserved);
    }
    File.WriteAllText(bindingsManifestPath, originalBindingsManifest);
    File.WriteAllText(bindingsManifestPath,
        originalBindingsManifest.Replace(
            "\"MaterialName\": \"Demo\"", "\"MaterialName\": \"TamperedMaterial\"",
            StringComparison.Ordinal));
    bool mismatchedMaterialBindingRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { mismatchedMaterialBindingRejected = true; }
    Check("Xbox 360 material package verifier rejects mismatched pipeline and shader material identities",
        mismatchedMaterialBindingRejected);
    File.WriteAllText(bindingsManifestPath, originalBindingsManifest);
    File.AppendAllText(bundledMaterialTexture, "tampered");
    bool tamperedMaterialTextureRejected = false;
    try { Xbox360MaterialAssetPackageVerifier.Verify(xboxMaterialPackagePath); }
    catch (InvalidDataException) { tamperedMaterialTextureRejected = true; }
    Check("Xbox 360 material package verifier rejects a modified bundled texture",
        tamperedMaterialTextureRejected);
    bool indexedOverwriteBlocked = false;
    try { new IndexedMeshBufferExporter().Export(obj, indexedMeshPath); } catch (IOException) { indexedOverwriteBlocked = true; }
    Check("Indexed mesh exporter refuses to overwrite an existing output", indexedOverwriteBlocked);

    string longMaterialName = new string('M', 1_025);
    string longMaterialObj = Path.Combine(project, "Models", "long-material-name.obj");
    File.WriteAllText(longMaterialObj, File.ReadAllText(obj).Replace("usemtl Demo", "usemtl " + longMaterialName));
    bool longMaterialNameRejected = false;
    try
    {
        new IndexedMeshBufferExporter().Export(
            longMaterialObj,
            Path.Combine(temp, "IndexedMesh", "long-material-name.psmb"));
    }
    catch (InvalidDataException ex)
    {
        longMaterialNameRejected = ex.Message.Contains("material name", StringComparison.OrdinalIgnoreCase);
    }
    Check("Indexed mesh exporter rejects material names that exceed the PSMB reader limit",
        longMaterialNameRejected);


    string partitionedMeshPath = Path.Combine(temp, "IndexedMesh", "tiny-partitioned.psmb");
    IndexedMeshExportResult partitionedExport = new IndexedMeshBufferExporter().Export(
        obj, partitionedMeshPath, options: new IndexedMeshExportOptions(MaxVerticesPerSubmesh: 3));
    bool partitionDataValid = false;
    using (var partitionStream = File.OpenRead(partitionedMeshPath))
    using (var partitionReader = new BinaryReader(partitionStream))
    {
        partitionReader.ReadBytes(4);
        partitionReader.ReadUInt16();
        partitionReader.ReadUInt16();
        int partitionCount = partitionReader.ReadInt32();
        bool valid = partitionCount == 2;
        int parsedVertices = 0;
        int parsedIndices = 0;
        for (int partIndex = 0; partIndex < partitionCount; partIndex++)
        {
            partitionReader.ReadString();
            int partVertices = partitionReader.ReadInt32();
            int partIndices = partitionReader.ReadInt32();
            byte partIndexSize = partitionReader.ReadByte();
            partitionReader.ReadByte();
            partitionReader.ReadUInt16();
            valid &= partVertices <= 3 && partIndexSize == 2 && partIndices % 3 == 0;
            for (int vertexIndex = 0; vertexIndex < partVertices; vertexIndex++)
                for (int component = 0; component < 12; component++)
                    valid &= float.IsFinite(partitionReader.ReadSingle());
            for (int index = 0; index < partIndices; index++)
                valid &= partitionReader.ReadUInt16() < partVertices;
            parsedVertices += partVertices;
            parsedIndices += partIndices;
        }
        partitionDataValid = valid && partitionStream.Position == partitionStream.Length &&
            parsedVertices == 6 && parsedIndices == 6;
    }
    Check("Indexed mesh exporter partitions material meshes to configured 16-bit vertex limit",
        partitionedExport.PartsWritten == 2 && partitionedExport.TriangleCount == 2 &&
        partitionedExport.IndexCount == 6 && partitionDataValid);

    string indexLimitedMeshPath = Path.Combine(temp, "IndexedMesh", "tiny-index-limited.psmb");
    IndexedMeshExportResult indexLimitedExport = new IndexedMeshBufferExporter().Export(
        obj, indexLimitedMeshPath,
        options: new IndexedMeshExportOptions(MaxIndicesPerSubmesh: 3));
    IndexedMeshBufferDocument indexLimitedDocument = new IndexedMeshBufferReader().Read(indexLimitedMeshPath);
    Check("Indexed mesh exporter partitions submeshes at the reader's index-count limit",
        indexLimitedExport.PartsWritten == 2 &&
        indexLimitedDocument.Submeshes.Count == 2 &&
        indexLimitedDocument.Submeshes.All(part => part.Indices.Count == 3));

    bool invalidPartitionLimitRejected = false;
    try
    {
        new IndexedMeshBufferExporter().Export(
            obj, Path.Combine(temp, "IndexedMesh", "invalid-limit.psmb"),
            options: new IndexedMeshExportOptions(2));
    }
    catch (ArgumentOutOfRangeException) { invalidPartitionLimitRejected = true; }
    Check("Indexed mesh exporter rejects partition limits too small for a triangle",
        invalidPartitionLimitRejected);
    bool invalidIndexPartitionLimitRejected = false;
    try
    {
        new IndexedMeshBufferExporter().Export(
            obj, Path.Combine(temp, "IndexedMesh", "invalid-index-limit.psmb"),
            options: new IndexedMeshExportOptions(MaxIndicesPerSubmesh: 4));
    }
    catch (ArgumentOutOfRangeException) { invalidIndexPartitionLimitRejected = true; }
    Check("Indexed mesh exporter rejects index partition limits that split a triangle",
        invalidIndexPartitionLimitRejected);

    string multiMaterialObj = Path.Combine(project, "Models", "multi-material.obj");
    File.WriteAllText(multiMaterialObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
        "usemtl First\nf 1 2 3\nusemtl Second\nf 1 3 2\n");
    ObjMeshData multiMaterialMesh = new ObjMeshLoader().Load(multiMaterialObj);
    Check("OBJ importer separates mesh parts by material", multiMaterialMesh.Parts.Count == 2);
    bool submeshLimitRejected = false;
    string? submeshLimitError = null;
    try
    {
        new IndexedMeshBufferExporter().Export(
            multiMaterialObj, Path.Combine(temp, "IndexedMesh", "submesh-limit.psmb"),
            options: new IndexedMeshExportOptions(MaxSubmeshes: 1));
    }
    catch (InvalidDataException ex)
    {
        submeshLimitError = ex.Message;
        submeshLimitRejected = ex.Message.Contains("submesh limit", StringComparison.OrdinalIgnoreCase);
    }
    Check("Indexed mesh exporter rejects submesh counts above the reader limit",
        submeshLimitRejected);
    if (!submeshLimitRejected)
        Console.WriteLine($"INFO  Submesh limit test detail: {submeshLimitError ?? "no exception"}");
    IndexedMeshBufferDocument readBack = new IndexedMeshBufferReader().Read(indexedMeshPath);
    Check("PSMB reader round-trips exported material, vertices, indices and counts",
        readBack.Version == 2 && readBack.Submeshes.Count == 1 &&
        readBack.Submeshes[0].MaterialName == "Demo" &&
        readBack.VertexCount == 4 && readBack.TriangleCount == 2 &&
        readBack.Submeshes[0].Indices.Count == 6);
    Check("PSMB v2 round-trips normalized tangent frames and handedness",
        readBack.Submeshes[0].Tangents is { Count: 4 } tangents &&
        tangents.All(tangent =>
            double.IsFinite(tangent.X) && double.IsFinite(tangent.Y) &&
            double.IsFinite(tangent.Z) &&
            Math.Abs(Math.Sqrt((double)tangent.X * tangent.X + (double)tangent.Y * tangent.Y + (double)tangent.Z * tangent.Z) - 1.0) < 0.02 &&
            Math.Abs(Math.Abs(tangent.Handedness) - 1.0) < 0.01));

    string legacyV1MeshPath = Path.Combine(temp, "IndexedMesh", "legacy-v1.psmb");
    using (var legacyStream = File.Create(legacyV1MeshPath))
    using (var legacyWriter = new BinaryWriter(legacyStream))
    {
        legacyWriter.Write(System.Text.Encoding.ASCII.GetBytes("PSMB"));
        legacyWriter.Write((ushort)1);
        legacyWriter.Write((ushort)0);
        legacyWriter.Write(readBack.Submeshes.Count);
        foreach (IndexedMeshSubmesh submesh in readBack.Submeshes)
        {
            legacyWriter.Write(submesh.MaterialName);
            legacyWriter.Write(submesh.Vertices.Count);
            legacyWriter.Write(submesh.Indices.Count);
            legacyWriter.Write((byte)2);
            legacyWriter.Write((byte)0);
            legacyWriter.Write((ushort)0);
            foreach (IndexedMeshVertex vertex in submesh.Vertices)
            {
                legacyWriter.Write(vertex.PositionX);
                legacyWriter.Write(vertex.PositionY);
                legacyWriter.Write(vertex.PositionZ);
                legacyWriter.Write(vertex.NormalX);
                legacyWriter.Write(vertex.NormalY);
                legacyWriter.Write(vertex.NormalZ);
                legacyWriter.Write(vertex.TextureU);
                legacyWriter.Write(vertex.TextureV);
            }
            foreach (ushort index in submesh.Indices)
                legacyWriter.Write(index);
        }
    }
    IndexedMeshBufferDocument legacyV1ReadBack = new IndexedMeshBufferReader().Read(legacyV1MeshPath);
    Check("PSMB reader remains backward-compatible with v1 vertex payloads",
        legacyV1ReadBack.Version == 1 &&
        legacyV1ReadBack.VertexCount == readBack.VertexCount &&
        legacyV1ReadBack.TriangleCount == readBack.TriangleCount &&
        legacyV1ReadBack.Submeshes[0].Tangents is null &&
        legacyV1ReadBack.Submeshes[0].Vertices.SequenceEqual(readBack.Submeshes[0].Vertices));

    string nonOrthogonalTangentPath = Path.Combine(temp, "IndexedMesh", "non-orthogonal-tangent.psmb");
    byte[] nonOrthogonalTangentBytes = File.ReadAllBytes(indexedMeshPath);
    // In v2, the first tangent starts after the 32-byte position/normal/UV payload.
    using (var corruptTangentStream = new FileStream(nonOrthogonalTangentPath, FileMode.Create, FileAccess.Write))
    {
        corruptTangentStream.Write(nonOrthogonalTangentBytes);
    }
    using (var corruptTangentStream = new FileStream(nonOrthogonalTangentPath, FileMode.Open, FileAccess.Write))
    {
        corruptTangentStream.Position = 12 + 1 + System.Text.Encoding.UTF8.GetByteCount("Demo") + 12 + 32;
        using var corruptTangentWriter = new BinaryWriter(corruptTangentStream);
        corruptTangentWriter.Write(0.0f);
        corruptTangentWriter.Write(0.0f);
        corruptTangentWriter.Write(1.0f);
    }
    bool nonOrthogonalTangentRejected = false;
    try { new IndexedMeshBufferReader().Read(nonOrthogonalTangentPath); }
    catch (InvalidDataException ex) { nonOrthogonalTangentRejected = ex.Message.Contains("tangent frame", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects tangent frames that are not orthogonal to their normals",
        nonOrthogonalTangentRejected);

    string invalidNormalPath = Path.Combine(temp, "IndexedMesh", "invalid-normal.psmb");
    File.Copy(indexedMeshPath, invalidNormalPath);
    using (var corruptNormalStream = new FileStream(invalidNormalPath, FileMode.Open, FileAccess.Write))
    {
        // First vertex normal starts 12 bytes after the position in the 32-byte base payload.
        corruptNormalStream.Position = 12 + 1 + System.Text.Encoding.UTF8.GetByteCount("Demo") + 12 + 12;
        using var corruptNormalWriter = new BinaryWriter(corruptNormalStream);
        corruptNormalWriter.Write(0.0f);
        corruptNormalWriter.Write(0.0f);
        corruptNormalWriter.Write(0.0f);
    }
    bool invalidNormalRejected = false;
    try { new IndexedMeshBufferReader().Read(invalidNormalPath); }
    catch (InvalidDataException ex) { invalidNormalRejected = ex.Message.Contains("normal", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB v2 reader rejects zero-length or non-normalized vertex normals",
        invalidNormalRejected);

    string emptyMeshContainerPath = Path.Combine(temp, "IndexedMesh", "empty-container.psmb");
    using (var emptyMeshStream = File.Create(emptyMeshContainerPath))
    using (var emptyMeshWriter = new BinaryWriter(emptyMeshStream))
    {
        emptyMeshWriter.Write(System.Text.Encoding.ASCII.GetBytes("PSMB"));
        emptyMeshWriter.Write((ushort)1);
        emptyMeshWriter.Write((ushort)0);
        emptyMeshWriter.Write(0);
    }
    bool emptyMeshContainerRejected = false;
    try { new IndexedMeshBufferReader().Read(emptyMeshContainerPath); }
    catch (InvalidDataException ex) { emptyMeshContainerRejected = ex.Message.Contains("submesh count", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects empty containers with no submeshes", emptyMeshContainerRejected);

    string truncatedLargeMeshPath = Path.Combine(temp, "IndexedMesh", "truncated-large-mesh.psmb");
    using (var malformedStream = File.Create(truncatedLargeMeshPath))
    using (var malformedWriter = new BinaryWriter(malformedStream))
    {
        malformedWriter.Write(System.Text.Encoding.ASCII.GetBytes("PSMB"));
        malformedWriter.Write((ushort)1);
        malformedWriter.Write((ushort)0);
        malformedWriter.Write(1);
        malformedWriter.Write("Large");
        malformedWriter.Write((int)ushort.MaxValue);
        malformedWriter.Write(30_000_000);
        malformedWriter.Write((byte)2);
        malformedWriter.Write((byte)0);
        malformedWriter.Write((ushort)0);
    }
    bool truncatedLargeMeshRejected = false;
    try { new IndexedMeshBufferReader().Read(truncatedLargeMeshPath); }
    catch (InvalidDataException ex) { truncatedLargeMeshRejected = ex.Message.Contains("payload", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects declared large payloads before allocating mesh arrays", truncatedLargeMeshRejected);

    IndexedMeshSubmesh roundTripPart = readBack.Submeshes[0];
    // Ear clipping starts at the final corner for this convex quad, then
    // clips the first valid ear. Verify the exact resulting vertex payload.
    bool exactVertexPayloadValid =
        roundTripPart.Vertices.Count == 4 &&
        roundTripPart.Vertices[0] == new IndexedMeshVertex(0, 1, 0, 0, 0, 1, 0, 0) &&
        roundTripPart.Vertices[1] == new IndexedMeshVertex(0, 0, 0, 0, 0, 1, 0, 1) &&
        roundTripPart.Vertices[2] == new IndexedMeshVertex(1, 0, 0, 0, 0, 1, 1, 1) &&
        roundTripPart.Vertices[3] == new IndexedMeshVertex(1, 1, 0, 0, 0, 1, 1, 0);
    Check("PSMB round-trip preserves every expected position, normal and UV component",
        exactVertexPayloadValid);

    bool exactIndexPayloadValid =
        roundTripPart.Indices.SequenceEqual(new ushort[] { 0, 1, 2, 2, 3, 0 });
    Check("PSMB round-trip preserves exact triangulated index order",
        exactIndexPayloadValid);

    string canceledMeshPath = Path.Combine(temp, "IndexedMesh", "canceled.psmb");
    using (var canceledMeshExport = new CancellationTokenSource())
    {
        canceledMeshExport.Cancel();
        bool exportCancellationObserved = false;
        try
        {
            new IndexedMeshBufferExporter().Export(
                obj, canceledMeshPath, cancellationToken: canceledMeshExport.Token);
        }
        catch (OperationCanceledException) { exportCancellationObserved = true; }
        Check("Indexed mesh export honors cancellation before creating output",
            exportCancellationObserved && !File.Exists(canceledMeshPath));
    }

    string canceledVerifiedMeshPath = Path.Combine(temp, "IndexedMesh", "canceled-verified.psmb");
    using (var canceledVerifiedExport = new CancellationTokenSource())
    {
        canceledVerifiedExport.Cancel();
        bool verificationCancellationObserved = false;
        try
        {
            new IndexedMeshBufferExporter().ExportWithReadBackValidation(
                obj, canceledVerifiedMeshPath, cancellationToken: canceledVerifiedExport.Token);
        }
        catch (OperationCanceledException) { verificationCancellationObserved = true; }
        Check("Verified mesh export honors cancellation before staging output",
            verificationCancellationObserved && !File.Exists(canceledVerifiedMeshPath) &&
            !File.Exists(canceledVerifiedMeshPath + ".verify.tmp"));
    }

    using (var canceledMeshRead = new CancellationTokenSource())
    {
        canceledMeshRead.Cancel();
        bool readCancellationObserved = false;
        try
        {
            new IndexedMeshBufferReader().Read(indexedMeshPath, canceledMeshRead.Token);
        }
        catch (OperationCanceledException) { readCancellationObserved = true; }
        Check("Indexed mesh reader honors cancellation before parsing",
            readCancellationObserved);
    }

    string verifiedMeshPath = Path.Combine(temp, "IndexedMesh", "tiny-verified.psmb");
    IndexedMeshVerifiedExportResult verifiedMeshExport =
        new IndexedMeshBufferExporter().ExportWithReadBackValidation(obj, verifiedMeshPath);
    Check("Xbox 360 preparation pipeline gates intermediate export on production-reader read-back",
        verifiedMeshExport.IsValid &&
        verifiedMeshExport.ValidationIssues.Count == 0 &&
        verifiedMeshExport.ReadBack.VertexCount == verifiedMeshExport.Export.VertexCount &&
        verifiedMeshExport.ReadBack.TriangleCount == verifiedMeshExport.Export.TriangleCount &&
        File.Exists(verifiedMeshPath));

    Check("PSMB read-back gate publishes the validated candidate at the requested final path",
        verifiedMeshExport.Export.OutputPath == verifiedMeshPath &&
        File.Exists(verifiedMeshPath) &&
        !Directory.EnumerateFiles(Path.GetDirectoryName(verifiedMeshPath)!, "*.verify.tmp").Any());

    string verifiedFlippedMeshPath = Path.Combine(temp, "IndexedMesh", "tiny-verified-flipped.psmb");
    IndexedMeshVerifiedExportResult verifiedFlippedExport =
        new IndexedMeshBufferExporter().ExportWithReadBackValidation(
            obj, verifiedFlippedMeshPath, new MeshCoordinateTransform(Scale: 0.01, FlipX: true));
    Check("Target-preparation read-back gate validates transformed geometry and reversed winding",
        verifiedFlippedExport.IsValid &&
        verifiedFlippedExport.ReadBack.TriangleCount == verifiedFlippedExport.Export.TriangleCount &&
        verifiedFlippedExport.ReadBack.Submeshes.All(part =>
            part.Indices.All(index => index < part.Vertices.Count)));

    string deterministicMeshPath = Path.Combine(temp, "IndexedMesh", "tiny-deterministic.psmb");
    new IndexedMeshBufferExporter().Export(obj, deterministicMeshPath);
    Check("PSMB export is byte-for-byte deterministic for identical OBJ input",
        File.ReadAllBytes(indexedMeshPath).SequenceEqual(File.ReadAllBytes(deterministicMeshPath)));

    string flipXMeshPath = Path.Combine(temp, "IndexedMesh", "flip-x.psmb");
    new IndexedMeshBufferExporter().Export(obj, flipXMeshPath,
        new MeshCoordinateTransform(FlipX: true));
    IndexedMeshBufferDocument flipXDocument = new IndexedMeshBufferReader().Read(flipXMeshPath);
    IndexedMeshSubmesh originalPart = readBack.Submeshes[0];
    IndexedMeshSubmesh flipXPart = flipXDocument.Submeshes[0];
    bool flipXPositionsValid = originalPart.Vertices.Count == flipXPart.Vertices.Count &&
        originalPart.Vertices.Zip(flipXPart.Vertices).All(pair =>
            Math.Abs(pair.First.PositionX + pair.Second.PositionX) < 0.00001 &&
            Math.Abs(pair.First.PositionY - pair.Second.PositionY) < 0.00001 &&
            Math.Abs(pair.First.PositionZ - pair.Second.PositionZ) < 0.00001);
    bool flipXNormalsValid = originalPart.Vertices.Zip(flipXPart.Vertices).All(pair =>
        Math.Abs(pair.First.NormalX + pair.Second.NormalX) < 0.00001 &&
        Math.Abs(pair.First.NormalY - pair.Second.NormalY) < 0.00001 &&
        Math.Abs(pair.First.NormalZ - pair.Second.NormalZ) < 0.00001);
    bool flipXWindingValid = Enumerable.Range(0, originalPart.Indices.Count / 3).All(triangle =>
        flipXPart.Indices[triangle * 3] == originalPart.Indices[triangle * 3] &&
        flipXPart.Indices[triangle * 3 + 1] == originalPart.Indices[triangle * 3 + 2] &&
        flipXPart.Indices[triangle * 3 + 2] == originalPart.Indices[triangle * 3 + 1]);
    Check("Mesh coordinate conversion flips positions and inverse-transpose normals",
        flipXPositionsValid && flipXNormalsValid);
    Check("Mesh coordinate conversion reverses triangle winding for one axis flip",
        flipXWindingValid);

    string flipTextureVPath = Path.Combine(temp, "IndexedMesh", "flip-texture-v.psmb");
    new IndexedMeshBufferExporter().Export(obj, flipTextureVPath,
        new MeshCoordinateTransform(FlipTextureV: true));
    IndexedMeshSubmesh flipTextureVPart =
        new IndexedMeshBufferReader().Read(flipTextureVPath).Submeshes[0];
    bool flipTextureVValid = originalPart.Vertices.Zip(flipTextureVPart.Vertices).All(pair =>
        Math.Abs(pair.First.TextureU - pair.Second.TextureU) < 0.00001 &&
        Math.Abs(pair.First.TextureV + pair.Second.TextureV - 1.0) < 0.00001);
    bool flipTextureVHandednessValid =
        originalPart.Tangents is { Count: > 0 } originalTangents &&
        flipTextureVPart.Tangents is { Count: > 0 } flippedTangents &&
        originalTangents.Zip(flippedTangents).All(pair =>
            Math.Abs(pair.First.Handedness + pair.Second.Handedness) < 0.001);
    Check("Mesh export can flip the texture V axis and correctly invert tangent handedness",
        flipTextureVValid &&
        originalPart.Indices.SequenceEqual(flipTextureVPart.Indices) &&
        flipTextureVHandednessValid);

    string combinedFlipPath = Path.Combine(temp, "IndexedMesh", "flip-x-and-texture-v.psmb");
    new IndexedMeshBufferExporter().Export(obj, combinedFlipPath,
        new MeshCoordinateTransform(FlipX: true, FlipTextureV: true));
    IndexedMeshSubmesh combinedFlipPart =
        new IndexedMeshBufferReader().Read(combinedFlipPath).Submeshes[0];
    bool combinedFlipWindingValid = Enumerable.Range(0, originalPart.Indices.Count / 3).All(triangle =>
        combinedFlipPart.Indices[triangle * 3] == originalPart.Indices[triangle * 3] &&
        combinedFlipPart.Indices[triangle * 3 + 1] == originalPart.Indices[triangle * 3 + 2] &&
        combinedFlipPart.Indices[triangle * 3 + 2] == originalPart.Indices[triangle * 3 + 1]);
    bool combinedFlipTangentHandednessValid =
        originalPart.Tangents is { Count: > 0 } baselineTangents &&
        combinedFlipPart.Tangents is { Count: > 0 } combinedTangents &&
        baselineTangents.Zip(combinedTangents).All(pair =>
            Math.Abs(pair.First.Handedness - pair.Second.Handedness) < 0.001);
    Check("Combined axis reflection and UV flip reverse winding but preserve tangent handedness",
        combinedFlipWindingValid && combinedFlipTangentHandednessValid);

    string twoFlipMeshPath = Path.Combine(temp, "IndexedMesh", "flip-xy.psmb");
    new IndexedMeshBufferExporter().Export(obj, twoFlipMeshPath,
        new MeshCoordinateTransform(FlipX: true, FlipY: true));
    IndexedMeshSubmesh twoFlipPart = new IndexedMeshBufferReader().Read(twoFlipMeshPath).Submeshes[0];
    bool twoFlipWindingPreserved = Enumerable.Range(0, originalPart.Indices.Count / 3).All(triangle =>
        twoFlipPart.Indices[triangle * 3] == originalPart.Indices[triangle * 3] &&
        twoFlipPart.Indices[triangle * 3 + 1] == originalPart.Indices[triangle * 3 + 1] &&
        twoFlipPart.Indices[triangle * 3 + 2] == originalPart.Indices[triangle * 3 + 2]);
    Check("Mesh coordinate conversion preserves winding for two axis flips", twoFlipWindingPreserved);

    string threeFlipMeshPath = Path.Combine(temp, "IndexedMesh", "flip-xyz.psmb");
    new IndexedMeshBufferExporter().Export(obj, threeFlipMeshPath,
        new MeshCoordinateTransform(FlipX: true, FlipY: true, FlipZ: true));
    IndexedMeshSubmesh threeFlipPart = new IndexedMeshBufferReader().Read(threeFlipMeshPath).Submeshes[0];
    bool threeFlipWindingValid = Enumerable.Range(0, originalPart.Indices.Count / 3).All(triangle =>
        threeFlipPart.Indices[triangle * 3] == originalPart.Indices[triangle * 3] &&
        threeFlipPart.Indices[triangle * 3 + 1] == originalPart.Indices[triangle * 3 + 2] &&
        threeFlipPart.Indices[triangle * 3 + 2] == originalPart.Indices[triangle * 3 + 1]);
    Check("Mesh coordinate conversion reverses winding for three axis flips", threeFlipWindingValid);

    bool invalidScaleRejected = false;
    try
    {
        new IndexedMeshBufferExporter().Export(obj,
            Path.Combine(temp, "IndexedMesh", "invalid-scale.psmb"),
            new MeshCoordinateTransform(Scale: double.PositiveInfinity));
    }
    catch (ArgumentOutOfRangeException) { invalidScaleRejected = true; }
    Check("Mesh coordinate conversion rejects non-finite scale", invalidScaleRejected);

    string corruptMeshPath = Path.Combine(temp, "IndexedMesh", "corrupt-index.psmb");
    File.Copy(indexedMeshPath, corruptMeshPath);
    using (var corruptStream = new FileStream(corruptMeshPath, FileMode.Open, FileAccess.Write))
    {
        corruptStream.Seek(-2, SeekOrigin.End);
        corruptStream.WriteByte(0xff);
        corruptStream.WriteByte(0xff);
    }
    bool invalidIndexRejected = false;
    try { new IndexedMeshBufferReader().Read(corruptMeshPath); }
    catch (InvalidDataException) { invalidIndexRejected = true; }
    Check("PSMB reader rejects out-of-range vertex indices", invalidIndexRejected);

    string truncatedMeshPath = Path.Combine(temp, "IndexedMesh", "truncated.psmb");
    File.Copy(indexedMeshPath, truncatedMeshPath);
    using (var truncatedStream = new FileStream(truncatedMeshPath, FileMode.Open, FileAccess.Write))
        truncatedStream.SetLength(truncatedStream.Length - 1);
    bool truncatedFileRejected = false;
    try { new IndexedMeshBufferReader().Read(truncatedMeshPath); }
    catch (InvalidDataException) { truncatedFileRejected = true; }
    Check("PSMB reader rejects truncated vertex/index payloads", truncatedFileRejected);

    string unsupportedFlagsPath = Path.Combine(temp, "IndexedMesh", "unsupported-flags.psmb");
    File.Copy(indexedMeshPath, unsupportedFlagsPath);
    using (var flagsStream = new FileStream(unsupportedFlagsPath, FileMode.Open, FileAccess.Write))
    {
        flagsStream.Position = 6;
        flagsStream.WriteByte(0x01);
    }
    bool unsupportedFlagsRejected = false;
    try { new IndexedMeshBufferReader().Read(unsupportedFlagsPath); }
    catch (InvalidDataException ex) { unsupportedFlagsRejected = ex.Message.Contains("flags", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects unsupported container header flags", unsupportedFlagsRejected);

    string unsupportedVersionPath = Path.Combine(temp, "IndexedMesh", "unsupported-version.psmb");
    File.Copy(indexedMeshPath, unsupportedVersionPath);
    using (var versionStream = new FileStream(unsupportedVersionPath, FileMode.Open, FileAccess.Write))
    {
        versionStream.Position = 4;
        using var versionWriter = new BinaryWriter(versionStream);
        versionWriter.Write((ushort)3);
    }
    bool unsupportedVersionRejected = false;
    try { new IndexedMeshBufferReader().Read(unsupportedVersionPath); }
    catch (InvalidDataException ex) { unsupportedVersionRejected = ex.Message.Contains("version", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects unsupported future container versions", unsupportedVersionRejected);

    string psmbUnexpectedTrailingDataPath = Path.Combine(temp, "IndexedMesh", "psmb-unexpected-trailing-data.psmb");
    File.Copy(indexedMeshPath, psmbUnexpectedTrailingDataPath);
    using (var trailingStream = new FileStream(psmbUnexpectedTrailingDataPath, FileMode.Append, FileAccess.Write))
        trailingStream.WriteByte(0x7f);
    bool psmbTrailingDataRejected = false;
    try { new IndexedMeshBufferReader().Read(psmbUnexpectedTrailingDataPath); }
    catch (InvalidDataException ex) { psmbTrailingDataRejected = ex.Message.Contains("trailing", StringComparison.OrdinalIgnoreCase); }
    Check("PSMB reader rejects unexpected trailing bytes", psmbTrailingDataRejected);

    string trailingMeshPath = Path.Combine(temp, "IndexedMesh", "trailing-data.psmb");
    File.Copy(indexedMeshPath, trailingMeshPath);
    using (var trailingStream = new FileStream(trailingMeshPath, FileMode.Append, FileAccess.Write))
        trailingStream.WriteByte(0x7f);
    bool trailingDataRejected = false;
    try { new IndexedMeshBufferReader().Read(trailingMeshPath); }
    catch (InvalidDataException) { trailingDataRejected = true; }
    Check("PSMB reader rejects unexpected trailing bytes", trailingDataRejected);

    string oversizedMaterialPath = Path.Combine(temp, "IndexedMesh", "oversized-material.psmb");
    byte[] oversizedMaterialBytes = File.ReadAllBytes(indexedMeshPath);
    // The first material string starts at byte 12. 0x81 0x20 encodes 4,097 bytes.
    oversizedMaterialBytes[12] = 0x81;
    oversizedMaterialBytes[13] = 0x20;
    File.WriteAllBytes(oversizedMaterialPath, oversizedMaterialBytes);
    bool oversizedMaterialRejected = false;
    try { new IndexedMeshBufferReader().Read(oversizedMaterialPath); }
    catch (InvalidDataException) { oversizedMaterialRejected = true; }
    Check("PSMB reader rejects oversized material strings before allocation", oversizedMaterialRejected);

    string malformedMaterialPath = Path.Combine(temp, "IndexedMesh", "malformed-material.psmb");
    byte[] malformedMaterialBytes = File.ReadAllBytes(indexedMeshPath);
    malformedMaterialBytes[12] = 0x01;
    malformedMaterialBytes[13] = 0xff;
    File.WriteAllBytes(malformedMaterialPath, malformedMaterialBytes);
    bool malformedMaterialRejected = false;
    try { new IndexedMeshBufferReader().Read(malformedMaterialPath); }
    catch (InvalidDataException) { malformedMaterialRejected = true; }
    Check("PSMB reader rejects invalid UTF-8 material names", malformedMaterialRejected);

    string preparedText = File.ReadAllText(prep.Output);
    Check("OBJ metadata and material assignment preserved", preparedText.Contains("o Quad") && preparedText.Contains("g Front") && preparedText.Contains("usemtl Demo") && preparedText.Contains("f "));

    string packageBuildOutput = Path.Combine(temp, "DependencyClosedPackage");
    PreparedAssetPackageResult builtPackage = await new PreparedAssetPackageBuilder().BuildAsync([obj], project, packageBuildOutput);
    Check("Prepared package builder triangulates selected OBJ", builtPackage.ModelsPrepared == 1 && builtPackage.TrianglesWritten == 2 && File.Exists(Path.Combine(packageBuildOutput, "Models", "tiny.obj")));
    Check("Prepared package builder closes MTL and texture dependencies", File.Exists(Path.Combine(packageBuildOutput, "Models", "tiny.mtl")) && File.Exists(Path.Combine(packageBuildOutput, "Textures", "tiny.ppm")) && builtPackage.FilesWritten >= 3);
    Check("Prepared package builder does not modify source assets", File.ReadAllText(obj).Contains("f -4/-4/-1") && File.Exists(ppm));

    string packageRepairObjSource = Path.Combine(project, "Models", "repair-source.obj");
    string repairSourceText =
        "mtllib tiny.mtl\n" +
        "v 0 0 0\n" +
        "v 1 0 0\n" +
        "v 0 1 0\n" +
        "v 0.0000001 0.0000001 0\n" +
        "v 9 9 9\n" +
        "f 1 2 3\n" +
        "f 1 4 2\n";
    File.WriteAllText(packageRepairObjSource, repairSourceText);
    string repairedPackageOutput = Path.Combine(temp, "RepairedDependencyClosedPackage");
    var packageRepairOptions = new MeshRepairOptions(
        RemoveUnusedVertices: true,
        RemoveDegenerateTriangles: true,
        RepairFaceWinding: true,
        TriangulatePolygons: true,
        QualityPercent: 100);
    PreparedAssetPackageResult repairedPackage = await new PreparedAssetPackageBuilder().BuildAsync(
        [packageRepairObjSource],
        project,
        repairedPackageOutput,
        meshRepairOptions: packageRepairOptions);
    MeshRepairResult? packageRepair = repairedPackage.Repairs?.SingleOrDefault();
    string repairedPackageObj = Path.Combine(repairedPackageOutput, "Models", "repair-source.obj");
    Check("Prepared package can repair OBJ geometry before publishing the package",
        packageRepair is not null &&
        packageRepair.DuplicateVerticesMerged == 1 &&
        packageRepair.UnusedVerticesRemoved == 1 &&
        packageRepair.DegenerateTrianglesRemoved == 1 &&
        packageRepair.OutputVertices == 3 &&
        packageRepair.OutputTriangles == 1 &&
        repairedPackage.TrianglesWritten == 1 &&
        File.Exists(repairedPackageObj));
    Check("Repair-enabled package preserves MTL and texture dependencies",
        File.Exists(Path.Combine(repairedPackageOutput, "Models", "tiny.mtl")) &&
        File.Exists(Path.Combine(repairedPackageOutput, "Textures", "tiny.ppm")) &&
        File.ReadAllText(repairedPackageObj).Contains("mtllib tiny.mtl"));
    Check("Repair-enabled package never changes the original OBJ",
        File.ReadAllText(packageRepairObjSource) == repairSourceText &&
        packageRepair?.OutputPath == repairedPackageObj);
    PreparedPackageMeshRepairReportResult repairAudit =
        new PreparedPackageMeshRepairReportService().CreateAndWrite(
            repairedPackageOutput, repairedPackage.Repairs!, packageRepairOptions);
    using (var repairAuditDocument = System.Text.Json.JsonDocument.Parse(
        File.ReadAllText(repairAudit.OutputPath)))
    {
        var repairAuditRoot = repairAuditDocument.RootElement;
        Check("Mesh repair audit report records portable paths and aggregate repair metrics",
            repairAuditRoot.GetProperty("Schema").GetString() == "PortingStudio.PreparedPackageMeshRepair.v1" &&
            repairAuditRoot.GetProperty("ModelsRepaired").GetInt32() == 1 &&
            repairAuditRoot.GetProperty("TotalDuplicateVerticesMerged").GetInt32() == 1 &&
            repairAuditRoot.GetProperty("TotalUnusedVerticesRemoved").GetInt32() == 1 &&
            repairAuditRoot.GetProperty("TotalDegenerateTrianglesRemoved").GetInt32() == 1 &&
            repairAuditRoot.GetProperty("Items")[0].GetProperty("SourceRelativePath").GetString() == "Models/repair-source.obj");
    }
    PreparedPackageMeshConversionResult repairedMeshConversion =
        await new PreparedPackageMeshConversionService().ConvertAsync(repairedPackageOutput);
    Check("Repaired package OBJ converts to a read-back-validated PSMB with repaired triangle count",
        repairedMeshConversion.ModelsConverted == 1 &&
        repairedMeshConversion.TotalTriangles == 1 &&
        repairedMeshConversion.Items.Single().ReadBackValidated);
    string repairedPackageManifestPath = Path.Combine(repairedPackageOutput, "repair-test-manifest.json");
    var repairedManifestService = new PreparedPackageManifestService();
    PreparedPackageManifest repairedManifest = repairedManifestService.Create(
        repairedPackageOutput, repairedPackageManifestPath, project, CompatibilityProfile.BuiltIns[0].Name);
    PreparedPackageVerificationResult repairedManifestVerification =
        repairedManifestService.Verify(repairedPackageOutput, repairedPackageManifestPath);
    Check("Mesh repair audit report is included in the prepared-package SHA-256 manifest",
        repairedManifest.Files.Any(file =>
            file.RelativePath == "Xbox360-Preparation/MeshRepair/mesh-repair-report.json") &&
        repairedManifestVerification.IsValid &&
        repairedManifestVerification.VerifiedFileCount == repairedManifest.FileCount);
    bool nonEmptyPackageBlocked = false;
    string nonEmptyPackage = Path.Combine(temp, "NonEmptyPackage");
    Directory.CreateDirectory(nonEmptyPackage);
    File.WriteAllText(Path.Combine(nonEmptyPackage, "keep.txt"), "keep");
    try { await new PreparedAssetPackageBuilder().BuildAsync([obj], project, nonEmptyPackage); } catch (IOException) { nonEmptyPackageBlocked = true; }
    Check("Prepared package builder refuses non-empty output folders", nonEmptyPackageBlocked && File.Exists(Path.Combine(nonEmptyPackage, "keep.txt")));
    bool outsideModelBlocked = false;
    try { await new PreparedAssetPackageBuilder().BuildAsync([Path.Combine(temp, "outside.obj")], project, Path.Combine(temp, "OutsidePackage")); } catch (InvalidOperationException) { outsideModelBlocked = true; }
    Check("Prepared package builder rejects models outside source project", outsideModelBlocked);
    bool excessiveModelCountBlocked = false;
    try
    {
        string[] excessiveModels = Enumerable.Range(0, 257).Select(i => Path.Combine(project, "Models", $"model-{i}.obj")).ToArray();
        await new PreparedAssetPackageBuilder().BuildAsync(excessiveModels, project, Path.Combine(temp, "TooManyModelsPackage"));
    }
    catch (InvalidDataException) { excessiveModelCountBlocked = true; }
    Check("Prepared package builder enforces selected-model safety limit", excessiveModelCountBlocked && !Directory.Exists(Path.Combine(temp, "TooManyModelsPackage")));
    string secondObj = Path.Combine(project, "Models", "second.obj");
    File.WriteAllText(secondObj,
        "mtllib tiny.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\n" +
        "v 3 0 0\nv 4 0 0\nv 3 1 0\nf 1 2 3\nf 4 5 6\n");
    string sharedPackageOutput = Path.Combine(temp, "SharedDependencyPackage");
    PreparedAssetPackageResult sharedPackage = await new PreparedAssetPackageBuilder().BuildAsync([obj, secondObj], project, sharedPackageOutput);
    Check("Prepared package builder deduplicates identical shared dependencies", sharedPackage.ModelsPrepared == 2 && sharedPackage.SharedDependenciesDeduplicated == 2 && sharedPackage.FilesWritten == 4);
    Check("Prepared package contains both prepared models and one shared MTL/texture", File.Exists(Path.Combine(sharedPackageOutput, "Models", "tiny.obj")) && File.Exists(Path.Combine(sharedPackageOutput, "Models", "second.obj")) && File.Exists(Path.Combine(sharedPackageOutput, "Models", "tiny.mtl")) && File.Exists(Path.Combine(sharedPackageOutput, "Textures", "tiny.ppm")));

    PreparedPackageMeshConversionResult batchMeshConversion =
        await new PreparedPackageMeshConversionService().ConvertAsync(sharedPackageOutput);
    Check("Prepared package batch-converts every OBJ to validated PSMB intermediates",
        batchMeshConversion.ModelsDiscovered == 2 &&
        batchMeshConversion.ModelsConverted == 2 &&
        batchMeshConversion.TotalTriangles == 4 &&
        batchMeshConversion.Items.All(item => item.ReadBackValidated) &&
        batchMeshConversion.Items.All(item => File.Exists(Path.Combine(sharedPackageOutput,
            item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)))));
    string meshConversionReportPath = Path.Combine(sharedPackageOutput, "Xbox360-Preparation", "IntermediateMeshes", "mesh-conversion-report.json");
    using (var meshReportDocument = System.Text.Json.JsonDocument.Parse(File.ReadAllText(meshConversionReportPath)))
    {
        var meshReportRoot = meshReportDocument.RootElement;
        Check("Batch mesh conversion writes a hash-backed per-model audit report",
            meshReportRoot.GetProperty("Schema").GetString() == "PortingStudio.PreparedPackageMeshConversion.v1" &&
            meshReportRoot.GetProperty("Files").GetArrayLength() == 2 &&
            meshReportRoot.GetProperty("Files").EnumerateArray().All(file =>
                file.GetProperty("Sha256").GetString() is string hash && hash.Length == 64 &&
                file.GetProperty("SizeBytes").GetInt64() > 0) &&
            meshReportRoot.GetProperty("Limitations").GetArrayLength() >= 2);
    }
    Check("Prepared package mesh outputs are independently readable",
        batchMeshConversion.Items.All(item =>
        {
            string meshPath = Path.Combine(sharedPackageOutput,
                item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
            IndexedMeshBufferDocument document = new IndexedMeshBufferReader().Read(meshPath);
            return document.TriangleCount == item.Triangles &&
                document.Submeshes.Count == item.Submeshes;
        }));
    PreparedPackageMeshConversionVerificationResult meshReportVerified =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier checks hashes and PSMB geometry totals",
        meshReportVerified.IsValid && meshReportVerified.FilesVerified == 2 &&
        meshReportVerified.Issues.Count == 0);
    using (var preCancelledMeshReportVerification = new CancellationTokenSource())
    {
        preCancelledMeshReportVerification.Cancel();
        bool observed = false;
        try
        {
            new PreparedPackageMeshConversionReportVerifier().Verify(
                sharedPackageOutput, preCancelledMeshReportVerification.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("Mesh-conversion report verification observes cancellation before hashing files", observed);
    }
    string auditedMeshPath = Path.Combine(sharedPackageOutput,
        batchMeshConversion.Items[0].OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
    byte[] auditedMeshBytes = File.ReadAllBytes(auditedMeshPath);
    byte[] modifiedMeshBytes = auditedMeshBytes.ToArray();
    modifiedMeshBytes[^1] ^= 0x01;
    File.WriteAllBytes(auditedMeshPath, modifiedMeshBytes);
    PreparedPackageMeshConversionVerificationResult tamperedMeshReport =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier detects modified PSMB output",
        !tamperedMeshReport.IsValid &&
        tamperedMeshReport.Issues.Any(issue => issue.Contains("SHA-256 mismatch", StringComparison.Ordinal)));
    File.WriteAllBytes(auditedMeshPath, auditedMeshBytes);
    PreparedPackageMeshConversionVerificationResult restoredMeshReport =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier accepts restored PSMB output",
        restoredMeshReport.IsValid && restoredMeshReport.FilesVerified == 2);

    PreparedPackageMeshQualityResult meshQualityResult =
        new PreparedPackageMeshQualityAnalyzer().AnalyzeAndWrite(sharedPackageOutput, batchMeshConversion);
    Check("Prepared mesh quality analyzer writes per-model bounds and triangle diagnostics",
        meshQualityResult.Report.ModelsInspected == 2 &&
        meshQualityResult.Report.TotalTriangles == batchMeshConversion.TotalTriangles &&
        File.Exists(meshQualityResult.OutputPath) &&
        meshQualityResult.Report.Files.All(file => file.SubmeshDetails.Count > 0));
    Check("Prepared mesh quality analyzer reports bounded vertex reuse and FIFO-16 cache estimates",
        meshQualityResult.Report.Files.All(file =>
            file.SubmeshDetails.All(detail =>
                detail.ReferencedVertices >= 0 &&
                detail.ReferencedVertices <= detail.Vertices &&
                detail.UnreferencedVertices == detail.Vertices - detail.ReferencedVertices &&
                detail.VertexCacheMisses >= detail.ReferencedVertices &&
                detail.EstimatedFifo16Acmr >= 0 &&
                Math.Abs(detail.EstimatedFifo16Acmr -
                    (double)detail.VertexCacheMisses / detail.Triangles) < 1e-9)));
    Check("Prepared mesh quality analyzer distinguishes disconnected geometry islands",
        meshQualityResult.Report.Files.All(file =>
            file.SourceRelativePath.EndsWith("second.obj", StringComparison.OrdinalIgnoreCase)
                ? file.SubmeshDetails.All(detail => detail.ConnectedComponents == 2)
                : file.SubmeshDetails.All(detail => detail.ConnectedComponents == 1)));
    using (var cancelledMeshQuality = new CancellationTokenSource())
    {
        cancelledMeshQuality.Cancel();
        bool cancellationObserved = false;
        try
        {
            new PreparedPackageMeshQualityAnalyzer().AnalyzeAndWrite(
                sharedPackageOutput, batchMeshConversion, cancelledMeshQuality.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Prepared mesh quality analysis honors pre-cancellation before touching output",
            cancellationObserved);
    }

    string budgetTgaPath = Path.Combine(sharedPackageOutput, "Textures", "budget-fixture.tga");
    Directory.CreateDirectory(Path.GetDirectoryName(budgetTgaPath)!);
    byte[] budgetTgaHeader = new byte[18];
    budgetTgaHeader[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(budgetTgaHeader.AsSpan(12, 2), 64);
    BinaryPrimitives.WriteUInt16LittleEndian(budgetTgaHeader.AsSpan(14, 2), 32);
    budgetTgaHeader[16] = 24;
    File.WriteAllBytes(budgetTgaPath, budgetTgaHeader);

    string assetBudgetOutputDirectory = Path.Combine(
        sharedPackageOutput, "Xbox360-Preparation", "AssetBudget");
    using (var canceledAssetBudget = new CancellationTokenSource())
    {
        canceledAssetBudget.Cancel();
        bool cancellationObserved = false;
        try
        {
            new PreparedPackageAssetBudgetService().CreateAndWrite(
                sharedPackageOutput, batchMeshConversion, CompatibilityProfile.BuiltIns[0],
                canceledAssetBudget.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Prepared package asset budget honors pre-cancellation before creating output",
            cancellationObserved && !Directory.Exists(assetBudgetOutputDirectory));
    }

    PreparedPackageAssetBudgetResult preparedBudgetResult =
        new PreparedPackageAssetBudgetService().CreateAndWrite(
            sharedPackageOutput, batchMeshConversion, CompatibilityProfile.BuiltIns[0]);
    Check("Prepared package asset budget inventories PPM and supported TGA textures and writes report",
        preparedBudgetResult.Report.TextureCount == 2 &&
        preparedBudgetResult.Report.SkippedTextureCount == 0 &&
        preparedBudgetResult.Report.Budget.TextureBreakdown?.Count == 2 &&
        preparedBudgetResult.Report.Budget.TextureBreakdown.Any(texture =>
            texture.Name.EndsWith("budget-fixture.tga", StringComparison.OrdinalIgnoreCase)) &&
        File.Exists(preparedBudgetResult.OutputPath) &&
        preparedBudgetResult.Report.Budget.EstimatedMeshBufferBytes > 0 &&
        preparedBudgetResult.Report.Limitations.Any(limitation =>
            limitation.Contains("TGA dimensions are measured", StringComparison.OrdinalIgnoreCase)));

    File.Delete(auditedMeshPath);
    PreparedPackageMeshConversionVerificationResult missingMeshOutput =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier detects a missing PSMB output",
        !missingMeshOutput.IsValid &&
        missingMeshOutput.Issues.Any(issue => issue.Contains("missing", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(auditedMeshPath, auditedMeshBytes);

    string originalMeshReportJson = File.ReadAllText(meshConversionReportPath);
    string firstReportedMeshPath = batchMeshConversion.Items[0].OutputRelativePath.Replace('\\', '/');
    string traversalMeshReportJson = originalMeshReportJson.Replace(
        firstReportedMeshPath,
        "Xbox360-Preparation/IntermediateMeshes/../../../../outside.psmb",
        StringComparison.Ordinal);
    File.WriteAllText(meshConversionReportPath, traversalMeshReportJson);
    PreparedPackageMeshConversionVerificationResult traversalMeshReport =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier rejects traversal paths",
        !traversalMeshReport.IsValid &&
        traversalMeshReport.Issues.Any(issue => issue.Contains("Invalid or duplicate", StringComparison.Ordinal)));
    File.WriteAllText(meshConversionReportPath, "{ malformed json");
    PreparedPackageMeshConversionVerificationResult malformedMeshReport =
        new PreparedPackageMeshConversionReportVerifier().Verify(sharedPackageOutput);
    Check("Mesh-conversion report verifier reports malformed JSON without crashing",
        !malformedMeshReport.IsValid &&
        malformedMeshReport.Issues.Any(issue => issue.Contains("could not be read", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(meshConversionReportPath, originalMeshReportJson);
    string missingMeshReportRoot = Path.Combine(temp, "MissingMeshReportPackage");
    Directory.CreateDirectory(missingMeshReportRoot);
    PreparedPackageMeshConversionVerificationResult missingMeshReport =
        new PreparedPackageMeshConversionReportVerifier().Verify(missingMeshReportRoot);
    Check("Mesh-conversion report verifier clearly reports a missing report",
        !missingMeshReport.IsValid && missingMeshReport.FilesVerified == 0 &&
        missingMeshReport.Issues.Any(issue => issue.Contains("missing", StringComparison.OrdinalIgnoreCase)));

    PreparedPackageDependencyGraphResult dependencyGraph =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(sharedPackageOutput);
    string dependencyGraphJson = File.ReadAllText(dependencyGraph.OutputPath);
    string materialShaderPlanPath = Path.Combine(
        sharedPackageOutput, "Xbox360-Preparation", "Dependencies",
        "material-shader-translation-plan.json");
    string materialShaderPlanJson = File.ReadAllText(materialShaderPlanPath);
    Check("Prepared package dependency graph validates OBJ-to-MTL and MTL-to-texture closure",
        dependencyGraph.ModelsAnalyzed == 2 &&
        dependencyGraph.MaterialLibrariesAnalyzed == 1 &&
        dependencyGraph.EdgesAnalyzed == 4 &&
        dependencyGraph.UnresolvedReferences == 0 &&
        dependencyGraphJson.Contains("PortingStudio.PreparedPackageDependencyGraph.v1") &&
        dependencyGraphJson.Contains("IsDependencyClosed") &&
        dependencyGraphJson.Contains("tiny.ppm") &&
        dependencyGraphJson.Contains("MaterialShaderPlanRelativePath") &&
        dependencyGraphJson.Contains("Xbox360-Preparation/Dependencies/material-shader-translation-plan.json") &&
        dependencyGraphJson.Contains("MaterialsPlanned") &&
        dependencyGraphJson.Contains("MaterialsRequiringManualReview"));
    Check("Prepared package dependency analysis emits a material shader plan from resolved MTL data",
        materialShaderPlanJson.Contains("PortingStudio.MaterialShaderTranslationPlan.v1") &&
        materialShaderPlanJson.Contains("MaterialsPlanned") &&
        materialShaderPlanJson.Contains("Material"));

    Check("Prepared package material shader plan stores portable package-relative texture paths",
        !materialShaderPlanJson.Contains(sharedPackageOutput, StringComparison.OrdinalIgnoreCase) &&
        !materialShaderPlanJson.Contains("../", StringComparison.Ordinal));

    string brokenDependencyRoot = Path.Combine(temp, "BrokenDependencyPackage");
    Directory.CreateDirectory(Path.Combine(brokenDependencyRoot, "Models"));
    File.WriteAllText(Path.Combine(brokenDependencyRoot, "Models", "broken.obj"),
        "mtllib missing.mtl\nmtllib ../../outside.mtl\n");
    PreparedPackageDependencyGraphResult brokenDependencyGraph =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(brokenDependencyRoot);
    string brokenShaderPlanPath = Path.Combine(
        brokenDependencyRoot, "Xbox360-Preparation", "Dependencies",
        "material-shader-translation-plan.json");
    Check("Prepared package dependency graph reports missing and escaping MTL references",
        brokenDependencyGraph.UnresolvedReferences == 2 &&
        brokenDependencyGraph.Warnings.Count >= 2 &&
        File.Exists(brokenDependencyGraph.OutputPath) &&
        File.Exists(brokenShaderPlanPath));

    ScanReport preparedMeshScan = await new DirectoryAnalyzer().AnalyzeAsync(sharedPackageOutput);
    CompatibilityReport preparedMeshReport = new CompatibilityAnalyzer().Analyze(preparedMeshScan);
    Check("Prepared package compatibility analysis validates all generated PSMB intermediates",
        preparedMeshReport.IntermediateMeshCount == 2 &&
        preparedMeshReport.ValidIntermediateMeshCount == 2 &&
        preparedMeshReport.Assets.Count(asset =>
            asset.AssetType == "PSMB intermediate mesh" &&
            asset.StructuralStatus == "Valid") == 2);

    bool repeatedBatchBlocked = false;
    try { await new PreparedPackageMeshConversionService().ConvertAsync(sharedPackageOutput); }
    catch (IOException) { repeatedBatchBlocked = true; }
    Check("Batch mesh conversion refuses to overwrite an existing output set", repeatedBatchBlocked);

    string failingBatchRoot = Path.Combine(temp, "failing-mesh-batch");
    Directory.CreateDirectory(failingBatchRoot);
    File.Copy(obj, Path.Combine(failingBatchRoot, "a-valid.obj"));
    File.WriteAllText(Path.Combine(failingBatchRoot, "z-invalid.obj"), "this file contains no OBJ geometry\\n");
    bool invalidBatchRejected = false;
    try { await new PreparedPackageMeshConversionService().ConvertAsync(failingBatchRoot); }
    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
    {
        invalidBatchRejected = true;
    }
    Check("Failed package mesh conversion publishes no partial output folder",
        invalidBatchRejected &&
        !Directory.Exists(Path.Combine(failingBatchRoot, "Xbox360-Preparation", "IntermediateMeshes")) &&
        !Directory.EnumerateDirectories(failingBatchRoot, ".portingstudio-meshbatch-*").Any());

    using var cancelledBatchTokenSource = new CancellationTokenSource();
    cancelledBatchTokenSource.Cancel();
    bool cancelledBatchRejected = false;
    try
    {
        await new PreparedPackageMeshConversionService().ConvertAsync(
            failingBatchRoot, cancelledBatchTokenSource.Token);
    }
    catch (OperationCanceledException) { cancelledBatchRejected = true; }
    Check("Cancelled package mesh conversion leaves no published output or staging directory",
        cancelledBatchRejected &&
        !Directory.Exists(Path.Combine(failingBatchRoot, "Xbox360-Preparation", "IntermediateMeshes")) &&
        !Directory.EnumerateDirectories(failingBatchRoot, ".portingstudio-meshbatch-*").Any());

    bool safetyBlocked = false;
    try { await new ObjPreparationService().PrepareAsync(obj, project, project); } catch (InvalidOperationException) { safetyBlocked = true; }
    Check("Output folder safety blocks source overwrite", safetyBlocked && File.Exists(obj));
    // Dedicated MTL parser regression fixture.
    string mtlParserProject = Path.Combine(temp, "MtlParserFixture");
    string mtlParserModels = Path.Combine(mtlParserProject, "Models");
    string mtlParserTextures = Path.Combine(mtlParserProject, "Textures");
    Directory.CreateDirectory(mtlParserModels);
    Directory.CreateDirectory(mtlParserTextures);

    string quotedTexture = Path.Combine(mtlParserTextures, "quoted texture.ppm");
    string unquotedTexture = Path.Combine(mtlParserTextures, "unquoted texture.ppm");
    File.WriteAllText(quotedTexture, "quoted texture fixture");
    File.WriteAllText(unquotedTexture, "unquoted texture fixture");

    string parserMtl = Path.Combine(mtlParserModels, "parser.mtl");
    File.WriteAllText(parserMtl,
        "newmtl ParserTest\n" +
        "map_Kd -clamp on -bm 0.2 \"../Textures/quoted texture.ppm\"\n" +
        "map_Ks -clamp on ../Textures/unquoted texture.ppm\n");

    string parserObj = Path.Combine(mtlParserModels, "parser.obj");
    File.WriteAllText(parserObj,
        "mtllib parser.mtl\n" +
        "v 0 0 0\n" +
        "v 1 0 0\n" +
        "v 0 1 0\n" +
        "f 1 2 3\n");

    string parserOutput = Path.Combine(temp, "MtlParserPrepared");
    ObjPreparationResult parserPrep = await new ObjPreparationService()
        .PrepareAsync(parserObj, mtlParserProject, parserOutput);

    string copiedQuotedTexture = Path.Combine(parserOutput, "Textures", "quoted texture.ppm");
    string copiedUnquotedTexture = Path.Combine(parserOutput, "Textures", "unquoted texture.ppm");
    string copiedParserMtl = Path.Combine(parserOutput, "Models", "parser.mtl");

    Check("MTL map options and filenames with spaces",
        parserPrep.Success &&
        parserPrep.DependenciesCopied == 3 &&
        File.Exists(copiedParserMtl) &&
        File.Exists(copiedQuotedTexture) &&
        File.Exists(copiedUnquotedTexture));

    Check("MTL spaced texture contents preserved",
        File.Exists(copiedQuotedTexture) &&
        File.ReadAllText(copiedQuotedTexture) == "quoted texture fixture" &&
        File.Exists(copiedUnquotedTexture) &&
        File.ReadAllText(copiedUnquotedTexture) == "unquoted texture fixture");
    string invalidPrepared = Path.Combine(temp, "PreparedInvalid");
    ObjPreparationResult invalidPrep = await new ObjPreparationService().PrepareAsync(invalidObj, project, invalidPrepared);
    Check("Invalid OBJ face reported without aborting preparation", invalidPrep.Success && invalidPrep.InvalidFaces == 1 && File.ReadAllText(invalidPrep.Output).Contains("skipped invalid face"));

    string broken = Path.Combine(project, "Textures", "broken.ppm"); File.WriteAllText(broken, "P3\n2 2\n255\n1 2");
    bool invalidHandled = false; try { new PpmTextureInspector().Inspect(broken); } catch (InvalidDataException) { invalidHandled = true; }
    Check("Invalid PPM handling", invalidHandled);


    // Mesh repair/optimization regression coverage.
    string repairObj = Path.Combine(project, "Models", "repair-input.obj");
    File.WriteAllText(repairObj,
        "mtllib tiny.mtl\no RepairFixture\ng Body\nusemtl Demo\n" +
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nv 0 0 0\nv 9 9 9\n" +
        "vt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nvn 0 0 1\n" +
        "f 1/1/1 2/2/1 3/3/1\nf 1/1/1 4/4/1 3/3/1\nf 1/1/1 5/1/1 2/2/1\n");
    string repairOutput = Path.Combine(temp, "MeshRepair", "repair-output.obj");
    MeshRepairResult repairResult = await new MeshRepairOptimizationService().RepairAsync(repairObj, repairOutput);
    Check("Mesh repair writes a separate output and preserves original", repairResult.OutputPath == repairOutput && File.Exists(repairOutput) && File.Exists(repairObj));
    Check("Mesh repair merges duplicate positions", repairResult.DuplicateVerticesMerged == 1 && repairResult.OutputVertices < repairResult.InputVertices);
    Check("Mesh repair removes degenerate triangles", repairResult.DegenerateTrianglesRemoved == 1 && repairResult.OutputTriangles == 2);
    Check("Mesh repair removes unused vertices", repairResult.UnusedVerticesRemoved >= 1);
    Check("Mesh repair preserves UV, normal and section declarations", File.ReadAllText(repairOutput).Contains("vt 0 0") && File.ReadAllText(repairOutput).Contains("vn 0 0 1") && File.ReadAllText(repairOutput).Contains("usemtl Demo") && File.ReadAllText(repairOutput).Contains("g Body") && File.ReadAllText(repairOutput).Contains("o RepairFixture"));
    ObjInspectionReport repairedInspection = new ObjModelInspector().Inspect(repairOutput);
    Check("Repaired OBJ parses with no invalid face references", repairedInspection.InvalidFaceCount == 0 && repairedInspection.TriangleCount == 2);
    MeshQualityResult repairedQuality = new MeshQualityAnalyzer().Analyze(repairOutput);
    Check("Mesh repair corrects inconsistent local face winding", repairedQuality.InconsistentWindingEdgeCount == 0);
    Check("Mesh repair warns that preserved explicit normals may need regeneration",
        repairResult.FacesReoriented > 0 &&
        repairResult.Warnings.Any(w => w.Contains("vertex normals", StringComparison.OrdinalIgnoreCase)));
    bool overwriteBlocked = false;
    try { await new MeshRepairOptimizationService().RepairAsync(repairObj, repairObj); } catch (IOException) { overwriteBlocked = true; }
    Check("Mesh repair refuses to overwrite source", overwriteBlocked);

    string existingRepairOutput = Path.Combine(temp, "MeshRepair", "existing-output.obj");
    File.WriteAllText(existingRepairOutput, "keep existing output");
    bool existingOutputBlocked = false;
    try { await new MeshRepairOptimizationService().RepairAsync(repairObj, existingRepairOutput); }
    catch (IOException) { existingOutputBlocked = true; }
    Check("Mesh repair never overwrites an existing destination",
        existingOutputBlocked && File.ReadAllText(existingRepairOutput) == "keep existing output");

    string cancelledRepairOutput = Path.Combine(temp, "MeshRepair", "cancelled-output.obj");
    using (var cancelledRepairToken = new CancellationTokenSource())
    {
        cancelledRepairToken.Cancel();
        bool repairCancelled = false;
        try
        {
            new MeshRepairOptimizationService().Repair(
                repairObj, cancelledRepairOutput, new MeshRepairOptions(), cancelledRepairToken.Token);
        }
        catch (OperationCanceledException) { repairCancelled = true; }
        Check("Cancelled mesh repair does not create a partial destination",
            repairCancelled && !File.Exists(cancelledRepairOutput) &&
            !Directory.GetFiles(Path.GetDirectoryName(cancelledRepairOutput)!, "*.tmp").Any());
    }
    string negativeRepairSource = Path.Combine(project, "Models", "repair-negative.obj");
    File.WriteAllText(negativeRepairSource, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1\nv 50 50 50\n");
    string negativeRepairOutput = Path.Combine(temp, "MeshRepair", "repair-negative-output.obj");
    MeshRepairResult negativeRepair = await new MeshRepairOptimizationService().RepairAsync(negativeRepairSource, negativeRepairOutput);
    ObjInspectionReport negativeRepairInspection = new ObjModelInspector().Inspect(negativeRepairOutput);
    Check("Mesh repair resolves negative OBJ indices at the face declaration", negativeRepair.OutputTriangles == 1 && negativeRepairInspection.TriangleCount == 1 && negativeRepairInspection.InvalidFaceCount == 0);

    string precisionRepairSource = Path.Combine(project, "Models", "repair-double-precision.obj");
    File.WriteAllText(precisionRepairSource,
        "v 1000000000000 1000000000000 0\nv 1000000000001 1000000000000 0\nv 1000000000000 1000000000001 0\nf 1 2 3\n");
    string precisionRepairOutput = Path.Combine(temp, "MeshRepair", "repair-double-precision-output.obj");
    MeshRepairResult precisionRepair = await new MeshRepairOptimizationService().RepairAsync(
        precisionRepairSource, precisionRepairOutput);
    ObjInspectionReport precisionRepairInspection = new ObjModelInspector().Inspect(precisionRepairOutput);
    Check("Mesh repair preserves distinct nearby vertices at large world offsets",
        precisionRepair.OutputVertices == 3 &&
        precisionRepair.OutputTriangles == 1 &&
        precisionRepair.DegenerateTrianglesRemoved == 0 &&
        precisionRepairInspection.TriangleCount == 1);

    string tinyTriangleSource = Path.Combine(project, "Models", "repair-tiny-triangle.obj");
    File.WriteAllText(tinyTriangleSource,
        "v 0 0 0\nv 0.000001 0 0\nv 0 0.000001 0\nf 1 2 3\n");
    string tinyTriangleOutput = Path.Combine(temp, "MeshRepair", "repair-tiny-triangle-output.obj");
    MeshRepairResult tinyTriangleRepair = await new MeshRepairOptimizationService().RepairAsync(
        tinyTriangleSource, tinyTriangleOutput,
        new MeshRepairOptions(DuplicateTolerance: 0, RepairFaceWinding: false));
    Check("Mesh repair keeps valid tiny triangles instead of applying a fixed world-unit area cutoff",
        tinyTriangleRepair.OutputTriangles == 1 &&
        tinyTriangleRepair.DegenerateTrianglesRemoved == 0);

    string defaultToleranceSource = Path.Combine(project, "Models", "repair-default-tolerance.obj");
    File.WriteAllText(defaultToleranceSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1.0000005 0 0\nv 1 1 0\n" +
        "f 1 2 3\nf 4 5 3\n");
    string defaultToleranceOutput = Path.Combine(temp, "MeshRepair", "repair-default-tolerance-output.obj");
    MeshRepairResult defaultToleranceRepair = await new MeshRepairOptimizationService().RepairAsync(
        defaultToleranceSource, defaultToleranceOutput,
        new MeshRepairOptions(RepairFaceWinding: false));
    Check("Mesh repair default duplicate tolerance scales with model bounds",
        defaultToleranceRepair.DuplicateVerticesMerged == 1 &&
        defaultToleranceRepair.OutputVertices == 4 &&
        defaultToleranceRepair.OutputTriangles == 2);

    string explicitZeroToleranceOutput = Path.Combine(temp, "MeshRepair", "repair-zero-tolerance-output.obj");
    MeshRepairResult explicitZeroToleranceRepair = await new MeshRepairOptimizationService().RepairAsync(
        defaultToleranceSource, explicitZeroToleranceOutput,
        new MeshRepairOptions(DuplicateTolerance: 0, RepairFaceWinding: false));
    Check("Mesh repair honors an explicitly zero duplicate tolerance",
        explicitZeroToleranceRepair.DuplicateVerticesMerged == 0 &&
        explicitZeroToleranceRepair.OutputVertices == 5);

    string uvSeamSource = Path.Combine(project, "Models", "repair-uv-seam.obj");
    File.WriteAllText(uvSeamSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 0 0\nv 1 1 0\n" +
        "vt 0 0\nvt 1 0\nvt 0 1\nvt 0.5 0\nvt 1 1\n" +
        "f 1/1 2/2 3/3\nf 4/4 5/5 3/3\n");
    string uvSeamOutput = Path.Combine(temp, "MeshRepair", "repair-uv-seam-output.obj");
    MeshRepairResult uvSeamRepair = await new MeshRepairOptimizationService().RepairAsync(
        uvSeamSource, uvSeamOutput,
        new MeshRepairOptions(DuplicateTolerance: 0.000001, RepairFaceWinding: false, PreserveBoundariesAndSharpEdges: false));
    string uvSeamText = File.ReadAllText(uvSeamOutput);
    Check("Mesh repair merges duplicate positions without destroying UV seams",
        uvSeamRepair.DuplicateVerticesMerged == 1 &&
        uvSeamRepair.OutputVertices == 4 &&
        uvSeamRepair.OutputTriangles == 2 &&
        uvSeamText.Contains("f 2/4") &&
        uvSeamText.Contains("f 1/1 2/2 3/3"));
    string boundaryPreservedOutput = Path.Combine(temp, "MeshRepair", "repair-boundary-preserved.obj");
    MeshRepairResult boundaryPreserved = await new MeshRepairOptimizationService().RepairAsync(
        uvSeamSource, boundaryPreservedOutput,
        new MeshRepairOptions(QualityPercent: 50, PreserveBoundariesAndSharpEdges: true, RepairFaceWinding: false));
    Check("Feature-aware simplification preserves open boundary vertices",
        boundaryPreserved.DuplicateVerticesMerged == 0 && boundaryPreserved.OutputVertices == 5 &&
        boundaryPreserved.Warnings.Any(w => w.Contains("open boundaries", StringComparison.OrdinalIgnoreCase)));

    string sharpFeatureSource = Path.Combine(project, "Models", "repair-sharp-feature.obj");
    File.WriteAllText(sharpFeatureSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nv 0.0001 0 0\n" +
        "f 1 3 2\nf 1 2 4\nf 1 4 3\nf 2 3 4\n");
    string sharpFeatureOutput = Path.Combine(temp, "MeshRepair", "repair-sharp-feature-output.obj");
    MeshRepairResult sharpFeature = await new MeshRepairOptimizationService().RepairAsync(
        sharpFeatureSource, sharpFeatureOutput,
        new MeshRepairOptions(QualityPercent: 50, PreserveBoundariesAndSharpEdges: true, RepairFaceWinding: false));
    Check("Feature-aware simplification protects sharp-edge vertices on closed meshes",
        sharpFeature.DuplicateVerticesMerged == 0 &&
        sharpFeature.Warnings.Any(w => w.Contains("sharp edges", StringComparison.OrdinalIgnoreCase)));


    string malformedCornerSource = Path.Combine(project, "Models", "repair-malformed-corners.obj");
    File.WriteAllText(malformedCornerSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvn 0 0 1\n" +
        "f 1 2 3\nf 1/ 2/1 3/1\nf 1// 2//1 3//1\nf 1/1/1/2 2/1/1 3/1/1\n");
    string malformedCornerOutput = Path.Combine(temp, "MeshRepair", "repair-malformed-corners-output.obj");
    MeshRepairResult malformedCornerRepair = await new MeshRepairOptimizationService().RepairAsync(
        malformedCornerSource, malformedCornerOutput);
    string malformedCornerText = File.ReadAllText(malformedCornerOutput);
    Check("Mesh repair rejects malformed OBJ face-corner syntax without dropping source evidence",
        malformedCornerRepair.OutputTriangles == 1 &&
        malformedCornerRepair.InvalidFacesPreservedAsComments == 3 &&
        malformedCornerText.Contains("invalid source face preserved as comment") &&
        new ObjModelInspector().Inspect(malformedCornerOutput).InvalidFaceCount == 0);


    string simplifiedObj = Path.Combine(temp, "MeshRepair", "simplified.obj");
    MeshRepairResult simplified = await new MeshRepairOptimizationService().RepairAsync(repairObj, simplifiedObj, new MeshRepairOptions(QualityPercent: 90));
    Check("Configurable vertex-cluster simplification runs and reports reduction", simplified.OutputVertices <= repairResult.OutputVertices && simplified.Warnings.Any(w => w.Contains("approximate", StringComparison.OrdinalIgnoreCase)));


    // MTL intermediate material conversion regression coverage.
    string materialManifest = Path.Combine(temp, "MaterialExport", "tiny.material.json");
    MaterialConversionResult materialConversion = new MtlMaterialConversionService().Convert(mtl, materialManifest, project);
    string materialJson = File.ReadAllText(materialManifest);
    Check("MTL conversion exports engine-neutral material manifest", materialConversion.Materials == 1 && File.Exists(materialManifest) && materialJson.Contains("Demo") && materialJson.Contains("Diffuse"));
    MaterialConversionResult readOnlyMaterialInspection =
        new MtlMaterialConversionService().Inspect(mtl, project);

    using (var canceledMtlInspection = new CancellationTokenSource())
    {
        canceledMtlInspection.Cancel();
        bool cancellationObserved = false;
        try
        {
            new MtlMaterialConversionService().Inspect(
                mtl, project, canceledMtlInspection.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("MTL material inspection honors pre-cancellation before reading source",
            cancellationObserved);
    }
    Check("MTL read-only inspection resolves dependencies without writing a manifest",
        readOnlyMaterialInspection.OutputPath.Length == 0 &&
        readOnlyMaterialInspection.Materials == 1 &&
        readOnlyMaterialInspection.MaterialDescriptions![0].Textures.Count == 2 &&
        readOnlyMaterialInspection.MaterialDescriptions[0].Textures.All(texture => texture.Exists));
    string inspectedMaterialShaderPlanPath = Path.Combine(temp, "MaterialExport", "inspected-materials.shader-plan.json");
    MaterialShaderTranslationPlanResult inspectedMaterialShaderPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            readOnlyMaterialInspection.MaterialDescriptions!, inspectedMaterialShaderPlanPath,
            allowedTextureRootDirectory: project);
    Check("MTL read-only inspection feeds the shader planner without an intermediate source rewrite",
        inspectedMaterialShaderPlan.Plan.MaterialsPlanned == readOnlyMaterialInspection.Materials &&
        inspectedMaterialShaderPlan.Plan.Materials[0].MaterialName == "Demo" &&
        File.Exists(inspectedMaterialShaderPlanPath) &&
        !File.Exists(Path.Combine(project, "Models", "Demo.shader-plan.json")));

    string outsideShaderTexturePath = Path.Combine(temp, "outside-shader-texture.png");
    File.WriteAllBytes(outsideShaderTexturePath, [1, 2, 3]);
    ConvertedMaterialDescription escapingShaderTextureFixture =
        readOnlyMaterialInspection.MaterialDescriptions![0] with
        {
            Textures =
            [
                new MaterialTextureReference("map_Kd", "../outside-shader-texture.png", true, outsideShaderTexturePath)
            ]
        };
    bool escapingShaderTextureRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { escapingShaderTextureFixture },
            Path.Combine(temp, "escaping-shader-texture-plan.json"),
            allowedTextureRootDirectory: project);
    }
    catch (InvalidDataException) { escapingShaderTextureRejected = true; }
    Check("Material shader planner rejects resolved textures outside the allowed project root",
        escapingShaderTextureRejected);

    ConvertedMaterialDescription unresolvedTraversalTextureFixture =
        readOnlyMaterialInspection.MaterialDescriptions![0] with
        {
            Textures =
            [
                new MaterialTextureReference("map_Kd", "../../outside.png", false, null)
            ]
        };
    MaterialShaderTranslationPlanResult unresolvedTraversalTexturePlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { unresolvedTraversalTextureFixture },
            Path.Combine(temp, "unresolved-traversal-shader-plan.json"),
            allowedTextureRootDirectory: project);
    Check("Material shader planner safely labels unresolved traversal references without preserving unsafe paths",
        unresolvedTraversalTexturePlan.Plan.Materials.Single().TextureBindings.Single().RelativePath ==
            "__unresolved__/texture_0000" &&
        !unresolvedTraversalTexturePlan.Plan.Materials.Single().TextureBindings.Single().Exists);
    string textureOptionsMtl = Path.Combine(project, "Models", "texture-map-options.mtl");
    File.WriteAllText(textureOptionsMtl,
        "newmtl TextureOptions\nmap_Kd -s 2 2 1 -o 0.25 0.5 0 -clamp on -imfchan r ../Textures/tiny.ppm\n");
    MaterialConversionResult textureOptionsResult =
        new MtlMaterialConversionService().Inspect(textureOptionsMtl, project);
    MaterialTextureReference parsedTextureOptions =
        textureOptionsResult.MaterialDescriptions![0].Textures.Single();
    Check("MTL conversion preserves texture-map scale offset clamp and channel options",
        parsedTextureOptions.Exists &&
        parsedTextureOptions.MapOptions is not null &&
        parsedTextureOptions.MapOptions["-s"] == "2 2 1" &&
        parsedTextureOptions.MapOptions["-o"] == "0.25 0.5 0" &&
        parsedTextureOptions.MapOptions["-clamp"] == "on" &&
        parsedTextureOptions.MapOptions["-imfchan"] == "r");

    string alphaMetadataMtl = Path.Combine(project, "Models", "material-alpha-metadata.mtl");
    File.WriteAllText(alphaMetadataMtl,
        "newmtl MaskedFactor\nps_alpha_mode mask 0.42\n" +
        "newmtl BlendedFactor\nps_alpha_mode blend\n" +
        "newmtl DoubleSidedFactor\nps_double_sided on\n");
    MaterialConversionResult alphaMetadataConversion =
        new MtlMaterialConversionService().Inspect(alphaMetadataMtl, project);
    Check("MTL conversion reads Porting Studio alpha mode and cutoff for factor-only materials",
        alphaMetadataConversion.MaterialDescriptions is { Count: 3 } &&
        alphaMetadataConversion.MaterialDescriptions[0].PortingStudioAlphaMode == "mask" &&
        alphaMetadataConversion.MaterialDescriptions[0].PortingStudioAlphaCutoff == 0.42 &&
        alphaMetadataConversion.MaterialDescriptions[1].PortingStudioAlphaMode == "blend" &&
        alphaMetadataConversion.MaterialDescriptions[1].PortingStudioAlphaCutoff is null &&
        alphaMetadataConversion.MaterialDescriptions[2].DoubleSided);

    string malformedQuotedMaterialMtl = Path.Combine(project, "Models", "malformed-quoted-material.mtl");
    File.WriteAllText(malformedQuotedMaterialMtl,
        "newmtl BrokenQuote\nmap_Kd \"../Textures/tiny.ppm\n");
    MaterialConversionResult malformedQuotedMaterial = new MtlMaterialConversionService().Convert(
        malformedQuotedMaterialMtl, Path.Combine(temp, "MaterialExport", "malformed-quoted-material.json"), project);
    Check("MTL conversion rejects unterminated quoted values without creating texture dependencies",
        malformedQuotedMaterial.Materials == 1 &&
        malformedQuotedMaterial.TextureReferences == 0 &&
        malformedQuotedMaterial.Warnings.Any(w => w.Contains("unterminated quoted value", StringComparison.OrdinalIgnoreCase)));
    string duplicateMaterialMtl = Path.Combine(project, "Models", "duplicate-materials.mtl");
    File.WriteAllText(duplicateMaterialMtl,
        "newmtl DuplicateMaterial\nKd 1 0 0\n" +
        "newmtl duplicatematerial\nKd 0 1 0\n");
    string duplicateMaterialManifest = Path.Combine(temp, "MaterialExport", "duplicate-materials.json");
    MaterialConversionResult duplicateMaterialConversion = new MtlMaterialConversionService().Convert(
        duplicateMaterialMtl, duplicateMaterialManifest, project);
    Check("MTL conversion warns on duplicate names and deterministically keeps the later definition",
        duplicateMaterialConversion.Materials == 1 &&
        duplicateMaterialConversion.Warnings.Any(w => w.Contains("declared more than once", StringComparison.OrdinalIgnoreCase)) &&
        duplicateMaterialConversion.MaterialDescriptions![0].Name == "duplicatematerial" &&
        duplicateMaterialConversion.MaterialDescriptions[0].Diffuse is { Length: 3 } duplicateDiffuse &&
        duplicateDiffuse[0] == 0 && duplicateDiffuse[1] == 1 && duplicateDiffuse[2] == 0);
    Check("MTL conversion preserves optical density, transmission filter and sharpness", materialJson.Contains("\"OpticalDensity\": 1.45") && materialJson.Contains("\"TransmissionFilter\"") && materialJson.Contains("\"Sharpness\": 60"));
    Check("MTL conversion preserves PBR roughness and metallic values", materialJson.Contains("\"Roughness\": 0.35") && materialJson.Contains("\"Metallic\": 0.8"));
    Check("MTL conversion preserves texture dependency references", materialConversion.TextureReferences == 2 && materialJson.Contains("\"Property\": \"map_Pr\"") && materialJson.Contains("../Textures/tiny.ppm") && materialJson.Contains("\"Exists\": true"));
    string optionMtl = Path.Combine(project, "Models", "material-options.mtl");
    File.WriteAllText(optionMtl,
        "newmtl OptionMaterial\n" +
        "map_Kd -o 1 2 3 -s 1 1 1 \"../Textures/tiny # diffuse.ppm\"\n");
    string optionTexture = Path.Combine(project, "Textures", "tiny # diffuse.ppm");
    File.WriteAllText(optionTexture, "P3\n1 1\n255\n255 255 255\n");
    string optionManifest = Path.Combine(project, "material-options.json");
    MaterialConversionResult optionConversion = new MtlMaterialConversionService().Convert(optionMtl, optionManifest, project);
    string turbulenceMtl = Path.Combine(project, "Models", "material-turbulence.mtl");
    File.WriteAllText(turbulenceMtl,
        "newmtl TurbulenceMaterial\n" +
        "map_Kd -t 0.1 0.2 0.3 \"../Textures/tiny # diffuse.ppm\"\n");
    string turbulenceManifest = Path.Combine(project, "material-turbulence.json");
    MaterialConversionResult turbulenceConversion = new MtlMaterialConversionService().Convert(turbulenceMtl, turbulenceManifest, project);
    string incompleteTurbulenceMtl = Path.Combine(project, "Models", "material-incomplete-turbulence.mtl");
    File.WriteAllText(incompleteTurbulenceMtl,
        "newmtl IncompleteTurbulence\n" +
        "map_Kd -t NaN \"../Textures/tiny # diffuse.ppm\"\n");
    string incompleteTurbulenceManifest = Path.Combine(project, "material-incomplete-turbulence.json");
    MaterialConversionResult incompleteTurbulenceConversion = new MtlMaterialConversionService().Convert(
        incompleteTurbulenceMtl, incompleteTurbulenceManifest, project);
    Check("MTL texture parser rejects non-finite -t turbulence values rather than misreading the filename",
        incompleteTurbulenceConversion.TextureReferences == 0 &&
        incompleteTurbulenceConversion.Warnings.Any(w => w.Contains("empty texture reference", StringComparison.OrdinalIgnoreCase)));

    Check("MTL texture parsing consumes three-component -t turbulence options",
        turbulenceConversion.TextureReferences == 1 &&
        turbulenceConversion.MaterialDescriptions![0].Textures[0].RelativePath == "../Textures/tiny # diffuse.ppm" &&
        turbulenceConversion.MaterialDescriptions[0].Textures[0].Exists);

    string unsupportedMapOptionMtl = Path.Combine(project, "Models", "material-unsupported-map-option.mtl");
    File.WriteAllText(unsupportedMapOptionMtl,
        "newmtl UnsupportedMapOption\n" +
        "map_Kd -halo \"../Textures/tiny # diffuse.ppm\"\n");
    MaterialConversionResult unsupportedMapOption = new MtlMaterialConversionService().Convert(
        unsupportedMapOptionMtl, Path.Combine(project, "material-unsupported-map-option.json"), project);
    Check("MTL texture parser rejects unknown map switches instead of consuming the filename as an option argument",
        unsupportedMapOption.TextureReferences == 0 &&
        unsupportedMapOption.Warnings.Any(w => w.Contains("empty texture reference", StringComparison.OrdinalIgnoreCase)));

    Check("MTL texture options and quoted filenames with spaces or hash characters are preserved",
        optionConversion.TextureReferences == 1 &&
        optionConversion.MaterialDescriptions![0].Textures[0].RelativePath == "../Textures/tiny # diffuse.ppm" &&
        optionConversion.MaterialDescriptions[0].Textures[0].Exists);

    Check("MTL conversion exposes parsed material descriptions for downstream analysis",
        materialConversion.MaterialDescriptions?.Count == 1 &&
        materialConversion.MaterialDescriptions[0].Name == "Demo" &&
        materialConversion.MaterialDescriptions[0].Roughness == 0.35 &&
        materialConversion.MaterialDescriptions[0].Metallic == 0.8);

    string malformedVectorMtl = Path.Combine(project, "Models", "material-malformed-vector.mtl");
    File.WriteAllText(malformedVectorMtl,
        "newmtl MalformedVector\n" +
        "Ka 0.1 invalid 0.3\n" +
        "Kd 0.2 0.3 NaN\n" +
        "Ks 0.4 0.5\n" +
        "Ke 0.6 0.7 0.8\n");
    string malformedVectorManifest = Path.Combine(project, "material-malformed-vector.json");
    MaterialConversionResult malformedVectorConversion = new MtlMaterialConversionService().Convert(
        malformedVectorMtl, malformedVectorManifest, project);
    Check("MTL vector properties reject incomplete, non-numeric, and non-finite components instead of silently substituting zero",
        malformedVectorConversion.MaterialDescriptions![0].Ambient == null &&
        malformedVectorConversion.MaterialDescriptions[0].Diffuse == null &&
        malformedVectorConversion.MaterialDescriptions[0].Specular == null &&
        malformedVectorConversion.MaterialDescriptions[0].Emissive is { Length: 3 } &&
        malformedVectorConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("Ka (invalid value)") &&
        malformedVectorConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("Kd (invalid value)") &&
        malformedVectorConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("Ks (invalid value)"));

    string malformedScalarMtl = Path.Combine(project, "Models", "material-malformed-scalar.mtl");
    File.WriteAllText(malformedScalarMtl,
        "newmtl MalformedScalar\n" +
        "Ns NaN\n" +
        "Ni 0\n" +
        "sharpness invalid\n" +
        "d Infinity\n" +
        "Tr nope\n" +
        "illum 11\n" +
        "d -halo 1.5\n");
    MaterialConversionResult malformedScalarConversion = new MtlMaterialConversionService().Convert(
        malformedScalarMtl, Path.Combine(project, "material-malformed-scalar.json"), project);
    Check("MTL scalar properties reject non-finite, non-numeric, invalid optical density and out-of-range illumination values",
        malformedScalarConversion.MaterialDescriptions![0].UnsupportedProperties.Contains("Ns (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("Ni (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("sharpness (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("d (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("Tr (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("illum (invalid value)") &&
        malformedScalarConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("d -halo (invalid value)"));

    string haloMtl = Path.Combine(project, "Models", "material-halo.mtl");
    File.WriteAllText(haloMtl,
        "newmtl Halo\n" +
        "d -halo 0.35\n");
    MaterialConversionResult haloConversion = new MtlMaterialConversionService().Convert(
        haloMtl, Path.Combine(project, "material-halo.json"), project);
    MaterialShaderAnalysisReport haloAnalysis = new MaterialShaderFeatureAnalyzer().Analyze(
        haloConversion.MaterialDescriptions!);
    Check("MTL d -halo preserves its view-dependent dissolve factor and is identified as a shader feature",
        haloConversion.MaterialDescriptions![0].HaloDissolveFactor == 0.35 &&
        haloAnalysis.Features.Any(feature => feature.Feature == "View-dependent halo dissolve") &&
        haloAnalysis.MaterialsWithTransparency == 1 &&
        !haloConversion.MaterialDescriptions[0].UnsupportedProperties.Contains("d (invalid value)"));
    string outsideTexture = Path.Combine(temp, "outside-project.ppm");
    File.WriteAllText(outsideTexture, "outside");
    string escapingMtl = Path.Combine(project, "Models", "escaping.mtl");
    File.WriteAllText(escapingMtl, "newmtl Escape\nKd 1 1 1\nmap_Kd ../../outside-project.ppm\n");
    string escapingManifest = Path.Combine(temp, "MaterialExport", "escaping.material.json");
    MaterialConversionResult escapingConversion = new MtlMaterialConversionService().Convert(escapingMtl, escapingManifest, project);
    string escapingJson = File.ReadAllText(escapingManifest);
    Check("MTL conversion rejects texture references that escape the selected project root",
        escapingConversion.Warnings.Any(w => w.Contains("outside the selected project directory", StringComparison.OrdinalIgnoreCase)) &&
        escapingJson.Contains("\"Exists\": false") && !escapingJson.Contains(outsideTexture));
    bool materialOverwriteBlocked = false;
    try { new MtlMaterialConversionService().Convert(mtl, mtl); } catch (IOException) { materialOverwriteBlocked = true; }
    Check("Material conversion refuses to overwrite source MTL", materialOverwriteBlocked);

    string pbrCompatibilityRoot = Path.Combine(temp, "PbrCompatibility");
    string pbrModels = Path.Combine(pbrCompatibilityRoot, "Models");
    string pbrTextures = Path.Combine(pbrCompatibilityRoot, "Textures");
    Directory.CreateDirectory(pbrModels);
    Directory.CreateDirectory(pbrTextures);
    foreach (string textureName in new[] { "specular.ppm", "roughness.ppm", "metallic.ppm" })
        File.WriteAllText(Path.Combine(pbrTextures, textureName), "P3\n1 1\n255\n255 255 255\n");
    string pbrMtl = Path.Combine(pbrModels, "pbr.mtl");
    File.WriteAllText(pbrMtl,
        "newmtl PbrMaterial\nNi 1.45\nTf 1 1 1\nsharpness 60\nPr 0.35\nPm 0.8\n" +
        "map_Ns ../Textures/specular.ppm\nmap_Pr ../Textures/roughness.ppm\nmap_Pm ../Textures/metallic.ppm\n");
    string pbrObj = Path.Combine(pbrModels, "pbr.obj");
    File.WriteAllText(pbrObj,
        "mtllib pbr.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl PbrMaterial\nf 1 2 3\n");
    string pbrMaterialJson = Path.Combine(temp, "MaterialExport", "pbr.material.json");
    MaterialConversionResult pbrMaterialExport = new MtlMaterialConversionService().Convert(
        pbrMtl, pbrMaterialJson, pbrCompatibilityRoot);
    string pbrMaterialText = File.ReadAllText(pbrMaterialJson);
    ScanReport pbrScan = await new DirectoryAnalyzer().AnalyzeAsync(pbrCompatibilityRoot);
    CompatibilityReport pbrCompatibility = new CompatibilityAnalyzer().Analyze(
        pbrScan, CompatibilityProfile.BuiltIns[0]);
    Check("PBR material conversion and compatibility analysis recognize extended texture maps",
        pbrMaterialExport.TextureReferences == 3 &&
        pbrMaterialText.Contains("map_Ns") &&
        pbrCompatibility.MissingMaterialTextures == 0 &&
        !pbrCompatibility.Issues.Any(i => i.Category is "Unverified MTL property" or "Unverified MTL texture property"));

    string packageFolder = Path.Combine(temp, "PreparedPackage");
    Directory.CreateDirectory(packageFolder);
    File.WriteAllText(Path.Combine(packageFolder, "model.obj"), "v 0 0 0\n");
    File.WriteAllText(Path.Combine(packageFolder, "readme.txt"), "prepared fixture");
    string packageManifestPath = Path.Combine(packageFolder, "portingstudio-package-manifest.json");
    PreparedPackageManifest packageManifest = new PreparedPackageManifestService().Create(packageFolder, packageManifestPath, project, CompatibilityProfile.BuiltIns[0].Name);
    string packageManifestText = File.ReadAllText(packageManifestPath);
    Check("Prepared package manifest inventories files and SHA-256 hashes", packageManifest.FileCount == 2 && packageManifest.Files.All(f => f.Sha256.Length == 64) && packageManifestText.Contains("SHA-256") == false && packageManifestText.Contains("Sha256"));
    Check("Prepared package manifest explicitly disclaims executable compatibility", packageManifest.PackageStatus.Contains("NOT an Xbox 360 executable", StringComparison.Ordinal));
    PreparedPackageVerificationResult packageVerified = new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification accepts unchanged files and hashes",
        packageVerified.IsValid && packageVerified.VerifiedFileCount == 2 && packageVerified.Issues.Count == 0);
    using (var canceledManifestOperation = new CancellationTokenSource())
    {
        canceledManifestOperation.Cancel();
        bool createCancellationObserved = false;
        try
        {
            new PreparedPackageManifestService().Create(
                packageFolder, Path.Combine(packageFolder, "canceled-manifest.json"),
                project, CompatibilityProfile.BuiltIns[0].Name, canceledManifestOperation.Token);
        }
        catch (OperationCanceledException) { createCancellationObserved = true; }
        Check("Prepared package manifest creation honors cancellation before scanning files",
            createCancellationObserved &&
            !File.Exists(Path.Combine(packageFolder, "canceled-manifest.json")));

        bool verifyCancellationObserved = false;
        try
        {
            new PreparedPackageManifestService().Verify(
                packageFolder, packageManifestPath, canceledManifestOperation.Token);
        }
        catch (OperationCanceledException) { verifyCancellationObserved = true; }
        Check("Prepared package manifest verification honors cancellation before scanning files",
            verifyCancellationObserved);
    }
    string packageReadme = Path.Combine(packageFolder, "readme.txt");
    File.WriteAllText(packageReadme, "modified fixture");
    PreparedPackageVerificationResult tamperedPackage = new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification detects modified file content",
        !tamperedPackage.IsValid && tamperedPackage.Issues.Any(i => i.Contains("SHA-256 mismatch", StringComparison.Ordinal)));
    File.WriteAllText(packageReadme, "prepared fixture");
    File.WriteAllText(Path.Combine(packageFolder, "unexpected.bin"), "unlisted");
    PreparedPackageVerificationResult extraFilePackage = new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification detects unlisted files",
        !extraFilePackage.IsValid && extraFilePackage.Issues.Any(i => i.Contains("Unexpected package file", StringComparison.Ordinal)));
    File.Delete(Path.Combine(packageFolder, "unexpected.bin"));
    PreparedPackageManifest badExtensionManifest = packageManifest with
    {
        Files = packageManifest.Files.Select((entry, index) =>
            index == 0 ? entry with { Extension = ".wrong" } : entry).ToArray()
    };
    File.WriteAllText(packageManifestPath,
        System.Text.Json.JsonSerializer.Serialize(badExtensionManifest));
    PreparedPackageVerificationResult badExtensionPackage =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects incorrect file-extension metadata",
        !badExtensionPackage.IsValid &&
        badExtensionPackage.Issues.Any(i => i.Contains("extension metadata", StringComparison.OrdinalIgnoreCase)));
    PreparedPackageManifest duplicatePathManifest = packageManifest with
    {
        Files = [packageManifest.Files[0], packageManifest.Files[0]],
        FileCount = 2,
        TotalBytes = packageManifest.Files[0].SizeBytes * 2
    };
    File.WriteAllText(packageManifestPath,
        System.Text.Json.JsonSerializer.Serialize(duplicatePathManifest));
    PreparedPackageVerificationResult duplicatePathPackage =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects duplicate manifest paths",
        !duplicatePathPackage.IsValid &&
        duplicatePathPackage.Issues.Any(i => i.Contains("Duplicate or escaping manifest path", StringComparison.Ordinal)));

    PreparedPackageManifest malformedHashManifest = packageManifest with
    {
        Files = packageManifest.Files.Select((entry, index) =>
            index == 0 ? entry with { Sha256 = "not-a-sha256" } : entry).ToArray()
    };
    File.WriteAllText(packageManifestPath,
        System.Text.Json.JsonSerializer.Serialize(malformedHashManifest));
    PreparedPackageVerificationResult malformedHashPackage =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects malformed SHA-256 metadata",
        !malformedHashPackage.IsValid &&
        malformedHashPackage.Issues.Any(i => i.Contains("Invalid SHA-256 value", StringComparison.Ordinal)));

    string duplicatePreparedManifestText = packageManifestText.Replace(
        "\"Schema\": \"PortingStudio.PreparedAssetPackage.v1\"",
        "\"Schema\": \"PortingStudio.PreparedAssetPackage.v1\", \"schema\": \"PortingStudio.PreparedAssetPackage.v1\"",
        StringComparison.Ordinal);
    File.WriteAllText(packageManifestPath, duplicatePreparedManifestText);
    PreparedPackageVerificationResult duplicatePreparedManifest =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects case-variant duplicate JSON properties",
        !duplicatePreparedManifest.IsValid &&
        duplicatePreparedManifest.Issues.Any(i => i.Contains("duplicate property", StringComparison.OrdinalIgnoreCase)));
    string duplicateNestedPreparedManifestText = packageManifestText.Replace(
        "\"RelativePath\": \"model.obj\"",
        "\"RelativePath\": \"model.obj\", \"relativepath\": \"model.obj\"",
        StringComparison.Ordinal);
    File.WriteAllText(packageManifestPath, duplicateNestedPreparedManifestText);
    PreparedPackageVerificationResult duplicateNestedPreparedManifest =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects duplicate properties inside file records",
        !duplicateNestedPreparedManifest.IsValid &&
        duplicateNestedPreparedManifest.Issues.Any(i => i.Contains("duplicate property", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(packageManifestPath, packageManifestText);
    string unsafeManifestText = packageManifestText.Replace(
        "model.obj", "../escape.obj", StringComparison.Ordinal);
    File.WriteAllText(packageManifestPath, unsafeManifestText);
    PreparedPackageVerificationResult unsafePackageManifest = new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects path traversal entries",
        !unsafePackageManifest.IsValid && unsafePackageManifest.Issues.Any(i => i.Contains("Unsafe manifest path", StringComparison.Ordinal)));
    string alternateDataStreamManifestText = packageManifestText.Replace(
        "model.obj", "model.obj:untrusted-stream", StringComparison.Ordinal);
    File.WriteAllText(packageManifestPath, alternateDataStreamManifestText);
    PreparedPackageVerificationResult alternateDataStreamManifest =
        new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification rejects Windows alternate-data-stream manifest paths",
        !alternateDataStreamManifest.IsValid &&
        alternateDataStreamManifest.Issues.Any(i => i.Contains("Unsafe manifest path", StringComparison.Ordinal)));
    File.WriteAllText(packageManifestPath, "{");
    PreparedPackageVerificationResult malformedPackageManifest = new PreparedPackageManifestService().Verify(packageFolder, packageManifestPath);
    Check("Prepared package verification reports malformed manifest JSON",
        !malformedPackageManifest.IsValid && malformedPackageManifest.Issues.Any(i => i.Contains("Manifest could not be read", StringComparison.Ordinal)));
    File.WriteAllText(packageManifestPath, packageManifestText);
    bool packageOverwriteBlocked = false;
    try { new PreparedPackageManifestService().Create(packageFolder, packageManifestPath, project, CompatibilityProfile.BuiltIns[0].Name); } catch (IOException) { packageOverwriteBlocked = true; }
    Check("Package manifest refuses to overwrite an existing manifest", packageOverwriteBlocked);

    string psmbValidationRoot = Path.Combine(temp, "PSMBValidation");
    Directory.CreateDirectory(psmbValidationRoot);
    File.Copy(indexedMeshPath, Path.Combine(psmbValidationRoot, "valid-v2.psmb"));
    File.Copy(legacyV1MeshPath, Path.Combine(psmbValidationRoot, "valid-v1.psmb"));
    File.Copy(invalidNormalPath, Path.Combine(psmbValidationRoot, "invalid.psmb"));
    ScanReport psmbValidationScan = await new DirectoryAnalyzer().AnalyzeAsync(psmbValidationRoot);
    CompatibilityReport psmbValidationReport =
        new CompatibilityAnalyzer().Analyze(psmbValidationScan);
    Check("Compatibility analysis recognizes and validates PSMB intermediate meshes",
        psmbValidationReport.IntermediateMeshCount == 3 &&
        psmbValidationReport.ValidIntermediateMeshCount == 2 &&
        psmbValidationReport.Assets.Any(asset =>
            asset.Asset == "valid-v2.psmb" &&
            asset.StructuralStatus == "Valid" &&
            asset.AssetType == "PSMB intermediate mesh") &&
        psmbValidationReport.Assets.Any(asset =>
            asset.Asset == "valid-v1.psmb" &&
            asset.StructuralStatus == "Valid" &&
            asset.Notes.Any(note => note.Contains("Legacy PSMB v1", StringComparison.Ordinal))));
    Check("Compatibility analysis reports malformed PSMB intermediates as critical",
        psmbValidationReport.Assets.Any(asset =>
            asset.Asset == "invalid.psmb" &&
            asset.StructuralStatus == "Invalid") &&
        psmbValidationReport.Issues.Any(issue =>
            issue.Category == "Intermediate mesh validation failed" &&
            issue.Asset == "invalid.psmb" &&
            issue.Severity == "Critical"));


    string ttGameFixture = Path.Combine(temp, "TTGamesFixture");
    Directory.CreateDirectory(Path.Combine(ttGameFixture, "CHARS"));
    Directory.CreateDirectory(Path.Combine(ttGameFixture, "LEVELS"));
    File.WriteAllText(Path.Combine(ttGameFixture, "GAME.DAT"), "synthetic archive placeholder");
    File.WriteAllText(Path.Combine(ttGameFixture, "CHARS", "BATMAN.GHG"), "synthetic model placeholder");
    File.WriteAllText(Path.Combine(ttGameFixture, "LEVELS", "CITY.GSC"), "synthetic scene placeholder");
    File.WriteAllText(Path.Combine(ttGameFixture, "LEVELS", "WORLD.TSH"), "synthetic texture sheet placeholder");
    File.WriteAllText(Path.Combine(ttGameFixture, "LEVELS", "opaque.tex"), "unknown texture resource placeholder");
    TtGamesGameAnalysisReport ttReport = await new TtGamesGameAnalyzer().AnalyzeAsync(ttGameFixture);
    Check("TT Games scanner inventories DAT, GHG, GSC and TSH resource extensions",
        ttReport.FilesScanned == 5 && ttReport.RecognizedFileCount == 4 &&
        ttReport.RecognizedTypes.Select(item => item.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(new[] { ".DAT", ".GHG", ".GSC", ".TSH" }));
    Check("TT Games scanner previews DAT headers without claiming to parse the archive",
        ttReport.DatArchives.Count == 1 &&
        ttReport.DatArchives[0].RelativePath == "GAME.DAT" &&
        ttReport.DatArchives[0].HeaderHex == Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("synthetic archive placeholder")) &&
        ttReport.DatArchives[0].PrefixSha256 == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("synthetic archive placeholder"))) &&
        !ttReport.DatArchives[0].HasSameNameHdrCompanion &&
        ttReport.DatArchives[0].Assessment.Contains("not parsed", StringComparison.OrdinalIgnoreCase));
    Check("TT Games scanner retains unknown likely resource extensions for follow-up",
        ttReport.UnknownLikelyGameFiles.Count == 1 &&
        ttReport.UnknownLikelyGameFiles[0].EndsWith("opaque.tex", StringComparison.OrdinalIgnoreCase));
    Check("TT Games profile catalog distinguishes Batman 3 DX9/DX11 and DC Super-Villains TFA",
        TtGamesGameAnalyzer.KnownProfiles.Any(profile => profile.Id == "lb3-x360" && profile.EngineFamily == TtGamesEngineFamily.CinemaDx9) &&
        TtGamesGameAnalyzer.KnownProfiles.Any(profile => profile.Id == "lb3-ps4" && profile.EngineFamily == TtGamesEngineFamily.CinemaDx11) &&
        TtGamesGameAnalyzer.KnownProfiles.Any(profile => profile.Id == "ldcsv-ps4" && profile.EngineFamily == TtGamesEngineFamily.TfaDx11 && !profile.HasXbox360Release));
    TtGamesPortingAssessment lb3PortingAssessment = TtGamesGameAnalyzer.AssessPorting("lb3-ps4", "lb3-x360");
    Check("TT Games porting assessment flags the Batman 3 PS4 DX11 to Xbox 360 DX9 engine-family mismatch",
        lb3PortingAssessment.SameGame && !lb3PortingAssessment.SameEngineFamily &&
        lb3PortingAssessment.Warnings.Any(warning => warning.Contains("Engine-family mismatch", StringComparison.Ordinal)));
    bool unknownTtProfileRejected = false;
    try { TtGamesGameAnalyzer.AssessPorting("unknown-source", "lb3-x360"); }
    catch (ArgumentException) { unknownTtProfileRejected = true; }
    Check("TT Games porting assessment rejects unknown profile identifiers", unknownTtProfileRejected);
    Check("TT Games inventory summary clearly disclaims archive parsing and platform compatibility",
        TtGamesGameAnalyzer.BuildSummary(ttReport).Contains("does not parse/decrypt archives", StringComparison.Ordinal));

    byte[] cc4Header = new byte[60];
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(0, 4), 60);
    ".CC4"u8.CopyTo(cc4Header.AsSpan(4, 4));
    "0TAD"u8.CopyTo(cc4Header.AsSpan(8, 4));
    BinaryPrimitives.WriteInt32BigEndian(cc4Header.AsSpan(12, 4), -8);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(16, 4), 2);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(20, 4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(24, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(28, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(32, 4), 0);
    BinaryPrimitives.WriteInt32BigEndian(cc4Header.AsSpan(36, 4), -8);
    BinaryPrimitives.WriteUInt32BigEndian(cc4Header.AsSpan(40, 4), 1);
    string cc4HdrPath = Path.Combine(ttGameFixture, "GAME.hdr");
    byte[] hdrBytes = new byte[4 + cc4Header.Length];
    cc4Header.CopyTo(hdrBytes, 4);
    File.WriteAllBytes(cc4HdrPath, hdrBytes);
    TtGamesDatHeaderReport cc4Report = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), cc4HdrPath);
    Check("TT Games DAT inspector recognizes CC4/0TAD and validates 16-byte physical records",
        cc4Report.Format == "CC4/0TAD" && cc4Report.IsSeparateHeader &&
        cc4Report.FormatVersion == 2 && cc4Report.FileCount == 1 &&
        cc4Report.Assessment.Contains("1 physical records inspected", StringComparison.OrdinalIgnoreCase));

    byte[] overlappingCc4Header = new byte[76];
    cc4Header.AsSpan(0, 44).CopyTo(overlappingCc4Header);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(0, 4), (uint)overlappingCc4Header.Length);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(40, 4), 2);
    // Two in-bounds payload ranges [100,120) and [110,130) partially overlap.
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(44, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(48, 4), 20);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(52, 4), 20);
    overlappingCc4Header[56] = 0;
    overlappingCc4Header[59] = 100;
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(60, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(64, 4), 20);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingCc4Header.AsSpan(68, 4), 20);
    overlappingCc4Header[72] = 0;
    overlappingCc4Header[75] = 110;
    string overlappingDatPath = Path.Combine(ttGameFixture, "OVERLAPPING.DAT");
    string overlappingHdrPath = Path.Combine(ttGameFixture, "OVERLAPPING.HDR");
    File.WriteAllBytes(overlappingDatPath, new byte[256]);
    byte[] overlappingHdrBytes = new byte[4 + overlappingCc4Header.Length];
    overlappingCc4Header.CopyTo(overlappingHdrBytes, 4);
    File.WriteAllBytes(overlappingHdrPath, overlappingHdrBytes);
    TtGamesDatHeaderReport overlappingCc4Report = new TtGamesDatHeaderInspector().Inspect(
        overlappingDatPath, overlappingHdrPath);
    Check("TT Games DAT inspector flags partial overlaps between valid CC4 payload ranges",
        overlappingCc4Report.Warnings.Any(warning =>
            warning.Contains("1 valid payload ranges overlap", StringComparison.OrdinalIgnoreCase) &&
            warning.Contains("1 partial overlaps", StringComparison.OrdinalIgnoreCase)));
    string cc4AnalysisFixture = Path.Combine(ttGameFixture, "CC4-ANALYSIS");
    Directory.CreateDirectory(cc4AnalysisFixture);
    File.WriteAllBytes(Path.Combine(cc4AnalysisFixture, "GAME.DAT"), new byte[256]);
    File.WriteAllBytes(Path.Combine(cc4AnalysisFixture, "GAME.HDR"), overlappingHdrBytes);
    TtGamesGameAnalysisReport cc4AnalysisReport = await new TtGamesGameAnalyzer().AnalyzeAsync(cc4AnalysisFixture);
    Check("TT Games game analysis carries bounded CC4 physical records into its DAT archive report",
        cc4AnalysisReport.DatArchives is [{ PhysicalRecords.Count: 2, PhysicalRecordsOmitted: 0 }] &&
        cc4AnalysisReport.DatArchives[0].PhysicalRecords![0].PayloadOffset == 100 &&
        cc4AnalysisReport.DatArchives[0].PhysicalRecords![1].PayloadOffset == 110);
    string cc4AnalysisSummary = TtGamesGameAnalyzer.BuildSummary(cc4AnalysisReport);
    Check("TT Games analysis summary previews CC4 physical records and clearly labels stored versus unpacked sizes",
        cc4AnalysisSummary.Contains("CC4 physical record metadata: 2 retained", StringComparison.Ordinal) &&
        cc4AnalysisSummary.Contains("DAT offset 0x64", StringComparison.Ordinal) &&
        cc4AnalysisSummary.Contains("stored 20 B, unpacked 20 B", StringComparison.Ordinal));
    Check("TT Games CC4 inspector exposes bounded physical record metadata without reading payloads",
        overlappingCc4Report.PhysicalRecords is { Count: 2 } physicalRecords &&
        overlappingCc4Report.PhysicalRecordsOmitted == 0 &&
        physicalRecords[0].Index == 0 && physicalRecords[0].PayloadOffset == 100 &&
        physicalRecords[0].StoredSize == 20 && physicalRecords[0].UnpackedSize == 20 &&
        !physicalRecords[0].IsCompressed && physicalRecords[0].IsWithinDatBounds &&
        physicalRecords[1].Index == 1 && physicalRecords[1].PayloadOffset == 110 &&
        physicalRecords[1].IsWithinDatBounds);

    byte[] aliasedCc4Header = new byte[92];
    overlappingCc4Header.AsSpan(0, 44).CopyTo(aliasedCc4Header);
    BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(0, 4), (uint)aliasedCc4Header.Length);
    BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(40, 4), 3);
    // A containing range precedes two identical nested ranges. The analyzer
    // must still recognize the latter pair as an exact alias.
    BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(44, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(48, 4), 70);
    BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(52, 4), 70);
    aliasedCc4Header[59] = 90;
    for (int record = 1; record <= 2; record++)
    {
        int offset = 44 + record * 16;
        BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(offset + 4, 4), 20);
        BinaryPrimitives.WriteUInt32BigEndian(aliasedCc4Header.AsSpan(offset + 8, 4), 20);
        aliasedCc4Header[offset + 15] = 100;
    }
    string aliasedDatPath = Path.Combine(ttGameFixture, "ALIASED.DAT");
    string aliasedHdrPath = Path.Combine(ttGameFixture, "ALIASED.HDR");
    File.WriteAllBytes(aliasedDatPath, new byte[256]);
    byte[] aliasedHdrBytes = new byte[4 + aliasedCc4Header.Length];
    aliasedCc4Header.CopyTo(aliasedHdrBytes, 4);
    File.WriteAllBytes(aliasedHdrPath, aliasedHdrBytes);
    TtGamesDatHeaderReport aliasedCc4Report = new TtGamesDatHeaderInspector().Inspect(
        aliasedDatPath, aliasedHdrPath);
    Check("TT Games DAT inspector distinguishes exact aliases nested inside a larger payload range",
        aliasedCc4Report.Warnings.Any(warning =>
            warning.Contains("2 valid payload ranges overlap", StringComparison.OrdinalIgnoreCase) &&
            warning.Contains("1 exact aliases", StringComparison.OrdinalIgnoreCase) &&
            warning.Contains("1 partial overlaps", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllBytes(Path.Combine(ttGameFixture, "PATH-GUARD.SFO"), new byte[20]);
    File.WriteAllBytes(Path.Combine(ttGameFixture, "PATH-GUARD.PKG"), new byte[0x5A0]);
    bool datParentSymlinkSupported = false;
    bool datParentSymlinkRejected = false;
    bool sfoParentSymlinkRejected = false;
    bool pkgParentSymlinkRejected = false;
    bool materialOutputSymlinkRejected = false;
    bool packageProjectSymlinkRejected = false;
    bool packageOutputParentSymlinkRejected = false;
    bool objPreparationProjectSymlinkRejected = false;
    bool objPreparationOutputSymlinkRejected = false;
    bool meshRepairSourceSymlinkRejected = false;
    bool meshRepairOutputSymlinkRejected = false;
    string datParentSymlink = Path.Combine(temp, "tt-game-parent-link");
    try
    {
        Directory.CreateSymbolicLink(datParentSymlink, ttGameFixture);
        datParentSymlinkSupported = true;
        try
        {
            _ = new TtGamesDatHeaderInspector().Inspect(Path.Combine(datParentSymlink, "GAME.DAT"));
        }
        catch (InvalidDataException ex)
        {
            datParentSymlinkRejected = ex.Message.Contains("parent directories", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            _ = new Ps4SfoInspector().Inspect(Path.Combine(datParentSymlink, "PATH-GUARD.SFO"));
        }
        catch (InvalidDataException ex)
        {
            sfoParentSymlinkRejected = ex.Message.Contains("parent directories", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            _ = new Ps4PkgHeaderInspector().Inspect(Path.Combine(datParentSymlink, "PATH-GUARD.PKG"));
        }
        catch (InvalidDataException ex)
        {
            pkgParentSymlinkRejected = ex.Message.Contains("parent directories", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            _ = new MtlMaterialConversionService().Convert(
                mtl, Path.Combine(datParentSymlink, "material-output.json"), project);
        }
        catch (InvalidDataException ex)
        {
            materialOutputSymlinkRejected = ex.Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            await new PreparedAssetPackageBuilder().BuildAsync(
                [obj], datParentSymlink, Path.Combine(temp, "PackageFromLinkedProject"));
        }
        catch (InvalidDataException)
        {
            packageProjectSymlinkRejected = true;
        }
        try
        {
            await new PreparedAssetPackageBuilder().BuildAsync(
                [obj], project, Path.Combine(datParentSymlink, "PackageThroughLinkedParent"));
        }
        catch (InvalidDataException)
        {
            packageOutputParentSymlinkRejected = true;
        }
        string linkedProjectRoot = Path.Combine(temp, "project-parent-link");
        Directory.CreateSymbolicLink(linkedProjectRoot, project);
        try
        {
            await new ObjPreparationService().PrepareAsync(
                Path.Combine(linkedProjectRoot, "Models", "tiny.obj"),
                linkedProjectRoot,
                Path.Combine(temp, "ObjFromLinkedProject"));
        }
        catch (InvalidDataException)
        {
            objPreparationProjectSymlinkRejected = true;
        }
        try
        {
            await new ObjPreparationService().PrepareAsync(
                obj, project, Path.Combine(datParentSymlink, "ObjPreparationOutput"));
        }
        catch (InvalidDataException)
        {
            objPreparationOutputSymlinkRejected = true;
        }
        try
        {
            _ = new MeshRepairOptimizationService().Repair(
                Path.Combine(linkedProjectRoot, "Models", "tiny.obj"),
                Path.Combine(temp, "RepairFromLinkedProject.obj"), new MeshRepairOptions());
        }
        catch (InvalidDataException)
        {
            meshRepairSourceSymlinkRejected = true;
        }
        try
        {
            _ = new MeshRepairOptimizationService().Repair(
                obj, Path.Combine(datParentSymlink, "MeshRepairOutput.obj"), new MeshRepairOptions());
        }
        catch (InvalidDataException)
        {
            meshRepairOutputSymlinkRejected = true;
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
    {
        // Some Windows environments do not grant the test process symlink creation privileges.
    }
    Check("DAT, SFO and PKG inspectors reject reparse-point parent directories when symlink creation is supported",
        !datParentSymlinkSupported ||
        (datParentSymlinkRejected && sfoParentSymlinkRejected && pkgParentSymlinkRejected &&
         materialOutputSymlinkRejected && packageProjectSymlinkRejected && packageOutputParentSymlinkRejected &&
         objPreparationProjectSymlinkRejected && objPreparationOutputSymlinkRejected &&
         meshRepairSourceSymlinkRejected && meshRepairOutputSymlinkRejected));

    byte[] badPayloadHdr = hdrBytes.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(badPayloadHdr.AsSpan(4 + 44, 4), 128);
    badPayloadHdr[4 + 44 + 12] = 1;
    string badPayloadHdrPath = Path.Combine(ttGameFixture, "BAD-PAYLOAD.hdr");
    File.WriteAllBytes(badPayloadHdrPath, badPayloadHdr);
    TtGamesDatHeaderReport badPayloadReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), badPayloadHdrPath);
    Check("TT Games CC4 record inspection flags out-of-range payloads and packed records",
        badPayloadReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        badPayloadReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] legacyPackedHdr = hdrBytes.ToArray();
    BinaryPrimitives.WriteInt32BigEndian(legacyPackedHdr.AsSpan(4 + 36, 4), -13);
    BinaryPrimitives.WriteUInt16BigEndian(legacyPackedHdr.AsSpan(4 + 44, 2), 1);
    BinaryPrimitives.WriteUInt32BigEndian(legacyPackedHdr.AsSpan(4 + 48, 4), 128);
    string legacyPackedPath = Path.Combine(ttGameFixture, "LEGACY-PACKED.hdr");
    File.WriteAllBytes(legacyPackedPath, legacyPackedHdr);
    TtGamesDatHeaderReport legacyPackedReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), legacyPackedPath);
    Check("TT Games CC4 <= -13 records use packed-short and 32-bit offset fields",
        legacyPackedReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        legacyPackedReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] wideOffsetHdr = hdrBytes.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(wideOffsetHdr.AsSpan(4, 4), 60);
    BinaryPrimitives.WriteInt32BigEndian(wideOffsetHdr.AsSpan(4 + 36, 4), -11);
    BinaryPrimitives.WriteUInt64BigEndian(wideOffsetHdr.AsSpan(4 + 44, 8), 0x0000000100000000UL);
    BinaryPrimitives.WriteUInt32BigEndian(wideOffsetHdr.AsSpan(4 + 52, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(wideOffsetHdr.AsSpan(4 + 56, 4), 0x80000010);
    string wideOffsetPath = Path.Combine(ttGameFixture, "WIDE-OFFSET.hdr");
    File.WriteAllBytes(wideOffsetPath, wideOffsetHdr);
    TtGamesDatHeaderReport wideOffsetReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), wideOffsetPath);
    Check("TT Games CC4 -11 records use 16-byte records, 64-bit byte offsets and packed-size flags",
        wideOffsetReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        wideOffsetReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));
    Check("TT Games CC4 -11 physical record exposes its 64-bit offset, sizes, compression flag and bounds result",
        wideOffsetReport.PhysicalRecords is { Count: 1 } wideRecords &&
        wideRecords[0].Index == 0 &&
        wideRecords[0].PayloadOffset == 0x0000000100000000UL &&
        wideRecords[0].StoredSize == 16 &&
        wideRecords[0].UnpackedSize == 16 &&
        wideRecords[0].IsCompressed &&
        !wideRecords[0].IsWithinDatBounds);
    const uint oversizedPhysicalRecordCount = 100_001;
    byte[] oversizedPhysicalRecordHeader = new byte[checked(4 + 44 + (int)oversizedPhysicalRecordCount * 16)];
    Array.Copy(hdrBytes, oversizedPhysicalRecordHeader, 4 + 44);
    BinaryPrimitives.WriteUInt32BigEndian(
        oversizedPhysicalRecordHeader.AsSpan(4, 4),
        (uint)(44 + oversizedPhysicalRecordCount * 16));
    BinaryPrimitives.WriteInt32BigEndian(oversizedPhysicalRecordHeader.AsSpan(4 + 36, 4), -11);
    BinaryPrimitives.WriteUInt32BigEndian(
        oversizedPhysicalRecordHeader.AsSpan(4 + 40, 4), oversizedPhysicalRecordCount);
    string oversizedPhysicalRecordPath = Path.Combine(ttGameFixture, "OVERSIZED-RECORD-TABLE.HDR");
    File.WriteAllBytes(oversizedPhysicalRecordPath, oversizedPhysicalRecordHeader);
    TtGamesDatHeaderReport oversizedPhysicalRecordReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), oversizedPhysicalRecordPath);
    Check("TT Games CC4 record reporting caps retained metadata and counts omitted records",
        oversizedPhysicalRecordReport.PhysicalRecords is { Count: 100_000 } retainedPhysicalRecords &&
        retainedPhysicalRecords[0].Index == 0 &&
        retainedPhysicalRecords[^1].Index == 99_999 &&
        oversizedPhysicalRecordReport.PhysicalRecordsOmitted == 1);

    byte[] maximumOffsetHdr = wideOffsetHdr.ToArray();
    BinaryPrimitives.WriteUInt64BigEndian(maximumOffsetHdr.AsSpan(4 + 44, 8), ulong.MaxValue);
    string maximumOffsetPath = Path.Combine(ttGameFixture, "MAXIMUM-OFFSET.hdr");
    File.WriteAllBytes(maximumOffsetPath, maximumOffsetHdr);
    TtGamesDatHeaderReport maximumOffsetReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), maximumOffsetPath);
    Check("TT Games CC4 inspector safely rejects maximum 64-bit payload offsets",
        maximumOffsetReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] compactHdr = new byte[4 + 56];
    Array.Copy(hdrBytes, compactHdr, 4 + 44);
    BinaryPrimitives.WriteUInt32BigEndian(compactHdr.AsSpan(4, 4), 56);
    BinaryPrimitives.WriteInt32BigEndian(compactHdr.AsSpan(4 + 36, 4), -10);
    BinaryPrimitives.WriteUInt32BigEndian(compactHdr.AsSpan(4 + 44, 4), 128);
    BinaryPrimitives.WriteUInt32BigEndian(compactHdr.AsSpan(4 + 48, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(compactHdr.AsSpan(4 + 52, 4), 0x80000010);
    string compactPath = Path.Combine(ttGameFixture, "COMPACT.hdr");
    File.WriteAllBytes(compactPath, compactHdr);
    TtGamesDatHeaderReport compactReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), compactPath);
    Check("TT Games CC4 -10 records use compact 12-byte offsets and packed-size flags",
        compactReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        compactReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    // Multi-record fixtures ensure the inspector advances by the selected physical
    // record stride rather than assuming every CC4 variant uses 16-byte records.
    byte[] wideTwoRecords = new byte[4 + 36 + 8 + 32];
    Array.Copy(hdrBytes, wideTwoRecords, 4 + 44);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(4, 4), 76);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(4 + 20, 4), 2);
    BinaryPrimitives.WriteInt32BigEndian(wideTwoRecords.AsSpan(4 + 36, 4), -11);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(4 + 40, 4), 2);
    BinaryPrimitives.WriteUInt64BigEndian(wideTwoRecords.AsSpan(4 + 44, 8), 0);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(4 + 52, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(4 + 56, 4), 16);
    int wideSecondRecord = 4 + 44 + 16;
    BinaryPrimitives.WriteUInt64BigEndian(wideTwoRecords.AsSpan(wideSecondRecord, 8), 0x0000000100000000UL);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(wideSecondRecord + 8, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(wideTwoRecords.AsSpan(wideSecondRecord + 12, 4), 0x80000010);
    string wideTwoPath = Path.Combine(ttGameFixture, "WIDE-TWO-RECORDS.hdr");
    File.WriteAllBytes(wideTwoPath, wideTwoRecords);
    TtGamesDatHeaderReport wideTwoReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), wideTwoPath);
    Check("TT Games CC4 -11 parser advances by the documented 16-byte record stride",
        wideTwoReport.Assessment.Contains("2 physical records inspected", StringComparison.OrdinalIgnoreCase) &&
        wideTwoReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        wideTwoReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] wideMinusTwelve = wideTwoRecords.ToArray();
    BinaryPrimitives.WriteInt32BigEndian(wideMinusTwelve.AsSpan(4 + 36, 4), -12);
    string wideMinusTwelvePath = Path.Combine(ttGameFixture, "WIDE-MINUS-TWELVE.hdr");
    File.WriteAllBytes(wideMinusTwelvePath, wideMinusTwelve);
    TtGamesDatHeaderReport wideMinusTwelveReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), wideMinusTwelvePath);
    Check("TT Games CC4 -12 parser uses the same 16-byte 64-bit-offset layout as -11",
        wideMinusTwelveReport.Assessment.Contains("2 physical records inspected", StringComparison.OrdinalIgnoreCase) &&
        wideMinusTwelveReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        wideMinusTwelveReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] compactTwoRecords = new byte[4 + 36 + 8 + 24];
    Array.Copy(hdrBytes, compactTwoRecords, 4 + 44);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4, 4), 68);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4 + 20, 4), 2);
    BinaryPrimitives.WriteInt32BigEndian(compactTwoRecords.AsSpan(4 + 36, 4), -10);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4 + 40, 4), 2);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4 + 44, 4), 0);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4 + 48, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(4 + 52, 4), 16);
    int compactSecondRecord = 4 + 44 + 12;
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(compactSecondRecord, 4), 128);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(compactSecondRecord + 4, 4), 16);
    BinaryPrimitives.WriteUInt32BigEndian(compactTwoRecords.AsSpan(compactSecondRecord + 8, 4), 0x80000010);
    string compactTwoPath = Path.Combine(ttGameFixture, "COMPACT-TWO-RECORDS.hdr");
    File.WriteAllBytes(compactTwoPath, compactTwoRecords);
    TtGamesDatHeaderReport compactTwoReport = new TtGamesDatHeaderInspector().Inspect(
        Path.Combine(ttGameFixture, "GAME.DAT"), compactTwoPath);
    Check("TT Games CC4 -10 parser advances by the full 12-byte record stride",
        compactTwoReport.Assessment.Contains("2 physical records inspected", StringComparison.OrdinalIgnoreCase) &&
        compactTwoReport.Assessment.Contains("1 appear compressed", StringComparison.OrdinalIgnoreCase) &&
        compactTwoReport.Warnings.Any(w => w.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));

    byte[] brokenHdr = hdrBytes.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(brokenHdr.AsSpan(4 + 20, 4), 0x7fffffff);
    string brokenHdrPath = Path.Combine(ttGameFixture, "BROKEN.hdr");
    File.WriteAllBytes(brokenHdrPath, brokenHdr);
    bool brokenCc4Rejected = false;
    try { new TtGamesDatHeaderInspector().Inspect(Path.Combine(ttGameFixture, "GAME.DAT"), brokenHdrPath); }
    catch (InvalidDataException) { brokenCc4Rejected = true; }
    Check("TT Games DAT inspector rejects oversized CC4 file-table counts", brokenCc4Rejected);

    byte[] embeddedDat = new byte[64 + cc4Header.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(embeddedDat.AsSpan(0, 4), 64);
    BinaryPrimitives.WriteUInt32LittleEndian(embeddedDat.AsSpan(4, 4), (uint)cc4Header.Length);
    cc4Header.CopyTo(embeddedDat, 64);
    string embeddedDatPath = Path.Combine(ttGameFixture, "EMBEDDED.DAT");
    File.WriteAllBytes(embeddedDatPath, embeddedDat);
    using (var cancelledDatInspection = new CancellationTokenSource())
    {
        cancelledDatInspection.Cancel();
        bool datCancellationObserved = false;
        try
        {
            _ = new TtGamesDatHeaderInspector().Inspect(
                embeddedDatPath, cancellationToken: cancelledDatInspection.Token);
        }
        catch (OperationCanceledException) { datCancellationObserved = true; }
        Check("TT Games DAT inspection observes cancellation before reading metadata",
            datCancellationObserved);
    }
    TtGamesDatHeaderReport embeddedReport = new TtGamesDatHeaderInspector().Inspect(embeddedDatPath);
    Check("TT Games DAT inspector locates bounded embedded metadata blocks",
        embeddedReport.Format == "CC4/0TAD" && !embeddedReport.IsSeparateHeader &&
        embeddedReport.HeaderOffset == 64);

    byte[] encodedPointerDat = new byte[512 + cc4Header.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(encodedPointerDat.AsSpan(0, 4), 0xfffffffe);
    BinaryPrimitives.WriteUInt32LittleEndian(encodedPointerDat.AsSpan(4, 4), (uint)cc4Header.Length);
    cc4Header.CopyTo(encodedPointerDat, 512);
    string encodedPointerPath = Path.Combine(ttGameFixture, "ENCODED-POINTER.DAT");
    File.WriteAllBytes(encodedPointerPath, encodedPointerDat);
    TtGamesDatHeaderReport encodedPointerReport = new TtGamesDatHeaderInspector().Inspect(encodedPointerPath);
    Check("TT Games DAT inspector decodes the high-bit embedded metadata offset encoding",
        encodedPointerReport.Format == "CC4/0TAD" && encodedPointerReport.HeaderOffset == 512);

    string largeEmbeddedDatPath = Path.Combine(ttGameFixture, "LARGE-EMBEDDED.DAT");
    using (var largeEmbeddedStream = new FileStream(largeEmbeddedDatPath, FileMode.CreateNew, FileAccess.ReadWrite))
    {
        largeEmbeddedStream.SetLength(128L * 1024 * 1024);
        byte[] pointer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(0, 4), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(4, 4), (uint)cc4Header.Length);
        largeEmbeddedStream.Position = 0;
        largeEmbeddedStream.Write(pointer);
        largeEmbeddedStream.Position = 64;
        largeEmbeddedStream.Write(cc4Header);
    }
    TtGamesDatHeaderReport largeEmbeddedReport = new TtGamesDatHeaderInspector().Inspect(largeEmbeddedDatPath);
    Check("TT Games DAT inspector reads a small embedded metadata region from a large archive without loading the full DAT",
        largeEmbeddedReport.Format == "CC4/0TAD" && largeEmbeddedReport.HeaderOffset == 64);

    string cmp2DatPath = Path.Combine(ttGameFixture, "CMP2-COMPRESSED.DAT");
    File.WriteAllBytes(cmp2DatPath, "CMP2CMP2CMP2CMP2"u8.ToArray());
    TtGamesDatHeaderReport cmp2Report = new TtGamesDatHeaderInspector().Inspect(cmp2DatPath);
    Check("TT Games DAT inspector identifies whole-archive CMP2 compression without treating it as an index", 
        cmp2Report.Format == "Unknown/unverified" && cmp2Report.Assessment.Contains("CMP2", StringComparison.Ordinal));

    foreach (string wrapperSignature in new[] { "DFLT", "RFPK", "LZ2K", "ZIPX", "OODL" })
    {
        string wrapperDatPath = Path.Combine(ttGameFixture, $"WRAPPER-{wrapperSignature}.DAT");
        byte[] wrapperPrefix = new byte[8];
        Encoding.ASCII.GetBytes(wrapperSignature).CopyTo(wrapperPrefix, 0);
        File.WriteAllBytes(wrapperDatPath, wrapperPrefix);
        TtGamesDatHeaderReport wrapperReport =
            new TtGamesDatHeaderInspector().Inspect(wrapperDatPath);
        Check($"TT Games DAT inspector classifies {wrapperSignature} as an unverified wrapper candidate",
            wrapperReport.Format == "Unknown/unverified" &&
            wrapperReport.Assessment.Contains(wrapperSignature, StringComparison.Ordinal) &&
            wrapperReport.Assessment.Contains("no decompression", StringComparison.OrdinalIgnoreCase));
    }

    string oversizedMetadataDatPath = Path.Combine(ttGameFixture, "OVERSIZED-METADATA.DAT");
    using (var oversizedMetadataStream = new FileStream(oversizedMetadataDatPath, FileMode.CreateNew, FileAccess.ReadWrite))
    {
        oversizedMetadataStream.SetLength(64L * 1024 * 1024 + 256);
        byte[] pointer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(0, 4), 128);
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(4, 4), 64 * 1024 * 1024 + 1);
        oversizedMetadataStream.Position = 0;
        oversizedMetadataStream.Write(pointer);
    }
    bool oversizedMetadataRejected = false;
    try { new TtGamesDatHeaderInspector().Inspect(oversizedMetadataDatPath); }
    catch (InvalidDataException) { oversizedMetadataRejected = true; }
    Check("TT Games DAT inspector rejects embedded metadata above 64 MiB before allocating its buffer", oversizedMetadataRejected);

    byte[] shortDeclaredRegion = embeddedDat.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(shortDeclaredRegion.AsSpan(4, 4), 36);
    string shortDeclaredPath = Path.Combine(ttGameFixture, "SHORT-REGION.DAT");
    File.WriteAllBytes(shortDeclaredPath, shortDeclaredRegion);
    bool shortRegionRejected = false;
    try { new TtGamesDatHeaderInspector().Inspect(shortDeclaredPath); }
    catch (InvalidDataException) { shortRegionRejected = true; }
    Check("TT Games DAT inspector never reads table bytes beyond the declared embedded metadata region",
        shortRegionRejected);

    string ddsFixture = Path.Combine(project, "Textures", "fixture-dxt1.dds");
    byte[] ddsBytes = new byte[128 + 24];
    "DDS "u8.CopyTo(ddsBytes);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(4, 4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(8, 4), 0x000A1007);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(12, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(16, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(28, 4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(76, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(80, 4), 4);
    "DXT1"u8.CopyTo(ddsBytes.AsSpan(84, 4));
    File.WriteAllBytes(ddsFixture, ddsBytes);
    DdsTextureInspectionReport ddsReport = new DdsTextureInspector().Inspect(ddsFixture);
    Check("DDS inspector identifies legacy DXT1 and estimates complete mip payload",
        ddsReport.Width == 4 && ddsReport.Height == 4 && ddsReport.MipCount == 3 &&
        ddsReport.PixelFormat == "BC1/DXT1" && ddsReport.IsBlockCompressed &&
        ddsReport.ResourceDimension == "Texture2D" &&
        ddsReport.EstimatedPayloadBytes == 24 && !ddsReport.HasDx10Header);
    Check("DDS inspector does not claim Xenos-native texture compatibility",
        ddsReport.CompatibilityAssessment.Contains("not validated", StringComparison.OrdinalIgnoreCase));

    byte[] ddsBc3Bytes = new byte[128 + 16];
    ddsBytes.AsSpan(0, 128).CopyTo(ddsBc3Bytes);
    "DXT5"u8.CopyTo(ddsBc3Bytes.AsSpan(84, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBc3Bytes.AsSpan(28, 4), 1);
    for (int i = 128; i < ddsBc3Bytes.Length; i++)
        ddsBc3Bytes[i] = (byte)(i * 7);
    string ddsBc3Path = Path.Combine(project, "Textures", "fixture-dxt5.dds");
    File.WriteAllBytes(ddsBc3Path, ddsBc3Bytes);
    DdsBc23TopMipBlocks ddsBc3Blocks = new DdsBc23TopMipBlockReader().Read(ddsBc3Path);
    Check("DDS BC3 top-mip reader preserves the original compressed 16-byte block",
        ddsBc3Blocks.SourcePixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase) &&
        ddsBc3Blocks.WidthInBlocks == 1 && ddsBc3Blocks.HeightInBlocks == 1 &&
        ddsBc3Blocks.LinearBlocks.SequenceEqual(ddsBc3Bytes.AsSpan(128).ToArray()));
    string ddsBc3PackagePath = Path.Combine(project, "Textures", "xenos-bc3-package");
    DdsXbox360TextureConversionResult ddsBc3Package =
        new DdsToXbox360TextureConversionService().ConvertTopMip(
            ddsBc3Path, ddsBc3PackagePath, 32, Xbox360TextureEndianMode.Swap8In32);
    byte[] ddsBc3RoundTrip = Xbox360TextureSurfaceConverter.ConvertTiled2D(
        File.ReadAllBytes(ddsBc3Package.TextureDataPath),
        new Xbox360Texture2DDescriptor(1, 1, 32, 16, Xbox360TextureEndianMode.Swap8In32));
    Check("DDS BC3 top mip converts into a hash-auditable Xenos tiled package and round-trips",
        ddsBc3Package.Manifest.OutputSha256 ==
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ddsBc3Package.TextureDataPath))) &&
        ddsBc3Package.Manifest.SourceSha256 == Convert.ToHexString(SHA256.HashData(ddsBc3Bytes)) &&
        ddsBc3RoundTrip.SequenceEqual(ddsBc3Bytes.AsSpan(128).ToArray()) &&
        File.Exists(ddsBc3Package.ManifestPath));
    DdsXbox360TextureVerificationReport ddsBc3Verified =
        new DdsXbox360TextureConversionVerifier().Verify(
            ddsBc3Package.ManifestPath, ddsBc3Path);
    Check("DDS-to-Xenos package verifier validates source identity and replays the conversion",
        ddsBc3Verified.IsValid && ddsBc3Verified.SourceVerified &&
        ddsBc3Verified.ConversionReplayed && ddsBc3Verified.Issues.Count == 0);
    Xbox360PreparedPackageReadinessReport ddsPackageReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(ddsBc3PackagePath);
    Check("Prepared-package readiness audit discovers and verifies DDS-to-Xenos surface packages",
        ddsPackageReadiness.Findings.Any(finding =>
            finding.Category == "DDS to Xenos surface package" &&
            finding.Status == "PASS"));
    string ddsBc3ManifestText = File.ReadAllText(ddsBc3Package.ManifestPath);
    File.WriteAllText(ddsBc3Package.ManifestPath, ddsBc3ManifestText.Replace(
        "\"endianMode\":", "\"removedEndianMode\":", StringComparison.Ordinal));
    DdsXbox360TextureVerificationReport missingDdsManifestProperty =
        new DdsXbox360TextureConversionVerifier().Verify(ddsBc3Package.ManifestPath);
    Check("DDS-to-Xenos package verifier rejects manifests missing required descriptor fields",
        !missingDdsManifestProperty.IsValid &&
        missingDdsManifestProperty.Issues.Any(i => i.Contains("endianMode", StringComparison.Ordinal)));
    File.WriteAllText(ddsBc3Package.ManifestPath, ddsBc3ManifestText);
    byte[] corruptedXenosTexture = File.ReadAllBytes(ddsBc3Package.TextureDataPath);
    corruptedXenosTexture[0] ^= 0x80;
    File.WriteAllBytes(ddsBc3Package.TextureDataPath, corruptedXenosTexture);
    DdsXbox360TextureVerificationReport corruptedDdsBc3 =
        new DdsXbox360TextureConversionVerifier().Verify(ddsBc3Package.ManifestPath);
    Check("DDS-to-Xenos package verifier rejects output data changed after package creation",
        !corruptedDdsBc3.IsValid &&
        corruptedDdsBc3.Issues.Any(i => i.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)));
    Xbox360PreparedPackageReadinessReport tamperedDdsReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(ddsBc3PackagePath);
    Check("Prepared-package readiness audit detects tampered DDS-to-Xenos surface payloads",
        tamperedDdsReadiness.Findings.Any(finding =>
            finding.Category == "DDS to Xenos surface package" &&
            finding.Status == "FAIL"));

    string vertexBatchRoot = Path.Combine(temp, "vertex-stream-batch-readiness");
    string vertexBatchModels = Path.Combine(vertexBatchRoot, "Models");
    Directory.CreateDirectory(vertexBatchModels);
    File.Copy(obj, Path.Combine(vertexBatchModels, "triangle.obj"));
    PreparedPackageMeshConversionResult vertexBatchMeshConversion =
        new PreparedPackageMeshConversionService().ConvertAsync(vertexBatchRoot).GetAwaiter().GetResult();
    PreparedPackageVertexStreamBatchResult vertexBatchConversion =
        new PreparedPackageVertexStreamBatchService().ConvertAsync(vertexBatchRoot).GetAwaiter().GetResult();
    PreparedPackageVertexStreamBatchVerificationResult vertexBatchVerification =
        new PreparedPackageVertexStreamBatchReportVerifier().Verify(vertexBatchRoot);
    Check("Prepared-package vertex-stream batch report reconciles source PSMB and verified output packages",
        vertexBatchMeshConversion.ModelsConverted == 1 &&
        vertexBatchConversion.ModelsConverted == 1 &&
        vertexBatchVerification.IsValid && vertexBatchVerification.PackagesVerified == 1 &&
        vertexBatchVerification.FilesVerified > 0);
    Xbox360PreparedPackageReadinessReport vertexBatchReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(vertexBatchRoot);
    Check("Prepared-package readiness audit verifies the vertex-stream batch reconciliation report",
        vertexBatchReadiness.Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" &&
            finding.Status == "PASS"));
    string vertexBatchSourcePath = Path.Combine(vertexBatchRoot, "Xbox360-Preparation",
        "IntermediateMeshes", "Models", "triangle.psmb");
    byte[] vertexBatchSourceBytes = File.ReadAllBytes(vertexBatchSourcePath);
    byte[] tamperedVertexBatchSourceBytes = (byte[])vertexBatchSourceBytes.Clone();
    tamperedVertexBatchSourceBytes[tamperedVertexBatchSourceBytes.Length / 2] ^= 0x01;
    File.WriteAllBytes(vertexBatchSourcePath, tamperedVertexBatchSourceBytes);
    PreparedPackageVertexStreamBatchVerificationResult changedVertexBatchSource =
        new PreparedPackageVertexStreamBatchReportVerifier().Verify(vertexBatchRoot);
    File.WriteAllBytes(vertexBatchSourcePath, vertexBatchSourceBytes);
    Check("Vertex-stream batch verifier rejects source PSMB changes after conversion",
        !changedVertexBatchSource.IsValid &&
        changedVertexBatchSource.Issues.Any(issue => issue.Contains("source PSMB identity/hash",
            StringComparison.OrdinalIgnoreCase)));
    string vertexBatchReportPath = Path.Combine(vertexBatchConversion.OutputRoot, "vertex-stream-batch-report.json");
    PreparedPackageVertexStreamBatchReport vertexBatchReport =
        System.Text.Json.JsonSerializer.Deserialize<PreparedPackageVertexStreamBatchReport>(
            File.ReadAllText(vertexBatchReportPath))!;
    File.WriteAllText(vertexBatchReportPath, System.Text.Json.JsonSerializer.Serialize(
        vertexBatchReport with { TotalVertices = checked(vertexBatchReport.TotalVertices + 1) },
        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageVertexStreamBatchVerificationResult tamperedVertexBatch =
        new PreparedPackageVertexStreamBatchReportVerifier().Verify(vertexBatchRoot);
    Xbox360PreparedPackageReadinessReport tamperedVertexBatchReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(vertexBatchRoot);
    Check("Vertex-stream batch verifier and aggregate readiness audit reject altered geometry totals",
        !tamperedVertexBatch.IsValid &&
        tamperedVertexBatchReadiness.Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" &&
            finding.Status == "FAIL"));
    string invalidGeometryPipelineRoot = Path.Combine(temp, "invalid-preflight-geometry-pipeline");
    string invalidGeometryModels = Path.Combine(invalidGeometryPipelineRoot, "Models");
    Directory.CreateDirectory(invalidGeometryModels);
    File.WriteAllText(Path.Combine(invalidGeometryModels, "broken.obj"),
        "mtllib missing-materials.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    bool invalidGeometryPreflightRejected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(invalidGeometryPipelineRoot);
    }
    catch (InvalidDataException ex)
    {
        invalidGeometryPreflightRejected =
            ex.Message.Contains("semantic preflight", StringComparison.OrdinalIgnoreCase);
    }
    Check("Unified geometry pipeline rejects missing source material libraries before publishing outputs",
        invalidGeometryPreflightRejected &&
        !Directory.Exists(Path.Combine(invalidGeometryPipelineRoot, "Xbox360-Preparation")));

    string missingTgaEndianRoot = Path.Combine(temp, "missing-tga-endian-pipeline");
    string missingTgaEndianModels = Path.Combine(missingTgaEndianRoot, "Models");
    string missingTgaEndianTextures = Path.Combine(missingTgaEndianRoot, "Textures");
    Directory.CreateDirectory(missingTgaEndianModels);
    Directory.CreateDirectory(missingTgaEndianTextures);
    File.Copy(obj, Path.Combine(missingTgaEndianModels, "triangle.obj"));
    File.Copy(Path.Combine(project, "Models", "tiny.mtl"),
        Path.Combine(missingTgaEndianModels, "tiny.mtl"));
    File.Copy(Path.Combine(project, "Textures", "tiny.ppm"),
        Path.Combine(missingTgaEndianTextures, "tiny.ppm"));
    byte[] missingEndianTga = new byte[30];
    missingEndianTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(missingEndianTga.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(missingEndianTga.AsSpan(14, 2), 2);
    missingEndianTga[16] = 24;
    missingEndianTga[17] = 0x20;
    File.WriteAllBytes(Path.Combine(missingTgaEndianTextures, "explicit-mode-required.tga"),
        missingEndianTga);
    bool missingTgaEndianRejected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(missingTgaEndianRoot);
    }
    catch (InvalidOperationException ex)
    {
        missingTgaEndianRejected =
            ex.Message.Contains("explicit Xenos endian mode", StringComparison.OrdinalIgnoreCase);
    }
    Check("Unified geometry pipeline requires TGA endian selection before publishing any stage",
        missingTgaEndianRejected &&
        !Directory.Exists(Path.Combine(missingTgaEndianRoot, "Xbox360-Preparation")));

    string geometryPipelineRoot = Path.Combine(temp, "prepared-geometry-pipeline");
    string geometryPipelineModels = Path.Combine(geometryPipelineRoot, "Models");
    Directory.CreateDirectory(geometryPipelineModels);
    File.Copy(obj, Path.Combine(geometryPipelineModels, "triangle.obj"));
    File.Copy(Path.Combine(project, "Models", "tiny.mtl"), Path.Combine(geometryPipelineModels, "tiny.mtl"));
    Directory.CreateDirectory(Path.Combine(geometryPipelineRoot, "Textures"));
    File.Copy(Path.Combine(project, "Textures", "tiny.ppm"), Path.Combine(geometryPipelineRoot, "Textures", "tiny.ppm"));
    File.Copy(ddsFixture, Path.Combine(geometryPipelineRoot, "Textures", "fixture-dxt1.dds"));
    byte[] unsupportedDdsBytes = (byte[])ddsBytes.Clone();
    "DXT2"u8.CopyTo(unsupportedDdsBytes.AsSpan(84, 4));
    File.WriteAllBytes(Path.Combine(geometryPipelineRoot, "Textures", "unsupported-dxt2.dds"),
        unsupportedDdsBytes);
    byte[] geometryPipelineTga = new byte[30];
    geometryPipelineTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(geometryPipelineTga.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(geometryPipelineTga.AsSpan(14, 2), 2);
    geometryPipelineTga[16] = 24;
    geometryPipelineTga[17] = 0x20;
    File.WriteAllBytes(Path.Combine(geometryPipelineRoot, "Textures", "fixture.tga"),
        geometryPipelineTga);
    PreparedPackageGeometryPipelineResult geometryPipeline =
        await new PreparedPackageGeometryPipelineService().ConvertAsync(
            geometryPipelineRoot, tgaEndianMode: Xbox360TextureEndianMode.None);
    Check("Unified prepared-package geometry pipeline converts OBJ through PSMB and verified vertex streams",
        geometryPipeline.MeshConversion.ModelsConverted == 1 &&
        geometryPipeline.VertexStreams.ModelsConverted == 1 &&
        geometryPipeline.MeshConversion.TotalVertices == geometryPipeline.VertexStreams.TotalVertices &&
        geometryPipeline.MeshConversion.TotalTriangles == geometryPipeline.VertexStreams.TotalTriangles &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "PASS") &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "PASS"));
    Check("Semantic validator distinguishes Xbox 360 shader bindings from skeletal material sidecars",
        geometryPipeline.Readiness.IsInternallyConsistent &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Semantic dependencies" && finding.Status == "PASS"));
    Check("Unified geometry pipeline generates and audits matching material shader packages",
        geometryPipeline.MaterialShaders.PackagesGenerated == 1 &&
        geometryPipeline.MaterialShaders.Items.Count == 1 &&
        geometryPipeline.MaterialShaders.Items[0].MatchedSubmeshes == 1 &&
        File.Exists(Path.Combine(geometryPipeline.MaterialShaders.OutputRoot, "material-shader-batch-report.json")) &&
        readinessHasMaterialPass(geometryPipeline.Readiness));
    PreparedPackageMaterialShaderBatchVerificationReport validMaterialShaderBatch =
        new PreparedPackageMaterialShaderBatchVerifier().Verify(geometryPipelineRoot);
    Check("Material-shader batch verifier reconciles source paths, package manifests and payload totals",
        validMaterialShaderBatch.IsValid &&
        validMaterialShaderBatch.PackagesVerified == 1 &&
        validMaterialShaderBatch.MaterialsVerified == geometryPipeline.MaterialShaders.Items[0].Materials &&
        validMaterialShaderBatch.ShaderFilesVerified == geometryPipeline.MaterialShaders.Items[0].ShaderFiles);
    string materialBatchMtlPath = Path.Combine(
        geometryPipelineRoot,
        geometryPipeline.MaterialShaders.Items[0].MaterialLibraryRelativePath.Replace('/', Path.DirectorySeparatorChar));
    byte[] originalMaterialBatchMtl = File.ReadAllBytes(materialBatchMtlPath);
    byte[] changedMaterialBatchMtl = (byte[])originalMaterialBatchMtl.Clone();
    changedMaterialBatchMtl[0] ^= 0x01;
    File.WriteAllBytes(materialBatchMtlPath, changedMaterialBatchMtl);
    PreparedPackageMaterialShaderBatchVerificationReport changedMaterialSource =
        new PreparedPackageMaterialShaderBatchVerifier().Verify(geometryPipelineRoot);
    File.WriteAllBytes(materialBatchMtlPath, originalMaterialBatchMtl);
    Check("Material-shader batch verifier detects source replacement after package generation",
        !changedMaterialSource.IsValid &&
        changedMaterialSource.Issues.Any(issue =>
            issue.Contains("source SHA-256 changed", StringComparison.OrdinalIgnoreCase)));
    string unexpectedMaterialPackage = Path.Combine(
        geometryPipeline.MaterialShaders.OutputRoot, "unexpected-package");
    Directory.CreateDirectory(unexpectedMaterialPackage);
    PreparedPackageMaterialShaderBatchVerificationReport changedMaterialInventory =
        new PreparedPackageMaterialShaderBatchVerifier().Verify(geometryPipelineRoot);
    Directory.Delete(unexpectedMaterialPackage);
    Check("Material-shader batch verifier rejects unexpected output directories",
        !changedMaterialInventory.IsValid &&
        changedMaterialInventory.Issues.Any(issue =>
            issue.Contains("unexpected package directories", StringComparison.OrdinalIgnoreCase)));
    Check("Unified geometry pipeline converts and audits explicit-endian TGA texture packages",
        geometryPipeline.TgaTextures.SourcesDiscovered == 1 &&
        geometryPipeline.TgaTextures.PackagesGenerated == 1 &&
        geometryPipeline.TgaTextures.UnsupportedSourcesSkipped == 0 &&
        geometryPipeline.TgaTextures.Items.Single().EndianMode == Xbox360TextureEndianMode.None &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "TGA texture batch reconciliation" && finding.Status == "PASS"));
    Check("Unified geometry pipeline converts and audits supported DDS mip-chain texture packages",
        geometryPipeline.Textures.SourcesDiscovered == 2 &&
        geometryPipeline.Textures.PackagesGenerated == 1 &&
        geometryPipeline.Textures.UnsupportedSourcesSkipped == 1 &&
        geometryPipeline.Textures.Skipped.Count == 1 &&
        geometryPipeline.Textures.Skipped[0].SourceRelativePath.EndsWith(
            "unsupported-dxt2.dds", StringComparison.OrdinalIgnoreCase) &&
        geometryPipeline.Textures.Items[0].MipLevels == 3 &&
        geometryPipeline.Textures.Items[0].Width == 4 &&
        File.Exists(Path.Combine(geometryPipeline.Textures.OutputRoot, "dds-texture-batch-report.json")) &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Tiled DDS mip package" && finding.Status == "PASS") &&
        geometryPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "DDS texture batch reconciliation" && finding.Status == "PASS"));
    PreparedPackageDdsTextureBatchVerificationReport validDdsBatch =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    Check("DDS batch verifier reconciles source hashes, mip packages and exact output inventory",
        validDdsBatch.IsValid && validDdsBatch.SourcesVerified == 2 &&
        validDdsBatch.PackagesVerified == 1 &&
        validDdsBatch.TiledPayloadBytesVerified == geometryPipeline.Textures.Items[0].TiledPayloadBytes);
    string addedDdsAfterBatch = Path.Combine(geometryPipelineRoot, "Textures", "added-after-batch.dds");
    File.Copy(ddsFixture, addedDdsAfterBatch);
    PreparedPackageDdsTextureBatchVerificationReport changedDdsInventory =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    File.Delete(addedDdsAfterBatch);
    Check("DDS batch verifier detects source files added after the batch report was generated",
        !changedDdsInventory.IsValid && changedDdsInventory.Issues.Any(issue =>
            issue.Contains("DDS source inventory changed", StringComparison.Ordinal)));
    string ddsPackageDirectory = Path.Combine(
        geometryPipelineRoot, geometryPipeline.Textures.Items[0].OutputRelativePath);
    string ddsResourcePackagePath = Path.Combine(
        ddsPackageDirectory, Xbox360DdsMipResourcePackageAssembler.PackageFileName);
    string ddsLayoutPath = Path.Combine(
        ddsPackageDirectory, Xbox360DdsMipResourcePackageAssembler.LayoutFileName);
    Xbox360TextureResourcePackageVerificationReport ddsResourceVerification =
        new Xbox360TextureResourcePackageVerifier().Verify(ddsLayoutPath, ddsResourcePackagePath);
    Check("DDS batch emits a contiguous hash-bound Xenos resource package and mip layout descriptor",
        File.Exists(ddsResourcePackagePath) && File.Exists(ddsLayoutPath) &&
        ddsResourceVerification.IsValid &&
        ddsResourceVerification.Layout?.Subresources.Count == geometryPipeline.Textures.Items[0].MipLevels);

    byte[] originalDdsResourceBytes = File.ReadAllBytes(ddsResourcePackagePath);
    byte[] tamperedDdsResourceBytes = (byte[])originalDdsResourceBytes.Clone();
    tamperedDdsResourceBytes[^1] ^= 0x41;
    File.WriteAllBytes(ddsResourcePackagePath, tamperedDdsResourceBytes);
    PreparedPackageDdsTextureBatchVerificationReport changedDdsResource =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    Check("DDS batch verifier rejects a replaced contiguous resource payload",
        !changedDdsResource.IsValid && changedDdsResource.Issues.Any(issue =>
            issue.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(ddsResourcePackagePath, originalDdsResourceBytes);

    Xbox360TextureResourceLayout originalDdsLayout =
        new Xbox360TextureResourceLayoutReader().Read(ddsLayoutPath);
    File.WriteAllBytes(ddsResourcePackagePath, tamperedDdsResourceBytes);
    File.Delete(ddsLayoutPath);
    _ = new Xbox360TextureResourceLayoutDescriptorWriter().WriteDescriptor(
        originalDdsLayout, ddsResourcePackagePath, ddsLayoutPath);
    PreparedPackageDdsTextureBatchVerificationReport rehashedDdsResource =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    Check("DDS mip verifier detects a tampered combined resource even when its sidecar hash is refreshed",
        !rehashedDdsResource.IsValid && rehashedDdsResource.Issues.Any(issue =>
            issue.Contains("assembled DDS resource mip", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(ddsResourcePackagePath, originalDdsResourceBytes);
    File.Delete(ddsLayoutPath);
    _ = new Xbox360TextureResourceLayoutDescriptorWriter().WriteDescriptor(
        originalDdsLayout, ddsResourcePackagePath, ddsLayoutPath);

    string skippedDdsSourcePath = Path.Combine(
        geometryPipelineRoot,
        geometryPipeline.Textures.Skipped[0].SourceRelativePath.Replace('/', Path.DirectorySeparatorChar));
    byte[] originalSkippedDds = File.ReadAllBytes(skippedDdsSourcePath);
    byte[] replacedSkippedDds = (byte[])originalSkippedDds.Clone();
    replacedSkippedDds[^1] ^= 0x22;
    File.WriteAllBytes(skippedDdsSourcePath, replacedSkippedDds);
    PreparedPackageDdsTextureBatchVerificationReport changedSkippedDds =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    Check("DDS batch verifier detects replacement of an unsupported/skipped source",
        !changedSkippedDds.IsValid && changedSkippedDds.Issues.Any(issue =>
            issue.Contains("Skipped DDS source SHA-256 changed", StringComparison.Ordinal)));
    File.WriteAllBytes(skippedDdsSourcePath, originalSkippedDds);
    string ddsBatchReportPath = Path.Combine(geometryPipeline.Textures.OutputRoot, "dds-texture-batch-report.json");
    string originalDdsBatchReport = File.ReadAllText(ddsBatchReportPath);
    var ddsBatchJsonOptions = new System.Text.Json.JsonSerializerOptions
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
    };
    PreparedPackageDdsTextureBatchReport parsedDdsBatchReport =
        System.Text.Json.JsonSerializer.Deserialize<PreparedPackageDdsTextureBatchReport>(
            originalDdsBatchReport, ddsBatchJsonOptions)!;
    File.WriteAllText(ddsBatchReportPath, System.Text.Json.JsonSerializer.Serialize(
        parsedDdsBatchReport with { PackagesGenerated = parsedDdsBatchReport.PackagesGenerated + 1 },
        ddsBatchJsonOptions));
    PreparedPackageDdsTextureBatchVerificationReport tamperedDdsBatch =
        new PreparedPackageDdsTextureBatchVerifier().Verify(geometryPipelineRoot);
    File.WriteAllText(ddsBatchReportPath, originalDdsBatchReport);
    Check("DDS batch verifier rejects altered package counts in its aggregate report",
        !tamperedDdsBatch.IsValid &&
        tamperedDdsBatch.Issues.Any(issue => issue.Contains("counts do not reconcile",
            StringComparison.OrdinalIgnoreCase)));
    bool readinessHasMaterialPass(Xbox360PreparedPackageReadinessReport report) =>
        report.Findings.Any(finding =>
            finding.Category == "Material and shader bindings" && finding.Status == "PASS");
    bool duplicateGeometryPipelineRejected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(geometryPipelineRoot);
    }
    catch (IOException) { duplicateGeometryPipelineRejected = true; }
    Check("Unified geometry pipeline refuses to overwrite an existing prepared-package conversion",
        duplicateGeometryPipelineRejected &&
        Directory.Exists(geometryPipeline.MeshConversion.OutputRoot) &&
        Directory.Exists(geometryPipeline.VertexStreams.OutputRoot) &&
        Directory.Exists(geometryPipeline.Textures.OutputRoot));
    string invalidAggregateAuditRoot = Path.Combine(temp, "invalid-aggregate-audit");
    string invalidAggregateModels = Path.Combine(invalidAggregateAuditRoot, "Models");
    string invalidAggregateTextures = Path.Combine(invalidAggregateAuditRoot, "Textures");
    Directory.CreateDirectory(invalidAggregateModels);
    Directory.CreateDirectory(invalidAggregateTextures);
    File.Copy(obj, Path.Combine(invalidAggregateModels, "triangle.obj"));
    File.Copy(Path.Combine(project, "Models", "tiny.mtl"),
        Path.Combine(invalidAggregateModels, "tiny.mtl"));
    File.Copy(Path.Combine(project, "Textures", "tiny.ppm"),
        Path.Combine(invalidAggregateTextures, "tiny.ppm"));
    string unrelatedLayoutDirectory = Path.Combine(invalidAggregateAuditRoot, "External");
    Directory.CreateDirectory(unrelatedLayoutDirectory);
    File.WriteAllText(Path.Combine(unrelatedLayoutDirectory, "texture.xenos2d.layout.json"),
        "{\"schemaVersion\":1}");
    bool aggregateAuditFailureRejected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(invalidAggregateAuditRoot);
    }
    catch (InvalidDataException ex)
    {
        aggregateAuditFailureRejected =
            ex.Message.Contains("aggregate package readiness audit", StringComparison.OrdinalIgnoreCase);
    }
    Check("Unified pipeline rejects aggregate readiness failures and rolls back only its generated stages",
        aggregateAuditFailureRejected &&
        File.Exists(Path.Combine(unrelatedLayoutDirectory, "texture.xenos2d.layout.json")) &&
        !Directory.Exists(Path.Combine(invalidAggregateAuditRoot, "Xbox360-Preparation", "IntermediateMeshes")) &&
        !Directory.Exists(Path.Combine(invalidAggregateAuditRoot, "Xbox360-Preparation", "VertexStreams")));

    string cancelledGeometryPipelineRoot = Path.Combine(temp, "cancelled-geometry-pipeline");
    Directory.CreateDirectory(cancelledGeometryPipelineRoot);
    using (var cancelledGeometryPipeline = new CancellationTokenSource())
    {
        cancelledGeometryPipeline.Cancel();
        bool cancellationObserved = false;
        try
        {
            await new PreparedPackageGeometryPipelineService().ConvertAsync(
                cancelledGeometryPipelineRoot, cancelledGeometryPipeline.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Unified geometry pipeline observes cancellation before creating output",
            cancellationObserved &&
            !Directory.Exists(Path.Combine(cancelledGeometryPipelineRoot, "Xbox360-Preparation")));
    }
    bool ddsBc1RejectedByXenosConverter = false;
    try
    {
        _ = new DdsToXbox360TextureConversionService().ConvertTopMip(
            ddsFixture, Path.Combine(project, "Textures", "xenos-bc1-rejected"),
            32, Xbox360TextureEndianMode.None);
    }
    catch (NotSupportedException) { ddsBc1RejectedByXenosConverter = true; }
    Check("DDS-to-Xenos BC2/BC3 converter rejects unsupported BC1 formats explicitly",
        ddsBc1RejectedByXenosConverter);

    BinaryPrimitives.WriteUInt16LittleEndian(ddsBytes.AsSpan(128), 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(ddsBytes.AsSpan(130), 0x07E0);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsBytes.AsSpan(132), 0);
    File.WriteAllBytes(ddsFixture, ddsBytes);
    DdsDecodedTexture decodedBc1 = new DdsBc1Decoder().DecodeTopMip(ddsFixture);
    Check("BC1 decoder expands a red RGB565 endpoint block to opaque RGBA pixels",
        decodedBc1.Width == 4 && decodedBc1.Height == 4 && decodedBc1.RgbaPixels.Length == 64 &&
        Enumerable.Range(0, 16).All(i => decodedBc1.RgbaPixels[i * 4] == 255 &&
            decodedBc1.RgbaPixels[i * 4 + 1] == 0 && decodedBc1.RgbaPixels[i * 4 + 2] == 0 &&
            decodedBc1.RgbaPixels[i * 4 + 3] == 255));

    string ddsMipOutputRoot = Path.Combine(project, "Generated");
    Directory.CreateDirectory(ddsMipOutputRoot);
    string nestedDdsMipPackagePath = Path.Combine(
        Path.GetDirectoryName(ddsFixture)!, "nested-xenos-mip-package");
    bool nestedOutputRejected = false;
    try
    {
        await new DdsXbox360MipPackageBuilder().BuildAsync(ddsFixture, nestedDdsMipPackagePath);
    }
    catch (InvalidOperationException) { nestedOutputRejected = true; }
    Check("DDS mip-chain builder refuses output inside the source asset directory",
        nestedOutputRejected && !Directory.Exists(nestedDdsMipPackagePath));

    string ddsBc1MipPackagePath = Path.Combine(ddsMipOutputRoot, "xenos-bc1-mip-package");
    DdsXbox360MipPackageBuildResult ddsBc1MipPackage =
        await new DdsXbox360MipPackageBuilder().BuildAsync(ddsFixture, ddsBc1MipPackagePath);
    Xbox360TiledDdsMipPackageManifest verifiedBc1MipPackage =
        Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc1MipPackagePath, originalSourcePath: ddsFixture);
    Check("DDS BC1 mip-chain builder creates and verifies an independently tiled Xenos mip package",
        ddsBc1MipPackage.Manifest.Format == "BC1" &&
        verifiedBc1MipPackage.Format == "BC1" &&
        verifiedBc1MipPackage.MipCount == 3 &&
        verifiedBc1MipPackage.SourceFileName == Path.GetFileName(ddsFixture) &&
        verifiedBc1MipPackage.SourceBytes == new FileInfo(ddsFixture).Length &&
        verifiedBc1MipPackage.SourceSha256 == ddsBc1MipPackage.SourceSha256 &&
        ddsBc1MipPackage.SourceSha256.Length == 64);

    Xbox360DdsMipResourcePackageAssemblyResult assembledBc1Resource =
        new Xbox360DdsMipResourcePackageAssembler().Assemble(ddsBc1MipPackagePath);
    Xbox360TextureResourceLayout assembledBc1Layout =
        new Xbox360TextureResourceLayoutReader().Read(assembledBc1Resource.LayoutPath);
    Xbox360TextureResourcePackageVerificationReport assembledBc1Verification =
        new Xbox360TextureResourcePackageVerifier().Verify(
            assembledBc1Resource.LayoutPath, assembledBc1Resource.PackagePath);
    Xbox360TextureResourceAddressAuditReport assembledBc1AddressAudit =
        new Xbox360TextureResourceAddressAuditor().Audit(assembledBc1Layout);
    Check("DDS BC1 mip packages assemble into one contiguous schema-v1 Xenos resource package",
        File.Exists(assembledBc1Resource.PackagePath) &&
        File.Exists(assembledBc1Resource.LayoutPath) &&
        assembledBc1Resource.PackageBytes == verifiedBc1MipPackage.TotalBytes &&
        new FileInfo(assembledBc1Resource.PackagePath).Length == verifiedBc1MipPackage.TotalBytes &&
        assembledBc1Resource.PackageSha256.Length == 64 &&
        assembledBc1Layout.Format == Xbox360TextureResourceFormat.BC1 &&
        assembledBc1Layout.MaximumMipLevel == verifiedBc1MipPackage.MipCount - 1 &&
        assembledBc1Layout.Subresources.Count == verifiedBc1MipPackage.MipCount);
    Check("Assembled DDS resource descriptor passes package verification and per-mip address assessment",
        assembledBc1Verification.IsValid &&
        assembledBc1AddressAudit.LayoutIsStructurallyValid &&
        assembledBc1AddressAudit.AllSubresourcesAssessable &&
        assembledBc1AddressAudit.Subresources.Count == verifiedBc1MipPackage.MipCount);
    bool duplicateDdsResourceAssemblyRejected = false;
    try { _ = new Xbox360DdsMipResourcePackageAssembler().Assemble(ddsBc1MipPackagePath); }
    catch (IOException) { duplicateDdsResourceAssemblyRejected = true; }
    Check("DDS resource assembler refuses to overwrite an existing combined package",
        duplicateDdsResourceAssemblyRejected);

    string bc1ManifestText = File.ReadAllText(
        Path.Combine(ddsBc1MipPackagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName));
    string duplicateBc1ManifestText = bc1ManifestText.Replace(
        "\"Format\": \"BC1\",",
        "\"Format\": \"BC1\", \"Format\": \"BC1\",",
        StringComparison.Ordinal);
    bool duplicateMipManifestRejected = false;
    if (duplicateBc1ManifestText != bc1ManifestText)
    {
        File.WriteAllText(
            Path.Combine(ddsBc1MipPackagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName),
            duplicateBc1ManifestText);
        try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc1MipPackagePath); }
        catch (InvalidDataException ex) when (ex.Message.Contains("duplicate JSON property", StringComparison.OrdinalIgnoreCase))
        {
            duplicateMipManifestRejected = true;
        }
        File.WriteAllText(
            Path.Combine(ddsBc1MipPackagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName),
            bc1ManifestText);
    }
    Check("DDS mip package verifier rejects duplicate JSON properties",
        duplicateMipManifestRejected);

    string bc1MipPayloadPath = Path.Combine(ddsBc1MipPackagePath, "mip-00.bin");
    byte[] originalBc1MipPayload = File.ReadAllBytes(bc1MipPayloadPath);
    byte[] corruptedBc1MipPayload = originalBc1MipPayload.ToArray();
    corruptedBc1MipPayload[0] ^= 0x01;
    File.WriteAllBytes(bc1MipPayloadPath, corruptedBc1MipPayload);
    bool mipPayloadTamperingRejected = false;
    try { _ = Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc1MipPackagePath); }
    catch (InvalidDataException ex) when (ex.Message.Contains("SHA-256", StringComparison.OrdinalIgnoreCase))
    {
        mipPayloadTamperingRejected = true;
    }
    File.WriteAllBytes(bc1MipPayloadPath, originalBc1MipPayload);
    Check("DDS mip package verifier detects payload tampering by SHA-256",
        mipPayloadTamperingRejected);

    byte[] originalBc1Source = File.ReadAllBytes(ddsFixture);
    byte[] changedBc1Source = originalBc1Source.ToArray();
    changedBc1Source[^1] ^= 0x40;
    File.WriteAllBytes(ddsFixture, changedBc1Source);
    bool changedSourceRejected = false;
    try
    {
        _ = Xbox360TiledDdsMipPackageVerifier.Verify(
            ddsBc1MipPackagePath, originalSourcePath: ddsFixture);
    }
    catch (InvalidDataException ex) when (
        ex.Message.Contains("source", StringComparison.OrdinalIgnoreCase) &&
        ex.Message.Contains("SHA-256", StringComparison.OrdinalIgnoreCase))
    {
        changedSourceRejected = true;
    }
    File.WriteAllBytes(ddsFixture, originalBc1Source);
    Check("DDS mip package verifier detects when the original source file changes",
        changedSourceRejected);

    string ddsBc3MipPackagePath = Path.Combine(ddsMipOutputRoot, "xenos-bc3-mip-package");
    DdsXbox360MipPackageBuildResult ddsBc3MipPackage =
        await new DdsXbox360MipPackageBuilder().BuildAsync(ddsBc3Path, ddsBc3MipPackagePath);
    Xbox360TiledDdsMipPackageManifest verifiedBc3MipPackage =
        Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc3MipPackagePath, originalSourcePath: ddsBc3Path);
    Check("DDS BC3 mip-chain builder packages every declared mip and verifies all payload hashes",
        ddsBc3MipPackage.Manifest.Format == "BC3" &&
        verifiedBc3MipPackage.Format == "BC3" &&
        verifiedBc3MipPackage.MipCount == 1 &&
        verifiedBc3MipPackage.Mips[0].SizeBytes > 0);

    byte[] ddsBc2Bytes = ddsBc3Bytes.ToArray();
    "DXT3"u8.CopyTo(ddsBc2Bytes.AsSpan(84, 4));
    string ddsBc2Path = Path.Combine(project, "Textures", "fixture-dxt3.dds");
    File.WriteAllBytes(ddsBc2Path, ddsBc2Bytes);
    string ddsBc2MipPackagePath = Path.Combine(ddsMipOutputRoot, "xenos-bc2-mip-package");
    DdsXbox360MipPackageBuildResult ddsBc2MipPackage =
        await new DdsXbox360MipPackageBuilder().BuildAsync(ddsBc2Path, ddsBc2MipPackagePath);
    Xbox360TiledDdsMipPackageManifest verifiedBc2MipPackage =
        Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc2MipPackagePath, originalSourcePath: ddsBc2Path);
    Check("DDS BC2 DXT3 mip-chain builder creates and source-verifies an independently tiled package",
        ddsBc2MipPackage.Manifest.Format == "BC2" &&
        verifiedBc2MipPackage.Format == "BC2" &&
        verifiedBc2MipPackage.MipCount == 1);

    byte[] ddsBc5Bytes = ddsBc3Bytes.ToArray();
    "ATI2"u8.CopyTo(ddsBc5Bytes.AsSpan(84, 4));
    string ddsBc5Path = Path.Combine(project, "Textures", "fixture-ati2.dds");
    File.WriteAllBytes(ddsBc5Path, ddsBc5Bytes);
    string ddsBc5MipPackagePath = Path.Combine(ddsMipOutputRoot, "xenos-bc5-mip-package");
    DdsXbox360MipPackageBuildResult ddsBc5MipPackage =
        await new DdsXbox360MipPackageBuilder().BuildAsync(ddsBc5Path, ddsBc5MipPackagePath);
    Xbox360TiledDdsMipPackageManifest verifiedBc5MipPackage =
        Xbox360TiledDdsMipPackageVerifier.Verify(ddsBc5MipPackagePath, originalSourcePath: ddsBc5Path);
    Check("DDS BC5 ATI2 mip-chain builder creates and verifies an independently tiled package",
        ddsBc5MipPackage.Manifest.Format == "BC5" &&
        verifiedBc5MipPackage.Format == "BC5" &&
        verifiedBc5MipPackage.MipCount == 1 &&
        verifiedBc5MipPackage.SourceSha256 == ddsBc5MipPackage.SourceSha256);

    using (var canceledDdsMipPackage = new CancellationTokenSource())
    {
        canceledDdsMipPackage.Cancel();
        bool ddsMipPackageCancellationObserved = false;
        try
        {
            await new DdsXbox360MipPackageBuilder().BuildAsync(
                ddsFixture, Path.Combine(project, "Textures", "cancelled-dds-mip-package"),
                canceledDdsMipPackage.Token);
        }
        catch (OperationCanceledException) { ddsMipPackageCancellationObserved = true; }
        Check("DDS mip-chain package builder observes cancellation before source access",
            ddsMipPackageCancellationObserved &&
            !Directory.Exists(Path.Combine(project, "Textures", "cancelled-dds-mip-package")));
    }

    using (var canceledDdsDecode = new CancellationTokenSource())
    {
        canceledDdsDecode.Cancel();
        bool bc1CancellationObserved = false;
        bool bc23CancellationObserved = false;
        bool bc45CancellationObserved = false;
        try { _ = new DdsBc1Decoder().DecodeTopMip(ddsFixture, canceledDdsDecode.Token); }
        catch (OperationCanceledException) { bc1CancellationObserved = true; }
        try { _ = new DdsBc23Decoder().DecodeTopMip(ddsFixture, canceledDdsDecode.Token); }
        catch (OperationCanceledException) { bc23CancellationObserved = true; }
        try { _ = new DdsBc45Decoder().DecodeTopMip(ddsFixture, canceledDdsDecode.Token); }
        catch (OperationCanceledException) { bc45CancellationObserved = true; }
        Check("BC1/BC2/BC3/BC4/BC5 DDS decoders honor cancellation before file inspection",
            bc1CancellationObserved && bc23CancellationObserved && bc45CancellationObserved);
    }

    byte[] transparentBc1 = ddsBytes.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(transparentBc1.AsSpan(128), 0x0000);
    BinaryPrimitives.WriteUInt16LittleEndian(transparentBc1.AsSpan(130), 0xFFFF);
    BinaryPrimitives.WriteUInt32LittleEndian(transparentBc1.AsSpan(132), uint.MaxValue);
    string transparentBc1Path = Path.Combine(project, "Textures", "transparent-bc1.dds");
    File.WriteAllBytes(transparentBc1Path, transparentBc1);
    DdsDecodedTexture decodedTransparentBc1 = new DdsBc1Decoder().DecodeTopMip(transparentBc1Path);
    Check("BC1 decoder preserves the transparent fourth color in three-color mode",
        Enumerable.Range(0, 16).All(i => decodedTransparentBc1.RgbaPixels[i * 4 + 3] == 0));

    byte[] edgeBc1 = new byte[128 + 16];
    ddsBytes.AsSpan(0, 128).CopyTo(edgeBc1);
    BinaryPrimitives.WriteUInt32LittleEndian(edgeBc1.AsSpan(12), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(edgeBc1.AsSpan(16), 5);
    BinaryPrimitives.WriteUInt32LittleEndian(edgeBc1.AsSpan(28), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(edgeBc1.AsSpan(128), 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(edgeBc1.AsSpan(130), 0x07E0);
    BinaryPrimitives.WriteUInt16LittleEndian(edgeBc1.AsSpan(136), 0x07E0);
    BinaryPrimitives.WriteUInt16LittleEndian(edgeBc1.AsSpan(138), 0x001F);
    string edgeBc1Path = Path.Combine(project, "Textures", "edge-bc1.dds");
    File.WriteAllBytes(edgeBc1Path, edgeBc1);
    DdsDecodedTexture decodedEdgeBc1 = new DdsBc1Decoder().DecodeTopMip(edgeBc1Path);
    Check("BC1 decoder clips partial 4x4 blocks at non-multiple-of-four texture edges",
        decodedEdgeBc1.Width == 5 && decodedEdgeBc1.Height == 3 && decodedEdgeBc1.RgbaPixels.Length == 60 &&
        decodedEdgeBc1.RgbaPixels[0] == 255 && decodedEdgeBc1.RgbaPixels[1] == 0 &&
        decodedEdgeBc1.RgbaPixels[2] == 0 && decodedEdgeBc1.RgbaPixels[16] == 0 &&
        decodedEdgeBc1.RgbaPixels[17] == 255 && decodedEdgeBc1.RgbaPixels[18] == 0);

    byte[] bc2Dds = new byte[128 + 16];
    ddsBytes.AsSpan(0, 128).CopyTo(bc2Dds);
    "DXT3"u8.CopyTo(bc2Dds.AsSpan(84, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(bc2Dds.AsSpan(28), 1);
    for (int i = 0; i < 8; i++) bc2Dds[128 + i] = 0xFF;
    BinaryPrimitives.WriteUInt16LittleEndian(bc2Dds.AsSpan(136), 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(bc2Dds.AsSpan(138), 0x07E0);
    string bc2Path = Path.Combine(project, "Textures", "fixture-bc2.dds");
    File.WriteAllBytes(bc2Path, bc2Dds);
    DdsBc23DecodedTexture decodedBc2 = new DdsBc23Decoder().DecodeTopMip(bc2Path);
    Check("BC2 decoder expands explicit four-bit alpha and RGB565 color endpoints",
        decodedBc2.SourceFormat == "BC2/DXT3" && decodedBc2.RgbaPixels.Length == 64 &&
        decodedBc2.RgbaPixels[0] == 255 && decodedBc2.RgbaPixels[1] == 0 &&
        decodedBc2.RgbaPixels[2] == 0 && decodedBc2.RgbaPixels[3] == 255);

    byte[] bc3Dds = new byte[128 + 16];
    ddsBytes.AsSpan(0, 128).CopyTo(bc3Dds);
    "DXT5"u8.CopyTo(bc3Dds.AsSpan(84, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(bc3Dds.AsSpan(28), 1);
    bc3Dds[128] = 255;
    bc3Dds[129] = 0;
    BinaryPrimitives.WriteUInt16LittleEndian(bc3Dds.AsSpan(136), 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(bc3Dds.AsSpan(138), 0x07E0);
    string bc3Path = Path.Combine(project, "Textures", "fixture-bc3.dds");
    File.WriteAllBytes(bc3Path, bc3Dds);
    DdsBc23DecodedTexture decodedBc3 = new DdsBc23Decoder().DecodeTopMip(bc3Path);
    Check("BC3 decoder expands interpolated alpha endpoints and RGB565 color endpoints",
        decodedBc3.SourceFormat == "BC3/DXT5" && decodedBc3.RgbaPixels.Length == 64 &&
        decodedBc3.RgbaPixels[0] == 255 && decodedBc3.RgbaPixels[1] == 0 &&
        decodedBc3.RgbaPixels[2] == 0 && decodedBc3.RgbaPixels[3] == 255);

    byte[] bc3InterpolatedAlpha = bc3Dds.ToArray();
    bc3InterpolatedAlpha[128] = 255;
    bc3InterpolatedAlpha[129] = 0;
    byte[] allAlphaIndexOne = { 0x49, 0x92, 0x24, 0x49, 0x92, 0x24 };
    allAlphaIndexOne.CopyTo(bc3InterpolatedAlpha, 130);
    string bc3InterpolatedPath = Path.Combine(project, "Textures", "fixture-bc3-alpha-index.dds");
    File.WriteAllBytes(bc3InterpolatedPath, bc3InterpolatedAlpha);
    DdsBc23DecodedTexture decodedBc3Interpolated = new DdsBc23Decoder().DecodeTopMip(bc3InterpolatedPath);
    Check("BC3 decoder selects interpolated alpha palette entries from packed three-bit indices",
        Enumerable.Range(0, 16).All(i => decodedBc3Interpolated.RgbaPixels[i * 4 + 3] == 0));

    byte[] bc2PartialAlpha = bc2Dds.ToArray();
    bc2PartialAlpha[128] = 0xF0;
    string bc2PartialPath = Path.Combine(project, "Textures", "fixture-bc2-partial-alpha.dds");
    File.WriteAllBytes(bc2PartialPath, bc2PartialAlpha);
    DdsBc23DecodedTexture decodedBc2Partial = new DdsBc23Decoder().DecodeTopMip(bc2PartialPath);
    Check("BC2 decoder expands individual explicit alpha nibbles to eight-bit values",
        decodedBc2Partial.RgbaPixels[3] == 0 && decodedBc2Partial.RgbaPixels[7] == 255);



    string truncatedPayloadPath = Path.Combine(project, "Textures", "truncated-payload.dds");
    File.WriteAllBytes(truncatedPayloadPath, ddsBytes[..(128 + 8)]);
    DdsTextureInspectionReport truncatedPayloadReport = new DdsTextureInspector().Inspect(truncatedPayloadPath);
    Check("DDS inspector warns when a recognized compressed payload is shorter than its mip estimate",
        truncatedPayloadReport.EstimatedPayloadBytes == 24 &&
        truncatedPayloadReport.Warnings.Any(w => w.Contains("exceeds the remaining file data", StringComparison.OrdinalIgnoreCase)));

    byte[] legacyCubeDds = new byte[128 + 144];
    ddsBytes.AsSpan(0, 128).CopyTo(legacyCubeDds);
    BinaryPrimitives.WriteUInt32LittleEndian(legacyCubeDds.AsSpan(112, 4), 0x0000fe00);
    string legacyCubePath = Path.Combine(project, "Textures", "legacy-cube.dds");
    File.WriteAllBytes(legacyCubePath, legacyCubeDds);
    DdsTextureInspectionReport legacyCubeReport = new DdsTextureInspector().Inspect(legacyCubePath);
    Check("DDS legacy cube maps estimate all six declared faces",
        legacyCubeReport.IsCubeMap && legacyCubeReport.EstimatedPayloadBytes == 144);

    bool bc2CubeRejected = false;
    try { new DdsBc23Decoder().DecodeTopMip(legacyCubePath); }
    catch (NotSupportedException) { bc2CubeRejected = true; }
    Check("BC2/BC3 decoder rejects unsupported cube-map subresources", bc2CubeRejected);

    bool bc1CubeRejected = false;
    try { new DdsBc1Decoder().DecodeTopMip(legacyCubePath); }
    catch (NotSupportedException) { bc1CubeRejected = true; }
    Check("BC1 decoder rejects cube maps until per-face extraction is implemented", bc1CubeRejected);

    byte[] partialLegacyCubeDds = new byte[128 + 24];
    ddsBytes.AsSpan(0, 128).CopyTo(partialLegacyCubeDds);
    BinaryPrimitives.WriteUInt32LittleEndian(partialLegacyCubeDds.AsSpan(112, 4), 0x00000600);
    string partialLegacyCubePath = Path.Combine(project, "Textures", "partial-legacy-cube.dds");
    File.WriteAllBytes(partialLegacyCubePath, partialLegacyCubeDds);
    DdsTextureInspectionReport partialLegacyCubeReport = new DdsTextureInspector().Inspect(partialLegacyCubePath);
    Check("DDS legacy partial cube maps count declared faces and emit a warning",
        partialLegacyCubeReport.IsCubeMap && partialLegacyCubeReport.EstimatedPayloadBytes == 24 &&
        partialLegacyCubeReport.Warnings.Any(w => w.Contains("only 1 of 6 faces", StringComparison.Ordinal)));

    string truncatedDds = Path.Combine(project, "Textures", "truncated.dds");
    File.WriteAllBytes(truncatedDds, ddsBytes[..80]);
    bool truncatedDdsRejected = false;
    try { new DdsTextureInspector().Inspect(truncatedDds); }
    catch (InvalidDataException) { truncatedDdsRejected = true; }
    Check("DDS inspector rejects truncated headers", truncatedDdsRejected);

    byte[] dx10Array = new byte[148 + 16];
    "DDS "u8.CopyTo(dx10Array);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(4, 4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(12, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(16, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(28, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(76, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(80, 4), 4);
    "DX10"u8.CopyTo(dx10Array.AsSpan(84, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(128, 4), 71);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(132, 4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Array.AsSpan(140, 4), 2);
    string dx10ArrayPath = Path.Combine(project, "Textures", "array-bc1.dds");
    File.WriteAllBytes(dx10ArrayPath, dx10Array);
    DdsTextureInspectionReport dx10ArrayReport = new DdsTextureInspector().Inspect(dx10ArrayPath);
    Check("DDS DX10 inspector accounts for BC1 array surfaces in payload estimates",
        dx10ArrayReport.HasDx10Header && dx10ArrayReport.ArraySize == 2 &&
        dx10ArrayReport.PixelFormat == "DXGI BC1_UNORM" &&
        dx10ArrayReport.EstimatedPayloadBytes == 16);

    byte[] dx10CubeArray = dx10Array.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(dx10CubeArray.AsSpan(136, 4), 4);
    string dx10CubePath = Path.Combine(project, "Textures", "cube-array-bc1.dds");
    File.WriteAllBytes(dx10CubePath, dx10CubeArray);
    DdsTextureInspectionReport dx10CubeReport = new DdsTextureInspector().Inspect(dx10CubePath);
    Check("DDS DX10 cube-map arrays account for all six faces per cube",
        dx10CubeReport.IsCubeMap && dx10CubeReport.ResourceDimension == "Texture2D" &&
        dx10CubeReport.ArraySize == 2 && dx10CubeReport.EstimatedPayloadBytes == 96);

    byte[] legacyVolume = new byte[128 + 56];
    ddsBytes.AsSpan(0, 128).CopyTo(legacyVolume);
    BinaryPrimitives.WriteUInt32LittleEndian(legacyVolume.AsSpan(8, 4), 0x008A1007);
    BinaryPrimitives.WriteUInt32LittleEndian(legacyVolume.AsSpan(24, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(legacyVolume.AsSpan(112, 4), 0x00200000);
    string legacyVolumePath = Path.Combine(project, "Textures", "legacy-volume.dds");
    File.WriteAllBytes(legacyVolumePath, legacyVolume);
    DdsTextureInspectionReport legacyVolumeReport = new DdsTextureInspector().Inspect(legacyVolumePath);
    Check("DDS legacy volume textures account for depth across every mip level",
        legacyVolumeReport.ResourceDimension == "Texture3D" &&
        legacyVolumeReport.Depth == 4 &&
        legacyVolumeReport.EstimatedPayloadBytes == 56 &&
        !legacyVolumeReport.Warnings.Any(w => w.Contains("exceeds the remaining file data", StringComparison.OrdinalIgnoreCase)));

    byte[] invalidLegacyVolume = legacyVolume.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidLegacyVolume.AsSpan(8, 4), 0x000A1007);
    string invalidLegacyVolumePath = Path.Combine(project, "Textures", "invalid-legacy-volume.dds");
    File.WriteAllBytes(invalidLegacyVolumePath, invalidLegacyVolume);
    bool invalidLegacyVolumeRejected = false;
    try { new DdsTextureInspector().Inspect(invalidLegacyVolumePath); }
    catch (InvalidDataException) { invalidLegacyVolumeRejected = true; }
    Check("DDS legacy volume textures require the declared depth flag", invalidLegacyVolumeRejected);

    byte[] dx10Volume = new byte[148 + 120];
    dx10Array.AsSpan(0, 148).CopyTo(dx10Volume);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Volume.AsSpan(8, 4), 0x008A1007);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Volume.AsSpan(24, 4), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Volume.AsSpan(28, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Volume.AsSpan(132, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Volume.AsSpan(140, 4), 1);
    string dx10VolumePath = Path.Combine(project, "Textures", "volume-bc1.dds");
    File.WriteAllBytes(dx10VolumePath, dx10Volume);
    DdsTextureInspectionReport dx10VolumeReport = new DdsTextureInspector().Inspect(dx10VolumePath);
    Check("DDS DX10 3D BC1 textures account for depth and validate their single-volume array rule",
        dx10VolumeReport.ResourceDimension == "Texture3D" &&
        dx10VolumeReport.Depth == 8 &&
        dx10VolumeReport.ArraySize == 1 &&
        dx10VolumeReport.EstimatedPayloadBytes == 120);

    byte[] legacyAti1 = ddsBytes.ToArray();
    "ATI1"u8.CopyTo(legacyAti1.AsSpan(84, 4));
    string legacyAti1Path = Path.Combine(project, "Textures", "legacy-ati1.dds");
    File.WriteAllBytes(legacyAti1Path, legacyAti1);
    DdsTextureInspectionReport legacyAti1Report = new DdsTextureInspector().Inspect(legacyAti1Path);
    Check("DDS legacy ATI1 inspector recognizes BC4 block payloads",
        legacyAti1Report.PixelFormat == "BC4_UNORM" && legacyAti1Report.EstimatedPayloadBytes == 24);

    byte[] legacyDxt2 = ddsBytes.ToArray();
    "DXT2"u8.CopyTo(legacyDxt2.AsSpan(84, 4));
    string legacyDxt2Path = Path.Combine(project, "Textures", "legacy-dxt2.dds");
    File.WriteAllBytes(legacyDxt2Path, legacyDxt2);
    DdsTextureInspectionReport legacyDxt2Report = new DdsTextureInspector().Inspect(legacyDxt2Path);
    Check("DDS legacy DXT2 inspector preserves premultiplied-alpha format identity",
        legacyDxt2Report.PixelFormat.Contains("premultiplied alpha", StringComparison.OrdinalIgnoreCase) &&
        legacyDxt2Report.EstimatedPayloadBytes == 48);

    byte[] legacyDxt4 = ddsBytes.ToArray();
    "DXT4"u8.CopyTo(legacyDxt4.AsSpan(84, 4));
    string legacyDxt4Path = Path.Combine(project, "Textures", "legacy-dxt4.dds");
    File.WriteAllBytes(legacyDxt4Path, legacyDxt4);
    DdsTextureInspectionReport legacyDxt4Report = new DdsTextureInspector().Inspect(legacyDxt4Path);
    Check("DDS legacy DXT4 inspector preserves premultiplied-alpha format identity",
        legacyDxt4Report.PixelFormat.Contains("premultiplied alpha", StringComparison.OrdinalIgnoreCase) &&
        legacyDxt4Report.EstimatedPayloadBytes == 48);

    byte[] dx10Bc6 = dx10Array.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc6.AsSpan(128, 4), 95);
    string dx10Bc6Path = Path.Combine(project, "Textures", "bc6h.dds");
    File.WriteAllBytes(dx10Bc6Path, dx10Bc6);
    DdsTextureInspectionReport dx10Bc6Report = new DdsTextureInspector().Inspect(dx10Bc6Path);
    Check("DDS DX10 inspector recognizes BC6H and estimates its 16-byte blocks",
        dx10Bc6Report.PixelFormat == "DXGI BC6H_UF16" && dx10Bc6Report.EstimatedPayloadBytes == 32);

    byte[] dx10Bc7 = dx10Array.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7.AsSpan(128, 4), 98);
    string dx10Bc7Path = Path.Combine(project, "Textures", "bc7.dds");
    File.WriteAllBytes(dx10Bc7Path, dx10Bc7);
    DdsTextureInspectionReport dx10Bc7Report = new DdsTextureInspector().Inspect(dx10Bc7Path);
    Check("DDS DX10 inspector recognizes BC7 and estimates its 16-byte blocks",
        dx10Bc7Report.PixelFormat == "DXGI BC7_UNORM" && dx10Bc7Report.EstimatedPayloadBytes == 32);

    foreach (var (typelessFormat, name) in new[] { (79u, "BC4"), (82u, "BC5") })
    {
        byte[] typelessBytes = dx10Array.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(typelessBytes.AsSpan(128, 4), typelessFormat);
        string typelessPath = Path.Combine(project, "Textures", name.ToLowerInvariant() + "-typeless.dds");
        File.WriteAllBytes(typelessPath, typelessBytes);
        bool typelessDecodeRejected = false;
        try { _ = new DdsBc45Decoder().DecodeTopMip(typelessPath); }
        catch (NotSupportedException) { typelessDecodeRejected = true; }
        Check($"DDS {name} typeless data requires an explicit concrete view format", typelessDecodeRejected);
    }

    bool bc6DecodeExplicitlyUnsupported = false;
    try { _ = new DdsBc45Decoder().DecodeTopMip(dx10Bc6Path); }
    catch (NotSupportedException) { bc6DecodeExplicitlyUnsupported = true; }
    Check("DDS BC6H metadata is recognized but BC4/BC5 decoder refuses it explicitly", bc6DecodeExplicitlyUnsupported);

    bool bc7DecodeExplicitlyUnsupported = false;
    try { _ = new DdsBc45Decoder().DecodeTopMip(dx10Bc7Path); }
    catch (NotSupportedException) { bc7DecodeExplicitlyUnsupported = true; }
    Check("DDS BC7 metadata is recognized but BC4/BC5 decoder refuses it explicitly", bc7DecodeExplicitlyUnsupported);

    byte[] dx10Bc7Volume = dx10Volume.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7Volume.AsSpan(128, 4), 98);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7Volume.AsSpan(12, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7Volume.AsSpan(16, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7Volume.AsSpan(24, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc7Volume.AsSpan(28, 4), 3);
    string dx10Bc7VolumePath = Path.Combine(project, "Textures", "bc7-volume.dds");
    File.WriteAllBytes(dx10Bc7VolumePath, dx10Bc7Volume);
    DdsTextureInspectionReport dx10Bc7VolumeReport = new DdsTextureInspector().Inspect(dx10Bc7VolumePath);
    Check("DDS DX10 BC7 volume mip estimates include 3D block slices",
        dx10Bc7VolumeReport.PixelFormat == "DXGI BC7_UNORM" &&
        dx10Bc7VolumeReport.ResourceDimension == "Texture3D" &&
        dx10Bc7VolumeReport.EstimatedPayloadBytes == 112);

    byte[] oversizedLegacyVolume = legacyVolume.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedLegacyVolume.AsSpan(12, 4), 4096);
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedLegacyVolume.AsSpan(16, 4), 4096);
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedLegacyVolume.AsSpan(24, 4), 5);
    string oversizedLegacyVolumePath = Path.Combine(project, "Textures", "oversized-legacy-volume.dds");
    File.WriteAllBytes(oversizedLegacyVolumePath, oversizedLegacyVolume);
    bool oversizedLegacyVolumeRejected = false;
    try { new DdsTextureInspector().Inspect(oversizedLegacyVolumePath); }
    catch (InvalidDataException) { oversizedLegacyVolumeRejected = true; }
    Check("DDS legacy volume inspection rejects voxel counts above its resource limit", oversizedLegacyVolumeRejected);

    byte[] oversizedDx10Volume = dx10Volume.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedDx10Volume.AsSpan(12, 4), 4096);
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedDx10Volume.AsSpan(16, 4), 4096);
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedDx10Volume.AsSpan(24, 4), 5);
    string oversizedDx10VolumePath = Path.Combine(project, "Textures", "oversized-dx10-volume.dds");
    File.WriteAllBytes(oversizedDx10VolumePath, oversizedDx10Volume);
    bool oversizedDx10VolumeRejected = false;
    try { new DdsTextureInspector().Inspect(oversizedDx10VolumePath); }
    catch (InvalidDataException) { oversizedDx10VolumeRejected = true; }
    Check("DDS DX10 volume inspection rejects voxel counts above its resource limit", oversizedDx10VolumeRejected);

    byte[] invalidDx10VolumeArray = dx10Volume.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidDx10VolumeArray.AsSpan(140, 4), 2);
    string invalidDx10VolumeArrayPath = Path.Combine(project, "Textures", "invalid-volume-array.dds");
    File.WriteAllBytes(invalidDx10VolumeArrayPath, invalidDx10VolumeArray);
    bool invalidDx10VolumeArrayRejected = false;
    try { new DdsTextureInspector().Inspect(invalidDx10VolumeArrayPath); }
    catch (InvalidDataException) { invalidDx10VolumeArrayRejected = true; }
    Check("DDS DX10 3D textures reject array sizes greater than one", invalidDx10VolumeArrayRejected);

    byte[] invalidOneDimensionalTexture = dx10Array.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidOneDimensionalTexture.AsSpan(132, 4), 2);
    string invalidOneDimensionalPath = Path.Combine(project, "Textures", "invalid-one-dimensional.dds");
    File.WriteAllBytes(invalidOneDimensionalPath, invalidOneDimensionalTexture);
    bool invalidOneDimensionalRejected = false;
    try { new DdsTextureInspector().Inspect(invalidOneDimensionalPath); }
    catch (InvalidDataException) { invalidOneDimensionalRejected = true; }
    Check("DDS DX10 inspector rejects 1D textures with a non-unit height", invalidOneDimensionalRejected);

    byte[] invalidCubeDimension = dx10Array.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidCubeDimension.AsSpan(12, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(invalidCubeDimension.AsSpan(132, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(invalidCubeDimension.AsSpan(136, 4), 4);
    string invalidCubePath = Path.Combine(project, "Textures", "invalid-cube-dimension.dds");
    File.WriteAllBytes(invalidCubePath, invalidCubeDimension);
    bool invalidCubeRejected = false;
    try { new DdsTextureInspector().Inspect(invalidCubePath); }
    catch (InvalidDataException) { invalidCubeRejected = true; }
    Check("DDS inspector rejects cube-map flags on non-2D resources", invalidCubeRejected);

    byte[] excessiveMips = ddsBytes.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(excessiveMips.AsSpan(28, 4), 33);
    string excessiveMipsPath = Path.Combine(project, "Textures", "excessive-mips.dds");
    File.WriteAllBytes(excessiveMipsPath, excessiveMips);
    bool excessiveMipsRejected = false;
    try { new DdsTextureInspector().Inspect(excessiveMipsPath); }
    catch (InvalidDataException) { excessiveMipsRejected = true; }
    Check("DDS inspector rejects excessive declared mip levels", excessiveMipsRejected);

    byte[] impossibleMipChain = ddsBytes.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(impossibleMipChain.AsSpan(28, 4), 4);
    string impossibleMipChainPath = Path.Combine(project, "Textures", "impossible-mip-chain.dds");
    File.WriteAllBytes(impossibleMipChainPath, impossibleMipChain);
    bool impossibleMipChainRejected = false;
    try { new DdsTextureInspector().Inspect(impossibleMipChainPath); }
    catch (InvalidDataException) { impossibleMipChainRejected = true; }
    Check("DDS inspector rejects mip chains longer than the texture dimensions allow", impossibleMipChainRejected);

    using (var canceledBudgetEstimate = new CancellationTokenSource())
    {
        canceledBudgetEstimate.Cancel();
        bool cancellationObserved = false;
        try
        {
            new Xbox360AssetBudgetEstimator().Estimate(
                CompatibilityProfile.BuiltIns[0], 0, 0,
                new[] { new Xbox360TextureBudgetInput("cancelled", 1, 1) },
                cancellationToken: canceledBudgetEstimate.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xbox 360 asset budget estimator honors pre-cancellation",
            cancellationObserved);
    }

    Xbox360AssetBudgetReport budgetReport = new Xbox360AssetBudgetEstimator().Estimate(
        CompatibilityProfile.BuiltIns[0], 3, 100_001,
        new[] { new Xbox360TextureBudgetInput("oversized-atlas", 4096, 4096, 2) });
    Check("Xbox 360 planning estimator calculates mesh and RGBA mip memory",
        budgetReport.EstimatedMeshBufferBytes == 3 * 48 + 100_001L * 6 &&
        budgetReport.EstimatedTextureRgbaBytes == 4096L * 4096 * 4 + 2048L * 2048 * 4);
    Check("Xbox 360 planning estimator flags profile thresholds without claiming certification",
        budgetReport.Warnings.Count >= 3 &&
        budgetReport.Limitation.Contains("not official Xbox 360 limits", StringComparison.OrdinalIgnoreCase));
    Check("Xbox 360 planning estimator exposes per-texture and per-mip memory breakdown",
        budgetReport.TextureBreakdown is { Count: 1 } textureBreakdown &&
        textureBreakdown[0].Name == "oversized-atlas" &&
        textureBreakdown[0].EstimatedRgbaBytes == budgetReport.EstimatedTextureRgbaBytes &&
        textureBreakdown[0].MipBytes.SequenceEqual(new long[]
        {
            4096L * 4096 * 4,
            2048L * 2048 * 4
        }) &&
        textureBreakdown[0].ExceedsDimensionThreshold);
    Xbox360TextureBudgetItem recommendedTexture = budgetReport.TextureBreakdown![0];
    Check("Xbox 360 planning estimator suggests bounded downscale dimensions and revised mip bytes",
        recommendedTexture.RecommendedWidth > 0 &&
        recommendedTexture.RecommendedHeight > 0 &&
        Math.Max(recommendedTexture.RecommendedWidth, recommendedTexture.RecommendedHeight) <=
            CompatibilityProfile.BuiltIns[0].RecommendedMaxTextureDimension &&
        recommendedTexture.EstimatedRgbaBytesAtRecommendedSize < recommendedTexture.EstimatedRgbaBytes);
    Check("Xbox 360 planning estimator aggregates projected texture savings",
        budgetReport.EstimatedTextureRgbaBytesAtRecommendedSizes ==
            recommendedTexture.EstimatedRgbaBytesAtRecommendedSize &&
        budgetReport.EstimatedPotentialTextureSavingsBytes ==
            budgetReport.EstimatedTextureRgbaBytes -
            budgetReport.EstimatedTextureRgbaBytesAtRecommendedSizes);

    Xbox360AssetBudgetReport oversizedIndexBudget = new Xbox360AssetBudgetEstimator().Estimate(
        CompatibilityProfile.BuiltIns[0], 65_536, 10,
        Array.Empty<Xbox360TextureBudgetInput>());
    Check("Xbox 360 budget warns when mesh vertices exceed 16-bit index addressing",
        oversizedIndexBudget.Warnings.Any(w => w.Contains("16-bit index", StringComparison.OrdinalIgnoreCase)));

    Xbox360AssetBudgetReport aggregateOnlyIndexBudget = new Xbox360AssetBudgetEstimator().Estimate(
        CompatibilityProfile.BuiltIns[0], 100_000, 20_000,
        Array.Empty<Xbox360TextureBudgetInput>(), largestModelTriangleCount: 10_000,
        largestModelVertexCount: 50_000);
    Check("Xbox 360 budget does not mistake aggregate package vertices for one oversized mesh",
        !aggregateOnlyIndexBudget.Warnings.Any(w => w.Contains("16-bit index", StringComparison.OrdinalIgnoreCase)));

    Xbox360AssetBudgetReport oversizedSingleMeshBudget = new Xbox360AssetBudgetEstimator().Estimate(
        CompatibilityProfile.BuiltIns[0], 100_000, 20_000,
        Array.Empty<Xbox360TextureBudgetInput>(), largestModelTriangleCount: 10_000,
        largestModelVertexCount: 70_000);
    Check("Xbox 360 budget warns when an individual mesh exceeds 16-bit index addressing",
        oversizedSingleMeshBudget.Warnings.Any(w => w.Contains("16-bit index", StringComparison.OrdinalIgnoreCase)));

    Xbox360AssetBudgetReport inconsistentGeometryBudget = new Xbox360AssetBudgetEstimator().Estimate(
        CompatibilityProfile.BuiltIns[0], 2, 1,
        Array.Empty<Xbox360TextureBudgetInput>());
    Check("Xbox 360 budget flags triangle inventories with fewer than three vertices",
        inconsistentGeometryBudget.Warnings.Any(w => w.Contains("inconsistent", StringComparison.OrdinalIgnoreCase)));

    bool invalidBudgetProfileRejected = false;
    try
    {
        new Xbox360AssetBudgetEstimator().Estimate(
            new CompatibilityProfile { RecommendedTextureMemoryBudgetBytes = 0 },
            0, 0, Array.Empty<Xbox360TextureBudgetInput>());
    }
    catch (InvalidDataException) { invalidBudgetProfileRejected = true; }
    Check("Xbox 360 planning estimator rejects invalid profile thresholds", invalidBudgetProfileRejected);

    bool excessiveBudgetTexturesRejected = false;
    try
    {
        new Xbox360AssetBudgetEstimator().Estimate(
            CompatibilityProfile.BuiltIns[0], 0, 0,
            Enumerable.Repeat(new Xbox360TextureBudgetInput("bounded", 1, 1), 4_097));
    }
    catch (InvalidDataException) { excessiveBudgetTexturesRejected = true; }
    Check("Xbox 360 planning estimator enforces a bounded texture inventory",
        excessiveBudgetTexturesRejected);

    bool nullBudgetTextureRejected = false;
    try
    {
        new Xbox360AssetBudgetEstimator().Estimate(
            CompatibilityProfile.BuiltIns[0], 0, 0,
            new Xbox360TextureBudgetInput[] { null! });
    }
    catch (InvalidDataException ex)
    {
        nullBudgetTextureRejected = ex.Message.Contains("null", StringComparison.OrdinalIgnoreCase);
    }
    Check("Xbox 360 planning estimator rejects null texture inventory entries",
        nullBudgetTextureRejected);

    bool oversizedBudgetTextureNameRejected = false;
    try
    {
        new Xbox360AssetBudgetEstimator().Estimate(
            CompatibilityProfile.BuiltIns[0], 0, 0,
            new[] { new Xbox360TextureBudgetInput(new string('N', 4_097), 1, 1) });
    }
    catch (InvalidDataException ex)
    {
        oversizedBudgetTextureNameRejected = ex.Message.Contains("4,096", StringComparison.Ordinal);
    }
    Check("Xbox 360 planning estimator bounds texture inventory names",
        oversizedBudgetTextureNameRejected);

    bool impossibleBudgetMipChainRejected = false;
    try
    {
        new Xbox360AssetBudgetEstimator().Estimate(
            CompatibilityProfile.BuiltIns[0], 0, 0,
            new[] { new Xbox360TextureBudgetInput("impossible-mips", 4, 4, 4) });
    }
    catch (InvalidDataException) { impossibleBudgetMipChainRejected = true; }
    Check("Xbox 360 planning estimator rejects mip counts beyond the full dimension chain",
        impossibleBudgetMipChainRejected);

    var textureStorageEstimator = new TextureStorageEstimator();
    TextureStorageEstimate bc1Storage = textureStorageEstimator.Estimate(
        new TextureStorageEstimateInput("bc1-odd", 5, 7, 3, TextureStorageFormat.Bc1));
    Check("Texture storage estimator rounds BC block dimensions up at every mip",
        bc1Storage.Mips.Count == 3 &&
        bc1Storage.Mips[0].LinearPayloadBytes == 32 &&
        bc1Storage.Mips[1].LinearPayloadBytes == 8 &&
        bc1Storage.Mips[2].LinearPayloadBytes == 8 &&
        bc1Storage.TotalLinearPayloadBytes == 48);
    TextureStorageEstimate bc3Storage = textureStorageEstimator.Estimate(
        new TextureStorageEstimateInput("bc3", 8, 8, 2, TextureStorageFormat.Bc3));
    Check("Texture storage estimator uses 16-byte BC3 blocks",
        bc3Storage.Mips[0].LinearPayloadBytes == 64 &&
        bc3Storage.Mips[1].LinearPayloadBytes == 16 &&
        bc3Storage.TotalLinearPayloadBytes == 80);
    TextureStorageEstimate bc4Storage = textureStorageEstimator.Estimate(
        new TextureStorageEstimateInput("bc4", 1, 1, 1, TextureStorageFormat.Bc4));
    Check("Texture storage estimator accounts for minimum one BC block on tiny textures",
        bc4Storage.TotalLinearPayloadBytes == 8);
    TextureStorageEstimate rgbaStorage = textureStorageEstimator.Estimate(
        new TextureStorageEstimateInput("rgba", 4, 2, 3, TextureStorageFormat.Rgba8));
    Check("Texture storage estimator calculates RGBA8 mip bytes",
        rgbaStorage.Mips.Select(mip => mip.LinearPayloadBytes).SequenceEqual(new long[] { 32, 8, 4 }));
    TextureStorageEstimate rgbStorage = textureStorageEstimator.Estimate(
        new TextureStorageEstimateInput("ppm-rgb", 3, 2, 1, TextureStorageFormat.Rgb8));
    Check("Texture storage estimator calculates RGB8 PPM payload without RGBA padding",
        rgbStorage.TotalLinearPayloadBytes == 18);
    Check("Texture storage estimate explicitly excludes Xenos-native layout",
        bc1Storage.Limitation.Contains("Xenos tiling", StringComparison.OrdinalIgnoreCase));
    bool excessiveTextureMipsRejected = false;
    try
    {
        textureStorageEstimator.Estimate(
            new TextureStorageEstimateInput("invalid-mips", 4, 4, 4, TextureStorageFormat.Bc1));
    }
    catch (InvalidDataException) { excessiveTextureMipsRejected = true; }
    Check("Texture storage estimator rejects mip chains longer than dimensions permit",
        excessiveTextureMipsRejected);
    var volumeEstimator = new TextureVolumeStorageEstimator();
    TextureVolumeStorageEstimate bc1Volume = volumeEstimator.Estimate(
        new TextureVolumeStorageEstimateInput("bc1-volume", 5, 7, 3, 3, TextureStorageFormat.Bc1));
    Check("3D texture storage estimator rounds BC block dimensions at every volume mip",
        bc1Volume.Mips.Count == 3 &&
        bc1Volume.Mips.Select(mip => mip.LinearPayloadBytes).SequenceEqual(new long[] { 96, 8, 8 }) &&
        bc1Volume.TotalLinearPayloadBytes == 112);
    TextureVolumeStorageEstimate rgbaVolume = volumeEstimator.Estimate(
        new TextureVolumeStorageEstimateInput("rgba-volume", 4, 2, 2, 3, TextureStorageFormat.Rgba8));
    Check("3D texture storage estimator reduces width, height and depth per mip",
        rgbaVolume.Mips.Select(mip => (mip.Width, mip.Height, mip.Depth, mip.LinearPayloadBytes))
            .SequenceEqual(new[] { (4, 2, 2, 64L), (2, 1, 1, 8L), (1, 1, 1, 4L) }) &&
        rgbaVolume.TotalLinearPayloadBytes == 76);
    Check("3D texture storage estimator clearly labels linear-only volume estimates",
        rgbaVolume.Limitation.Contains("Xenos", StringComparison.OrdinalIgnoreCase) &&
        rgbaVolume.Limitation.Contains("volume", StringComparison.OrdinalIgnoreCase));
    bool invalidVolumeDimensionsRejected = false;
    try
    {
        volumeEstimator.Estimate(new TextureVolumeStorageEstimateInput(
            "invalid-volume", 4, 4, 0, 1, TextureStorageFormat.Rgba8));
    }
    catch (InvalidDataException) { invalidVolumeDimensionsRejected = true; }
    Check("3D texture storage estimator rejects zero volume depth",
        invalidVolumeDimensionsRejected);
    bool excessiveVolumeMipsRejected = false;
    try
    {
        volumeEstimator.Estimate(new TextureVolumeStorageEstimateInput(
            "invalid-volume-mips", 4, 4, 4, 4, TextureStorageFormat.Bc1));
    }
    catch (InvalidDataException) { excessiveVolumeMipsRejected = true; }
    Check("3D texture storage estimator rejects mip chains longer than volume dimensions permit",
        excessiveVolumeMipsRejected);


    var shaderFixture = new ConvertedMaterialDescription(
        "BatmanSuit", new[] { 0.1, 0.1, 0.1 }, new[] { 0.7, 0.7, 0.7 },
        new[] { 0.4, 0.4, 0.4 }, new[] { 0.0, 0.0, 0.0 },
        0.5, 48, 1.45, new[] { 0.8, 0.9, 1.0 }, 60, 0.35, 0.8, 2,
        new[]
        {
            new MaterialTextureReference("map_Kd", "suit_diffuse.png", true, "suit_diffuse.png",
                new Dictionary<string, string> { ["-s"] = "2 2 1", ["-clamp"] = "on" }),
            new MaterialTextureReference("norm", "suit_normal.png", true, "suit_normal.png"),
            new MaterialTextureReference("map_Pr", "suit_roughness.png", false, null)
        },
        new[] { "clearcoat" });
    MaterialShaderAnalysisReport shaderReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { shaderFixture });
    MaterialShaderAnalysisReport nullEntryShaderReport =
        new MaterialShaderFeatureAnalyzer().Analyze(
            new ConvertedMaterialDescription[] { null!, shaderFixture });
    Check("Material shader analysis counts only non-null material entries",
        nullEntryShaderReport.MaterialsAnalyzed == 1 &&
        nullEntryShaderReport.MaterialsWithNormalMaps == 1);
    Check("Material shader analysis detects alpha, normal and PBR feature requirements",
        shaderReport.MaterialsWithTransparency == 1 &&
        shaderReport.MaterialsWithNormalMaps == 1 &&
        shaderReport.MaterialsWithPbrProperties == 1 &&
        shaderReport.Features.Any(x => x.Feature == "Normal mapping") &&
        shaderReport.Features.Any(x => x.Feature == "Normal mapping" &&
            x.TranslationStatus.Contains("CPU tangent directions", StringComparison.OrdinalIgnoreCase)) &&
        shaderReport.Features.Any(x => x.Feature == "PBR metallic/roughness") &&
        shaderReport.Features.Any(x => x.Feature == "Ambient term") &&
        shaderReport.Features.Any(x => x.Feature == "Index of refraction") &&
        shaderReport.Features.Any(x => x.Feature == "Transmission filter") &&
        shaderReport.Features.Any(x => x.Feature == "MTL illumination model") &&
        shaderReport.Features.Any(x => x.Feature == "Specular highlight sharpness"));
    var alphaMapOnlyFixture = new ConvertedMaterialDescription(
        "CutoutLeaves", null, new[] { 1.0, 1.0, 1.0 }, null, null,
        1.0, 0, 1.0, null, 0, null, null, 0,
        new[] { new MaterialTextureReference("map_d", "leaf_alpha.png", true, "leaf_alpha.png") },
        Array.Empty<string>());
    string shaderPlanOutput = Path.Combine(temp, "shader-translation-plan.json");
    MaterialShaderTranslationPlanResult shaderPlanResult =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { shaderFixture, alphaMapOnlyFixture }, shaderPlanOutput);
    Check("Material shader planner writes per-material bindings, modes and review requirements",
        shaderPlanResult.Plan.MaterialsPlanned == 2 &&
        shaderPlanResult.Plan.MaterialsRequiringManualReview >= 1 &&
        shaderPlanResult.Plan.Materials[0].EstimatedTextureSamplers > 0 &&
        shaderPlanResult.Plan.Materials[0].TextureBindings[0].MapOptions?["-s"] == "2 2 1" &&
        shaderPlanResult.Plan.Materials[0].ManualReviewItems.Any(item =>
            item.Contains("UV/sampler translation", StringComparison.OrdinalIgnoreCase)) &&
        File.Exists(shaderPlanOutput));

    bool oversizedShaderMapOptionRejected = false;
    try
    {
        ConvertedMaterialDescription oversizedMapOptionFixture = shaderFixture with
        {
            Textures = [shaderFixture.Textures[0] with
            {
                MapOptions = new Dictionary<string, string>
                {
                    [new string('K', 257)] = "value"
                }
            }]
        };
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            [oversizedMapOptionFixture], Path.Combine(temp, "oversized-map-options.json"));
    }
    catch (InvalidDataException) { oversizedShaderMapOptionRejected = true; }
    Check("Material shader planner rejects oversized MTL map-option keys",
        oversizedShaderMapOptionRejected);

    bool excessiveShaderMaterialSequenceRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            Enumerable.Repeat(shaderFixture, 100_001),
            Path.Combine(temp, "too-many-materials.json"));
    }
    catch (InvalidDataException) { excessiveShaderMaterialSequenceRejected = true; }
    Check("Material shader planner bounds lazy material enumeration",
        excessiveShaderMaterialSequenceRejected);

    MaterialShaderAnalysisReport alphaMapOnlyReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { alphaMapOnlyFixture });
    Check("Material shader analysis counts map_d-only cutout materials as transparency users",
        alphaMapOnlyReport.MaterialsWithTransparency == 1 &&
        alphaMapOnlyReport.Features.Any(feature => feature.Feature == "Transparency/alpha test"));

    var pbrMapOnlyFixture = new ConvertedMaterialDescription(
        "PbrMapOnly", null, null, null, null, 1.0, 0, 1.0, null, 0, null, null, null,
        new[] { new MaterialTextureReference("map_ORM", "surface_orm.png", true, "surface_orm.png") },
        Array.Empty<string>());
    MaterialShaderAnalysisReport pbrMapOnlyReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { pbrMapOnlyFixture });
    Check("Material shader analysis counts PBR-map-only materials in its summary",
        pbrMapOnlyReport.MaterialsWithPbrProperties == 1 &&
        pbrMapOnlyReport.Features.Any(feature => feature.Feature == "PBR metallic/roughness"));

    ConvertedMaterialDescription unverifiedRmaAnalysisFixture = pbrMapOnlyFixture with
    {
        Name = "UnverifiedRmaAnalysis",
        Textures = [new MaterialTextureReference("map_RMA", "surface_rma.png", true, "surface_rma.png")]
    };
    MaterialShaderAnalysisReport unverifiedRmaAnalysis =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { unverifiedRmaAnalysisFixture });
    Check("Material shader analysis flags undefined map_RMA channel packing",
        unverifiedRmaAnalysis.Features.Any(feature => feature.Feature == "Unverified map_RMA packing") &&
        unverifiedRmaAnalysis.BlockingUnknowns.Any(item => item.Contains("map_RMA", StringComparison.Ordinal)));

    ConvertedMaterialDescription unverifiedRmaFixture = pbrMapOnlyFixture with
    {
        Name = "UnverifiedRmaPacking",
        Textures = [new MaterialTextureReference("map_RMA", "surface_rma.png", true, "surface_rma.png")]
    };
    MaterialShaderTranslationPlanResult unverifiedRmaPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { unverifiedRmaFixture }, Path.Combine(temp, "unverified-rma-plan.json"));
    Check("Material shader planner preserves map_RMA as unverified data without estimating a target sampler",
        unverifiedRmaPlan.Plan.Materials.Single().TextureBindings.Count == 0 &&
        unverifiedRmaPlan.Plan.Materials.Single().EstimatedTextureSamplers == 0 &&
        unverifiedRmaPlan.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("no recognized target binding", StringComparison.OrdinalIgnoreCase)) &&
        unverifiedRmaPlan.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("channel packing is not established", StringComparison.OrdinalIgnoreCase)));

    Xbox360MaterialBinding unverifiedRmaShaderBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { unverifiedRmaFixture }).Materials.Single();
    Check("Xbox 360 shader generator explicitly rejects undefined map_RMA packing",
        unverifiedRmaShaderBinding.Samplers.Count == 0 &&
        unverifiedRmaShaderBinding.ReviewItems.Any(item =>
            item.Contains("channel packing is not established", StringComparison.OrdinalIgnoreCase)));

    ConvertedMaterialDescription separatePbrMapFixture = pbrMapOnlyFixture with
    {
        Name = "SeparatePbrMaps",
        Textures =
        [
            new MaterialTextureReference("map_Pr", "roughness.png", true, "roughness.png"),
            new MaterialTextureReference("map_Pm", "metallic.png", true, "metallic.png")
        ]
    };
    Xbox360MaterialBinding separatePbrMapBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { separatePbrMapFixture }).Materials.Single();
    Check("Xbox 360 shader generator explains unsupported separate roughness and metallic maps",
        separatePbrMapBinding.Samplers.Count == 0 &&
        separatePbrMapBinding.ReviewItems.Any(item => item.Contains("map_Pr", StringComparison.Ordinal)) &&
        separatePbrMapBinding.ReviewItems.Any(item => item.Contains("map_Pm", StringComparison.Ordinal)));

    ConvertedMaterialDescription specularPowerMapFixture = pbrMapOnlyFixture with
    {
        Name = "SpecularPowerMap",
        Textures =
        [
            new MaterialTextureReference("map_Ns", "specular-power.png", true, "specular-power.png")
        ]
    };
    Xbox360MaterialBinding specularPowerMapBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { specularPowerMapFixture }).Materials.Single();
    Check("Xbox 360 shader generator explains unsupported per-pixel map_Ns sampling",
        specularPowerMapBinding.Samplers.Count == 0 &&
        specularPowerMapBinding.ReviewItems.Any(item =>
            item.Contains("per-pixel specular-power map", StringComparison.OrdinalIgnoreCase)));

    var maskedFactorOnlyFixture = new ConvertedMaterialDescription(
        "MaskedFactorOnly", null, new[] { 1.0, 1.0, 1.0 }, null, null, 0.8, 0, 1.0, null, 0, null, null, 2,
        Array.Empty<MaterialTextureReference>(), Array.Empty<string>(),
        PortingStudioAlphaMode: "mask", PortingStudioAlphaCutoff: 0.42);
    Xbox360MaterialBinding maskedFactorOnlyBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { maskedFactorOnlyFixture }).Materials[0];
    Check("Xbox 360 shader generator preserves GLB MASK mode without an alpha texture",
        maskedFactorOnlyBinding.AlphaMode == Xbox360AlphaMode.AlphaTest &&
        maskedFactorOnlyBinding.PixelConstants.Single(constant => constant.Name == "EmissiveCutoff").Value[3] == 0.42f);

    MaterialShaderAnalysisReport factorOnlyAlphaReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { maskedFactorOnlyFixture });
    Check("Material feature analysis counts GLB factor-only MASK materials as transparency users",
        factorOnlyAlphaReport.MaterialsWithTransparency == 1 &&
        factorOnlyAlphaReport.Features.Any(feature =>
            feature.Feature == "Transparency/alpha test" &&
            feature.SourceEvidence.Contains("ps_alpha_mode", StringComparison.Ordinal)));
    MaterialShaderTranslationPlanResult maskedNoTextureStagePlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { maskedFactorOnlyFixture }, Path.Combine(temp, "masked-no-texture-stage.json"));
    var blendNoTextureFixture = maskedFactorOnlyFixture with
    {
        Name = "BlendNoTextureStage",
        PortingStudioAlphaMode = "blend",
        PortingStudioAlphaCutoff = null
    };
    MaterialShaderTranslationPlanResult blendNoTextureStagePlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { blendNoTextureFixture }, Path.Combine(temp, "blend-no-texture-stage.json"));
    Check("Material translation stage estimates do not count MASK/BLEND state as an extra texture stage",
        maskedNoTextureStagePlan.Plan.Materials.Single().EstimatedTextureStages == 1 &&
        blendNoTextureStagePlan.Plan.Materials.Single().EstimatedTextureStages == 1);

    bool unsafePlannerTexturePathRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[]
            {
                maskedFactorOnlyFixture with
                {
                    Textures = [new MaterialTextureReference("map_Kd", "../outside.png", true, "C:/outside.png")]
                }
            },
            Path.Combine(temp, "unsafe-planner-texture.json"));
    }
    catch (InvalidDataException) { unsafePlannerTexturePathRejected = true; }
    Check("Material translation planner rejects traversal texture paths before writing a plan",
        unsafePlannerTexturePathRejected);


    var whitespaceAlphaMapFixture = maskedFactorOnlyFixture with
    {
        Name = "WhitespaceAlphaMap",
        PortingStudioAlphaMode = "   ",
        Textures = [new MaterialTextureReference("map_d", "alpha.png", true, "alpha.png")]
    };
    MaterialShaderTranslationPlanResult whitespaceAlphaMapPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { whitespaceAlphaMapFixture }, Path.Combine(temp, "whitespace-alpha-map-plan.json"));
    Check("Material translation planner treats whitespace alpha metadata as absent and flags unresolved map_d policy",
        whitespaceAlphaMapPlan.Plan.Materials.Single().AlphaMode == "Alpha-test/blend requires manual selection" &&
        whitespaceAlphaMapPlan.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("map_d does not establish", StringComparison.OrdinalIgnoreCase)));

    bool invalidPlannerCutoffRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { maskedFactorOnlyFixture with { PortingStudioAlphaCutoff = 1.5 } },
            Path.Combine(temp, "invalid-planner-cutoff.json"));
    }
    catch (InvalidDataException) { invalidPlannerCutoffRejected = true; }
    Check("Material translation planner rejects out-of-range alpha cutoffs before writing a plan",
        invalidPlannerCutoffRejected);

    bool nonFinitePlannerColorRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { maskedFactorOnlyFixture with { Diffuse = [1.0, double.NaN, 1.0] } },
            Path.Combine(temp, "non-finite-planner-color.json"));
    }
    catch (InvalidDataException) { nonFinitePlannerColorRejected = true; }
    Check("Material translation planner rejects non-finite color components before writing a plan",
        nonFinitePlannerColorRejected);

    bool invalidPlannerOpacityRejected = false;
    try
    {
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { maskedFactorOnlyFixture with { Opacity = -0.1 } },
            Path.Combine(temp, "invalid-planner-opacity.json"));
    }
    catch (InvalidDataException) { invalidPlannerOpacityRejected = true; }
    Check("Material translation planner rejects out-of-range opacity before writing a plan",
        invalidPlannerOpacityRejected);

    var glbPlannerFixture = maskedFactorOnlyFixture with
    {
        Name = "GlbMaskedDoubleSided",
        IlluminationModel = 2,
        DoubleSided = true
    };
    MaterialShaderTranslationPlanResult glbPlannerResult =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { glbPlannerFixture }, Path.Combine(temp, "glb-material-plan.json"));
    Check("Material translation plan preserves explicit GLB MASK cutoff context and double-sided metadata",
        glbPlannerResult.Plan.Materials.Single().AlphaMode == "Alpha test (source MASK)" &&
        glbPlannerResult.Plan.Materials.Single().DoubleSided &&
        glbPlannerResult.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("double-sided", StringComparison.OrdinalIgnoreCase)));

    var uppercaseAlphaPlannerFixture = maskedFactorOnlyFixture with
    {
        Name = "UppercaseAlphaMode",
        PortingStudioAlphaMode = " MASK "
    };
    MaterialShaderTranslationPlanResult uppercaseAlphaPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { uppercaseAlphaPlannerFixture }, Path.Combine(temp, "uppercase-alpha-plan.json"));
    Check("Material translation planner normalizes alpha metadata casing and whitespace",
        uppercaseAlphaPlan.Plan.Materials.Single().AlphaMode == "Alpha test (source MASK)" &&
        !uppercaseAlphaPlan.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("alpha-mode metadata is invalid", StringComparison.OrdinalIgnoreCase)));

    var glbUnlitPlannerFixture = glbPlannerFixture with
    {
        Name = "GlbUnlit",
        IlluminationModel = 0,
        DoubleSided = false
    };
    var unlitIgnoredSamplerFixture = glbUnlitPlannerFixture with
    {
        Name = "UnlitIgnoredMaps",
        Textures =
        [
            new MaterialTextureReference("norm", "normal.png", true, "normal.png"),
            new MaterialTextureReference("map_ORM", "orm.png", true, "orm.png"),
            new MaterialTextureReference("map_Ka", "ao.png", true, "ao.png"),
            new MaterialTextureReference("map_Ks", "specular.png", true, "specular.png")
        ]
    };
    MaterialShaderTranslationPlanResult unlitIgnoredSamplerPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { unlitIgnoredSamplerFixture }, Path.Combine(temp, "unlit-ignored-samplers.json"));
    Check("Material translation planner excludes lighting-only maps from unlit shader sampler and stage estimates",
        unlitIgnoredSamplerPlan.Plan.Materials.Single().EstimatedTextureSamplers == 0 &&
        unlitIgnoredSamplerPlan.Plan.Materials.Single().EstimatedTextureStages == 1);

    var litPbrSamplerFixture = glbUnlitPlannerFixture with
    {
        Name = "LitPbrSamplerEstimate",
        IlluminationModel = 2,
        Textures =
        [
            new MaterialTextureReference("map_ORM", "orm.png", true, "orm.png"),
            new MaterialTextureReference("map_Ka", "ao.png", true, "ao.png"),
            new MaterialTextureReference("map_Ke", "emissive.png", true, "emissive.png"),
            new MaterialTextureReference("map_d", "opacity.png", true, "opacity.png")
        ]
    };
    MaterialShaderTranslationPlanResult litPbrSamplerPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { litPbrSamplerFixture }, Path.Combine(temp, "lit-pbr-samplers.json"));
    Check("Material translation planner counts active packed-PBR, AO, emissive and opacity shader samplers",
        litPbrSamplerPlan.Plan.Materials.Single().EstimatedTextureSamplers == 4 &&
        litPbrSamplerPlan.Plan.Materials.Single().EstimatedTextureStages == 5);
    MaterialShaderTranslationPlanResult glbUnlitPlannerResult =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { glbUnlitPlannerFixture }, Path.Combine(temp, "glb-unlit-plan.json"));
    Check("Material translation plan recognizes glTF unlit materials without a legacy illumination warning",
        glbUnlitPlannerResult.Plan.Materials.Single().LightingModel.Contains("Unlit", StringComparison.Ordinal) &&
        !glbUnlitPlannerResult.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("illumination model 0", StringComparison.OrdinalIgnoreCase)));

    var unlitPbrPlannerFixture = glbUnlitPlannerFixture with
    {
        Name = "GlbUnlitPbr",
        Roughness = 0.35,
        Metallic = 0.8,
        Textures = [new MaterialTextureReference("map_ORM", "surface.png", true, "surface.png")]
    };
    MaterialShaderTranslationPlanResult unlitPbrPlannerResult =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            new[] { unlitPbrPlannerFixture }, Path.Combine(temp, "glb-unlit-pbr-plan.json"));
    Check("Material translation plan does not recommend lighting approximation for ignored unlit PBR data",
        unlitPbrPlannerResult.Plan.Materials.Single().LightingModel.Contains("Unlit", StringComparison.Ordinal) &&
        unlitPbrPlannerResult.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("do not affect an unlit material", StringComparison.OrdinalIgnoreCase)) &&
        !unlitPbrPlannerResult.Plan.Materials.Single().ManualReviewItems.Any(item =>
            item.Contains("legacy-lighting approximation", StringComparison.OrdinalIgnoreCase)));

    var doubleSidedFixture = maskedFactorOnlyFixture with
    {
        Name = "DoubleSidedMaterial",
        PortingStudioAlphaMode = null,
        PortingStudioAlphaCutoff = null,
        DoubleSided = true
    };
    Xbox360MaterialBinding doubleSidedBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { doubleSidedFixture }).Materials[0];
    MaterialShaderAnalysisReport doubleSidedAnalysis =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { doubleSidedFixture });
    Check("Xbox 360 material binding carries double-sided renderer policy and analysis warning",
        doubleSidedBinding.DoubleSided &&
        doubleSidedBinding.ReviewItems.Any(item => item.Contains("disable face culling", StringComparison.OrdinalIgnoreCase)) &&
        doubleSidedAnalysis.Features.Any(feature => feature.Feature == "Double-sided rendering"));

    var blendedFactorOnlyFixture = maskedFactorOnlyFixture with
    {
        Name = "BlendedFactorOnly",
        PortingStudioAlphaMode = "blend",
        PortingStudioAlphaCutoff = null
    };
    Xbox360MaterialBinding blendedFactorOnlyBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { blendedFactorOnlyFixture }).Materials[0];
    Check("Xbox 360 shader generator preserves GLB BLEND mode without an alpha texture",
        blendedFactorOnlyBinding.AlphaMode == Xbox360AlphaMode.AlphaBlend &&
        !blendedFactorOnlyBinding.DepthWrite);

    var maskedAlphaFixture = new ConvertedMaterialDescription(
        "MaskedAlpha", null, null, null, null, 1.0, 0, 1.0, null, 0, null, null, null,
        new[] { new MaterialTextureReference("map_d", "alpha.png", true, "alpha.png",
            new Dictionary<string, string>
            {
                ["-ps-alpha-mode"] = "mask",
                ["-ps-alpha-cutoff"] = "0.27",
                ["-imfchan"] = "m"
            }) },
        Array.Empty<string>());
    Xbox360MaterialBinding maskedAlphaBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { maskedAlphaFixture }).Materials[0];
    Check("Xbox 360 shader generator preserves glTF MASK mode and per-material cutoff",
        maskedAlphaBinding.AlphaMode == Xbox360AlphaMode.AlphaTest &&
        maskedAlphaBinding.DepthWrite &&
        maskedAlphaBinding.PixelConstants.Single(constant => constant.Name == "EmissiveCutoff").Value[3] == 0.27f &&
        maskedAlphaBinding.ReviewItems.Any(item => item.Contains("preserves the source alpha mode", StringComparison.Ordinal)));

    var blendedAlphaFixture = maskedAlphaFixture with
    {
        Name = "BlendedAlpha",
        Textures = [maskedAlphaFixture.Textures[0] with
        {
            MapOptions = new Dictionary<string, string> { ["-ps-alpha-mode"] = "blend", ["-imfchan"] = "m" }
        }]
    };
    Xbox360ShaderPackage blendedAlphaPackage =
        new Xbox360MaterialShaderGenerator().Generate(new[] { blendedAlphaFixture });
    Xbox360MaterialBinding blendedAlphaBinding = blendedAlphaPackage.Materials[0];
    string blendedAlphaShader = blendedAlphaPackage.Shaders[blendedAlphaBinding.PixelShader];
    Check("Xbox 360 shader generator preserves glTF BLEND mode and disables depth writes",
        blendedAlphaBinding.AlphaMode == Xbox360AlphaMode.AlphaBlend &&
        !blendedAlphaBinding.DepthWrite &&
        !blendedAlphaShader.Contains("clip(alpha - EmissiveCutoff.a)", StringComparison.Ordinal));

    var overridingAlphaFixture = maskedAlphaFixture with
    {
        Name = "MapOptionOverridesMaterialAlpha",
        PortingStudioAlphaMode = "mask",
        PortingStudioAlphaCutoff = 0.82,
        Textures =
        [
            maskedAlphaFixture.Textures[0] with
            {
                MapOptions = new Dictionary<string, string>
                {
                    ["-ps-alpha-mode"] = "blend",
                    ["-ps-alpha-cutoff"] = "0.13",
                    ["-imfchan"] = "m"
                }
            }
        ]
    };
    Xbox360MaterialBinding overridingAlphaBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { overridingAlphaFixture }).Materials[0];
    Check("Xbox 360 shader generator applies map_d alpha extensions before selecting blend permutation",
        overridingAlphaBinding.AlphaMode == Xbox360AlphaMode.AlphaBlend &&
        !overridingAlphaBinding.DepthWrite &&
        overridingAlphaBinding.PixelConstants.Single(constant =>
            constant.Name == "EmissiveCutoff").Value[3] == 0.13f);

    var missingOpacityAlphaFixture = maskedAlphaFixture with
    {
        Name = "MissingOpacityStillPreservesMode",
        Textures =
        [
            maskedAlphaFixture.Textures[0] with { Exists = false, ResolvedPath = null }
        ]
    };
    Xbox360MaterialBinding missingOpacityAlphaBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { missingOpacityAlphaFixture }).Materials[0];
    Check("Xbox 360 shader generator preserves map_d alpha policy when its texture is unresolved",
        missingOpacityAlphaBinding.AlphaMode == Xbox360AlphaMode.AlphaTest &&
        missingOpacityAlphaBinding.PixelConstants.Single(constant =>
            constant.Name == "EmissiveCutoff").Value[3] == 0.27f);

    var scaledNormalFixture = new ConvertedMaterialDescription(
        "ScaledNormal", null, null, null, null, 1.0, 0, 1.0, null, 0, null, null, null,
        new[] { new MaterialTextureReference("norm", "normal.png", true, "normal.png",
            new Dictionary<string, string> { ["-ps-normal-scale"] = "0.4" }) },
        Array.Empty<string>());
    Xbox360MaterialBinding scaledNormalBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { scaledNormalFixture }).Materials[0];
    Check("Xbox 360 shader generator preserves glTF normalTexture scale",
        scaledNormalBinding.PixelConstants.Any(constant =>
            constant.Register == 3 && constant.Name == "NormalParams" &&
            constant.Value.SequenceEqual(new[] { 0.4f, 1f, 0f, 0f })) &&
        scaledNormalBinding.ReviewItems.Any(item =>
            item.Contains("preserves the source glTF normalTexture scale", StringComparison.Ordinal)));

    var ambientOcclusionFixture = new ConvertedMaterialDescription(
        "AmbientOcclusionOnly", null, null, null, null, 1.0, 0, 1.0, null, 0, null, null, null,
        new[] { new MaterialTextureReference("map_Ka", "surface_ao.png", true, "surface_ao.png") },
        Array.Empty<string>());
    Xbox360ShaderPackage ambientOcclusionPackage =
        new Xbox360MaterialShaderGenerator().Generate(new[] { ambientOcclusionFixture });
    Xbox360MaterialBinding ambientOcclusionBinding = ambientOcclusionPackage.Materials[0];
    string ambientOcclusionShader = ambientOcclusionPackage.Shaders[ambientOcclusionBinding.PixelShader];
    Check("Xbox 360 shader generator binds map_Ka and applies its red channel to ambient lighting",
        ambientOcclusionBinding.Samplers.Any(sampler =>
            sampler.Register == 6 && sampler.Property == "map_Ka" &&
            sampler.ContentKind == "Data") &&
        ambientOcclusionBinding.PixelConstants.Any(constant =>
            constant.Register == 14 && constant.Name == "AmbientOcclusionUv") &&
        ambientOcclusionBinding.PixelConstants.Any(constant =>
            constant.Register == 15 && constant.Name == "AmbientOcclusionParams" &&
            constant.Value.SequenceEqual(new[] { 1f, 0f, 0f, 0f })) &&
        ambientOcclusionShader.Contains("AmbientOcclusionMap : register(s6)", StringComparison.Ordinal) &&
        ambientOcclusionShader.Contains("lerp(1.0, ambientOcclusionSample, saturate(AmbientOcclusionParams.x))", StringComparison.Ordinal) &&
        ambientOcclusionShader.Contains("AmbientColor.rgb * ambientOcclusion", StringComparison.Ordinal));
    var scaledAmbientOcclusionFixture = ambientOcclusionFixture with
    {
        Textures = [ambientOcclusionFixture.Textures[0] with
        {
            MapOptions = new Dictionary<string, string> { ["-ps-ao-strength"] = "0.35" }
        }]
    };
    Xbox360MaterialBinding scaledAmbientOcclusionBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { scaledAmbientOcclusionFixture }).Materials[0];
    Check("Xbox 360 shader generator applies preserved glTF occlusion strength",
        scaledAmbientOcclusionBinding.PixelConstants.Any(constant =>
            constant.Register == 15 && constant.Name == "AmbientOcclusionParams" &&
            constant.Value.SequenceEqual(new[] { 0.35f, 0f, 0f, 0f })) &&
        scaledAmbientOcclusionBinding.ReviewItems.Any(item =>
            item.Contains("preserves the source glTF occlusionTexture strength", StringComparison.Ordinal)));

    var transformedAmbientOcclusionFixture = ambientOcclusionFixture with
    {
        Textures = [ambientOcclusionFixture.Textures[0] with
        {
            MapOptions = new Dictionary<string, string>
            {
                ["-s"] = "2 3 0.5",
                ["-o"] = "0.25 0.5 0.2",
                ["-clamp"] = "on"
            }
        }]
    };
    Xbox360MaterialBinding transformedAmbientOcclusionBinding =
        new Xbox360MaterialShaderGenerator().Generate(new[] { transformedAmbientOcclusionFixture }).Materials[0];
    float[] transformedAmbientUv = transformedAmbientOcclusionBinding.PixelConstants
        .Single(constant => constant.Name == "AmbientOcclusionUv").Value;
    Check("Xbox 360 map_Ka preserves 2D UV scale, offset and clamp sampler state",
        transformedAmbientUv.SequenceEqual(new[] { 2f, 3f, 0.25f, 0.5f }) &&
        transformedAmbientOcclusionBinding.Samplers.Single().AddressMode == "Clamp" &&
        transformedAmbientOcclusionBinding.ReviewItems.Any(item =>
            item.Contains("third -s component is ignored", StringComparison.Ordinal)) &&
        transformedAmbientOcclusionBinding.ReviewItems.Any(item =>
            item.Contains("third -o component is ignored", StringComparison.Ordinal)));

    Xbox360MaterialBinding flippedAmbientOcclusionBinding =
        new Xbox360MaterialShaderGenerator().Generate(
            new[] { transformedAmbientOcclusionFixture },
            new Xbox360ShaderGenerationOptions(TextureVWasFlipped: true)).Materials[0];
    float[] flippedAmbientUv = flippedAmbientOcclusionBinding.PixelConstants
        .Single(constant => constant.Name == "AmbientOcclusionUv").Value;
    Check("Xbox 360 map_Ka V-flip adjusts the transformed UV offset",
        flippedAmbientUv.SequenceEqual(new[] { 2f, 3f, 0.25f, -2.5f }));

    bool invalidClampOptionRejected = false;
    try
    {
        var invalidClampFixture = ambientOcclusionFixture with
        {
            Textures = [ambientOcclusionFixture.Textures[0] with
            {
                MapOptions = new Dictionary<string, string> { ["-clamp"] = "sometimes" }
            }]
        };
        new Xbox360MaterialShaderGenerator().Generate(new[] { invalidClampFixture });
    }
    catch (InvalidDataException) { invalidClampOptionRejected = true; }
    Check("Xbox 360 shader generator rejects malformed MTL clamp values",
        invalidClampOptionRejected);

    bool invalidNormalScaleRejected = false;
    try
    {
        var invalidNormalScaleFixture = scaledNormalFixture with
        {
            Textures = [scaledNormalFixture.Textures[0] with
            {
                MapOptions = new Dictionary<string, string> { ["-ps-normal-scale"] = "-0.1" }
            }]
        };
        new Xbox360MaterialShaderGenerator().Generate(new[] { invalidNormalScaleFixture });
    }
    catch (InvalidDataException) { invalidNormalScaleRejected = true; }
    Check("Xbox 360 shader generator rejects negative glTF normal scale metadata",
        invalidNormalScaleRejected);

    bool invalidAmbientOcclusionStrengthRejected = false;
    try
    {
        var invalidAmbientOcclusionStrengthFixture = ambientOcclusionFixture with
        {
            Textures = [ambientOcclusionFixture.Textures[0] with
            {
                MapOptions = new Dictionary<string, string> { ["-ps-ao-strength"] = "1.5" }
            }]
        };
        new Xbox360MaterialShaderGenerator().Generate(new[] { invalidAmbientOcclusionStrengthFixture });
    }
    catch (InvalidDataException) { invalidAmbientOcclusionStrengthRejected = true; }
    Check("Xbox 360 shader generator rejects out-of-range AO strength metadata",
        invalidAmbientOcclusionStrengthRejected);

    bool nullAnalyzerTextureCollectionRejected = false;
    try
    {
        new MaterialShaderFeatureAnalyzer().Analyze(
            new[] { maskedFactorOnlyFixture with { Textures = null! } });
    }
    catch (InvalidDataException) { nullAnalyzerTextureCollectionRejected = true; }
    Check("Material feature analysis rejects missing texture collections with a clear validation error",
        nullAnalyzerTextureCollectionRejected);

    bool nullAnalyzerTextureEntryRejected = false;
    try
    {
        new MaterialShaderFeatureAnalyzer().Analyze(
            new[]
            {
                maskedFactorOnlyFixture with
                {
                    Textures = new MaterialTextureReference[] { null! }
                }
            });
    }
    catch (InvalidDataException) { nullAnalyzerTextureEntryRejected = true; }
    Check("Material feature analysis rejects null texture entries instead of failing during feature inspection",
        nullAnalyzerTextureEntryRejected);

    var unlitFeatureAnalysisFixture = unlitIgnoredSamplerFixture with
    {
        Name = "UnlitFeatureAnalysis",
        Ambient = [0.1, 0.1, 0.1],
        Specular = [0.5, 0.5, 0.5],
        Shininess = 20,
        Roughness = 0.4,
        Metallic = 0.7
    };
    MaterialShaderAnalysisReport unlitFeatureAnalysis =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { unlitFeatureAnalysisFixture });
    Check("Material feature analysis distinguishes preserved-but-ignored unlit lighting data from active shader features",
        unlitFeatureAnalysis.Features.Any(feature => feature.Feature == "Unlit material") &&
        unlitFeatureAnalysis.Features.Any(feature => feature.Feature == "Ignored ambient data on unlit material") &&
        unlitFeatureAnalysis.Features.Any(feature => feature.Feature == "Ignored specular data on unlit material") &&
        unlitFeatureAnalysis.Features.Any(feature => feature.Feature == "Ignored normal map on unlit material") &&
        unlitFeatureAnalysis.Features.Any(feature => feature.Feature == "Ignored PBR data on unlit material") &&
        !unlitFeatureAnalysis.Features.Any(feature => feature.Feature is "Ambient term" or "Specular highlight" or "Normal mapping" or "PBR metallic/roughness"));

    MaterialShaderAnalysisReport ambientOcclusionReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { ambientOcclusionFixture });
    Check("Material feature analysis distinguishes map_Ka occlusion from unsupported ambient color",
        ambientOcclusionReport.Features.Any(feature =>
            feature.Feature == "Ambient term" &&
            feature.TranslationStatus.Contains("map_Ka is sampled", StringComparison.OrdinalIgnoreCase)));

    var ambientColorFixture = ambientOcclusionFixture with { Ambient = new[] { 0.2, 0.2, 0.2 } };
    Xbox360ShaderPackage ambientColorPackage =
        new Xbox360MaterialShaderGenerator().Generate(new[] { ambientColorFixture });
    Check("Xbox 360 shader generation discloses unsupported Ka color and map_Ka channel assumptions",
        ambientColorPackage.Materials[0].ReviewItems.Any(item =>
            item.Contains("Ka ambient color is not applied", StringComparison.Ordinal)) &&
        ambientColorPackage.Materials[0].ReviewItems.Any(item =>
            item.Contains("map_Ka is interpreted as a red-channel", StringComparison.Ordinal)));

    var unlitAmbientOcclusionFixture = ambientOcclusionFixture with { IlluminationModel = 0 };
    Xbox360ShaderPackage unlitAmbientOcclusionPackage =
        new Xbox360MaterialShaderGenerator().Generate(new[] { unlitAmbientOcclusionFixture });
    Check("Unlit Xbox 360 shader generation explicitly omits map_Ka ambient occlusion",
        unlitAmbientOcclusionPackage.Materials[0].Samplers.Count == 0 &&
        unlitAmbientOcclusionPackage.Materials[0].ReviewItems.Any(item =>
            item.Contains("ignored because the material is unlit", StringComparison.OrdinalIgnoreCase)));

    string ambientOcclusionPackagePath = Path.Combine(temp, "ambient-occlusion-shader-package");
    Xbox360MaterialShaderGenerator.WritePackage(
        ambientOcclusionPackage, ambientOcclusionPackagePath);
    Check("Xbox 360 shader package writer accepts three-digit feature permutation filenames",
        File.Exists(Path.Combine(ambientOcclusionPackagePath, ambientOcclusionBinding.PixelShader)) &&
        File.Exists(Path.Combine(ambientOcclusionPackagePath, "material-bindings.json")));

    var diffuseMapOnlyFixture = new ConvertedMaterialDescription(
        "DiffuseMapOnly", null, null, null, null, 1.0, 0, 1.0, null, 0, null, null, null,
        new[] { new MaterialTextureReference("map_Kd", "albedo.png", true, "albedo.png") },
        Array.Empty<string>());
    MaterialShaderAnalysisReport diffuseMapOnlyReport =
        new MaterialShaderFeatureAnalyzer().Analyze(new[] { diffuseMapOnlyFixture });
    Check("Material shader analysis recognizes map_Kd-only diffuse materials",
        diffuseMapOnlyReport.Features.Any(feature => feature.Feature == "Diffuse/albedo"));

    Check("Material shader analysis reports missing textures and unsupported shader properties",
        shaderReport.BlockingUnknowns.Count == 2 &&
        shaderReport.BlockingUnknowns.Any(x => x.Contains("suit_roughness.png")) &&
        shaderReport.BlockingUnknowns.Any(x => x.Contains("clearcoat")));
    Check("Material shader analysis does not claim to generate Xbox 360 shaders",
        shaderReport.PlatformNote.Contains("No Xbox 360 shader bytecode is generated", StringComparison.Ordinal));


    using (var preCancelledSfo = new CancellationTokenSource())
    {
        preCancelledSfo.Cancel();
        bool observed = false;
        try { _ = new Ps4SfoInspector().Inspect(Path.Combine(temp, "not-opened.SFO"), preCancelledSfo.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("PS4 PARAM.SFO inspection observes cancellation before opening the source", observed);
    }

    // PARAM.SFO inspection uses a standalone synthetic metadata file; no encrypted PKG payload is needed.
    byte[] sfoKeys = Encoding.UTF8.GetBytes("TITLE\0TITLE_ID\0APP_VER\0");
    byte[] sfoTitle = Encoding.UTF8.GetBytes("LEGO Test\0");
    byte[] sfoTitleId = Encoding.UTF8.GetBytes("CUSA00000\0");
    byte[] sfoVersion = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(sfoVersion, 0x00010002);
    const int sfoIndexStart = 20;
    const int sfoKeyTable = sfoIndexStart + 3 * 16;
    int sfoDataTable = sfoKeyTable + sfoKeys.Length;
    byte[] sfoFixture = new byte[sfoDataTable + sfoTitle.Length + sfoTitleId.Length + sfoVersion.Length];
    new byte[] { 0x00, 0x50, 0x53, 0x46 }.CopyTo(sfoFixture, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(4), 0x00000101);
    BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(8), (uint)sfoKeyTable);
    BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(12), (uint)sfoDataTable);
    BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(16), 3);
    void WriteSfoIndex(int index, ushort keyOffset, ushort format, uint length, uint maxLength, uint valueOffset)
    {
        int at = sfoIndexStart + index * 16;
        BinaryPrimitives.WriteUInt16LittleEndian(sfoFixture.AsSpan(at), keyOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(sfoFixture.AsSpan(at + 2), format);
        BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(at + 4), length);
        BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(at + 8), maxLength);
        BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(at + 12), valueOffset);
    }
    WriteSfoIndex(0, 0, 0x0204, (uint)sfoTitle.Length, (uint)sfoTitle.Length, 0);
    WriteSfoIndex(1, 6, 0x0204, (uint)sfoTitleId.Length, (uint)sfoTitleId.Length, (uint)sfoTitle.Length);
    WriteSfoIndex(2, 15, 0x0404, 4, 4, (uint)(sfoTitle.Length + sfoTitleId.Length));
    sfoKeys.CopyTo(sfoFixture, sfoKeyTable);
    sfoTitle.CopyTo(sfoFixture, sfoDataTable);
    sfoTitleId.CopyTo(sfoFixture, sfoDataTable + sfoTitle.Length);
    sfoVersion.CopyTo(sfoFixture, sfoDataTable + sfoTitle.Length + sfoTitleId.Length);
    string syntheticSfo = Path.Combine(temp, "PARAM.SFO");
    File.WriteAllBytes(syntheticSfo, sfoFixture);
    Ps4SfoReport sfoReport = new Ps4SfoInspector().Inspect(syntheticSfo);
    Check("PS4 PARAM.SFO reads title, title ID and integer metadata",
        sfoReport.EntryCount == 3 && sfoReport.GetValue("TITLE") == "LEGO Test" &&
        sfoReport.GetValue("TITLE_ID") == "CUSA00000" && sfoReport.GetValue("APP_VER") == "65538");
    Check("PS4 PARAM.SFO preserves typed entry metadata",
        sfoReport.Entries[0].Type == "string" && sfoReport.Entries[2].Type == "integer" &&
        sfoReport.Version == 0x00000101 && sfoReport.Warnings.Count == 0);
    byte[] malformedSfo = (byte[])sfoFixture.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(malformedSfo.AsSpan(sfoIndexStart + 12), uint.MaxValue);
    string malformedSfoPath = Path.Combine(temp, "PARAM-invalid.SFO");
    File.WriteAllBytes(malformedSfoPath, malformedSfo);
    bool malformedSfoRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(malformedSfoPath); }
    catch (InvalidDataException) { malformedSfoRejected = true; }
    Check("PS4 PARAM.SFO rejects value offsets outside the file", malformedSfoRejected);

    byte[] invalidKeyOffsetSfo = (byte[])sfoFixture.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(invalidKeyOffsetSfo.AsSpan(sfoIndexStart), ushort.MaxValue);
    string invalidKeyOffsetPath = Path.Combine(temp, "PARAM-invalid-key-offset.SFO");
    File.WriteAllBytes(invalidKeyOffsetPath, invalidKeyOffsetSfo);
    bool invalidKeyOffsetRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(invalidKeyOffsetPath); }
    catch (InvalidDataException ex) { invalidKeyOffsetRejected = ex.Message.Contains("key offset", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects key offsets outside the key table", invalidKeyOffsetRejected);

    byte[] invalidLengthSfo = (byte[])sfoFixture.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(invalidLengthSfo.AsSpan(sfoIndexStart + 4), (uint)sfoTitle.Length + 1);
    string invalidLengthPath = Path.Combine(temp, "PARAM-invalid-length.SFO");
    File.WriteAllBytes(invalidLengthPath, invalidLengthSfo);
    bool invalidLengthRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(invalidLengthPath); }
    catch (InvalidDataException ex) { invalidLengthRejected = ex.Message.Contains("length", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects value lengths larger than their declared capacity", invalidLengthRejected);

    byte[] unknownFormatSfo = (byte[])sfoFixture.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(unknownFormatSfo.AsSpan(sfoIndexStart + 2), 0x7777);
    string unknownFormatPath = Path.Combine(temp, "PARAM-unknown-format.SFO");
    File.WriteAllBytes(unknownFormatPath, unknownFormatSfo);
    Ps4SfoReport unknownFormatReport = new Ps4SfoInspector().Inspect(unknownFormatPath);
    Check("PS4 PARAM.SFO preserves unknown entry formats as raw bytes with a warning",
        unknownFormatReport.Entries[0].Type == "unknown-0x7777" &&
        unknownFormatReport.Entries[0].Value == Convert.ToHexString(sfoTitle) &&
        unknownFormatReport.Warnings.Any(w => w.Contains("unrecognized format", StringComparison.OrdinalIgnoreCase)));

    byte[] oversizedKeySfo = new byte[sfoFixture.Length + 4098];
    Array.Copy(sfoFixture, 0, oversizedKeySfo, 0, sfoDataTable);
    int oversizedDataTable = sfoDataTable + 4098;
    BinaryPrimitives.WriteUInt32LittleEndian(oversizedKeySfo.AsSpan(12), (uint)oversizedDataTable);
    Array.Fill(oversizedKeySfo, (byte)'A', sfoKeyTable, 4097);
    oversizedKeySfo[sfoKeyTable + 4097] = 0;
    Array.Copy(sfoFixture, sfoDataTable, oversizedKeySfo, oversizedDataTable,
        sfoFixture.Length - sfoDataTable);
    string oversizedKeyPath = Path.Combine(temp, "PARAM-oversized-key.SFO");
    File.WriteAllBytes(oversizedKeyPath, oversizedKeySfo);
    bool oversizedKeyRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(oversizedKeyPath); }
    catch (InvalidDataException ex) { oversizedKeyRejected = ex.Message.Contains("oversized key", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects oversized keys with a bounded terminator scan", oversizedKeyRejected);

    byte[] invalidUtf8KeySfo = (byte[])sfoFixture.Clone();
    invalidUtf8KeySfo[sfoKeyTable] = 0xFF;
    string invalidUtf8KeySfoPath = Path.Combine(temp, "PARAM-invalid-utf8-key.SFO");
    File.WriteAllBytes(invalidUtf8KeySfoPath, invalidUtf8KeySfo);
    bool invalidUtf8KeyRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(invalidUtf8KeySfoPath); }
    catch (InvalidDataException ex) { invalidUtf8KeyRejected = ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects malformed UTF-8 metadata keys",
        invalidUtf8KeyRejected);

    byte[] duplicateKeySfo = (byte[])sfoFixture.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(duplicateKeySfo.AsSpan(sfoIndexStart + 16), 0);
    string duplicateKeySfoPath = Path.Combine(temp, "PARAM-duplicate-key.SFO");
    File.WriteAllBytes(duplicateKeySfoPath, duplicateKeySfo);
    Ps4SfoReport duplicateKeySfoReport = new Ps4SfoInspector().Inspect(duplicateKeySfoPath);
    Check("PS4 PARAM.SFO warns about duplicate keys and keeps GetValue deterministic",
        duplicateKeySfoReport.Warnings.Any(w => w.Contains("Duplicate SFO key", StringComparison.Ordinal)) &&
        duplicateKeySfoReport.GetValue("TITLE") == "LEGO Test");

    byte[] invalidUtf8Sfo = (byte[])sfoFixture.Clone();
    invalidUtf8Sfo[sfoDataTable] = 0xFF;
    string invalidUtf8SfoPath = Path.Combine(temp, "PARAM-invalid-utf8.SFO");
    File.WriteAllBytes(invalidUtf8SfoPath, invalidUtf8Sfo);
    bool invalidUtf8SfoRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(invalidUtf8SfoPath); }
    catch (InvalidDataException ex) { invalidUtf8SfoRejected = ex.Message.Contains("UTF-8", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects malformed UTF-8 string values instead of silently replacing bytes",
        invalidUtf8SfoRejected);

    byte[] unterminatedStringSfo = (byte[])sfoFixture.Clone();
    unterminatedStringSfo[sfoDataTable + sfoTitle.Length - 1] = (byte)'!';
    string unterminatedStringSfoPath = Path.Combine(temp, "PARAM-unterminated-string.SFO");
    File.WriteAllBytes(unterminatedStringSfoPath, unterminatedStringSfo);
    bool unterminatedStringRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(unterminatedStringSfoPath); }
    catch (InvalidDataException ex) { unterminatedStringRejected = ex.Message.Contains("terminal NUL", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects string values without a terminal NUL byte",
        unterminatedStringRejected);

    byte[] embeddedNullStringSfo = (byte[])sfoFixture.Clone();
    embeddedNullStringSfo[sfoDataTable + 2] = 0;
    string embeddedNullStringSfoPath = Path.Combine(temp, "PARAM-embedded-null-string.SFO");
    File.WriteAllBytes(embeddedNullStringSfoPath, embeddedNullStringSfo);
    bool embeddedNullStringRejected = false;
    try { _ = new Ps4SfoInspector().Inspect(embeddedNullStringSfoPath); }
    catch (InvalidDataException ex) { embeddedNullStringRejected = ex.Message.Contains("embedded NUL", StringComparison.OrdinalIgnoreCase); }
    Check("PS4 PARAM.SFO rejects embedded NUL bytes before the terminal byte",
        embeddedNullStringRejected);

    using (var preCancelledPkg = new CancellationTokenSource())
    {
        preCancelledPkg.Cancel();
        bool observed = false;
        try { _ = new Ps4PkgHeaderInspector().Inspect(Path.Combine(temp, "not-opened.pkg"), preCancelledPkg.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("PS4 PKG inspection observes cancellation before opening the source", observed);
    }

    // PS4 PKG header inspection uses a synthetic package: no game content is needed.
    string syntheticPkg = Path.Combine(temp, "synthetic-ps4.pkg");
    byte[] pkgHeader = new byte[0x3000];
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x00), 0x7F434E54);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x04), 0x81000001);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x0C), 3);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x10), 2);
    BinaryPrimitives.WriteUInt16BigEndian(pkgHeader.AsSpan(0x14), 1);
    BinaryPrimitives.WriteUInt16BigEndian(pkgHeader.AsSpan(0x16), 2);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x18), 0x1000);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x20), 0x1100);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x28), 0x100);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x30), 0x1800);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x38), 0x200);
    Encoding.ASCII.GetBytes("UP0000-CUSA00000_00-SYNTHETICPKG0000").CopyTo(pkgHeader, 0x40);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x70), 0xF);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x74), 0x1A);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x404), 1);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x410), 0x2000);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x418), 0x1000);
    BinaryPrimitives.WriteUInt64BigEndian(pkgHeader.AsSpan(0x430), 0x3000);
    // Public PKG entry-table records are 0x20-byte big-endian structures.
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1000), 0x1000); // param.sfo
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1010), 0x1200);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1014), 0x80);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1020), 0x0401); // license.info
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1028), 0x80000000); // encrypted
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1030), 0x1300);
    BinaryPrimitives.WriteUInt32BigEndian(pkgHeader.AsSpan(0x1034), 0x40);
    File.WriteAllBytes(syntheticPkg, pkgHeader);
    Ps4PkgHeaderReport pkgReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG header recognizes big-endian magic and content ID",
        pkgReport.PackageType == 0x81000001 && pkgReport.ContentId.StartsWith("UP0000-CUSA00000", StringComparison.Ordinal));
    Check("PS4 PKG header reads bounded entry/body/PFS ranges",
        pkgReport.FileCount == 3 && pkgReport.EntryCount == 2 &&
        pkgReport.ScEntryCount == 1 && pkgReport.EntryCountMirror == 2 &&
        pkgReport.EntryTableOffset == 0x1000 && pkgReport.BodyOffset == 0x1100 &&
        pkgReport.ContentOffset == 0x1800 && pkgReport.ContentSize == 0x200 &&
        pkgReport.PfsImageOffset == 0x2000 && pkgReport.PfsImageSize == 0x1000 &&
        pkgReport.Warnings.Count == 0);
    Check("PS4 PKG header exposes special-content and mirrored entry counts",
        pkgReport.ScEntryCount == 1 && pkgReport.EntryCountMirror == pkgReport.EntryCount);
    Check("PS4 PKG entry table maps known metadata IDs and counts encrypted entries",
        pkgReport.EntryPreview.Count == 2 &&
        pkgReport.EntryPreview[0].KnownName == "param.sfo" &&
        pkgReport.EntryPreview[1].KnownName == "license.info" &&
        pkgReport.EncryptedEntryCount == 1 &&
        pkgReport.InvalidEntryRangeCount == 0);
    Check("PS4 PKG inspection explicitly avoids claiming encrypted PFS extraction",
        pkgReport.Assessment.Contains("does not unlock or extract", StringComparison.Ordinal));

    byte[] expandedKnownEntriesPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(expandedKnownEntriesPkg.AsSpan(0x10), 3);
    BinaryPrimitives.WriteUInt16BigEndian(expandedKnownEntriesPkg.AsSpan(0x16), 3);
    BinaryPrimitives.WriteUInt32BigEndian(expandedKnownEntriesPkg.AsSpan(0x1040), 0x1008);
    BinaryPrimitives.WriteUInt32BigEndian(expandedKnownEntriesPkg.AsSpan(0x1050), 0x1400);
    BinaryPrimitives.WriteUInt32BigEndian(expandedKnownEntriesPkg.AsSpan(0x1054), 0x20);
    string expandedKnownEntriesPath = Path.Combine(temp, "expanded-known-entries.pkg");
    File.WriteAllBytes(expandedKnownEntriesPath, expandedKnownEntriesPkg);
    Ps4PkgHeaderReport expandedKnownEntriesReport = new Ps4PkgHeaderInspector().Inspect(expandedKnownEntriesPath);
    Check("PS4 PKG inspector labels additional app PlayGo entry IDs",
        expandedKnownEntriesReport.EntryPreview.Count == 3 &&
        expandedKnownEntriesReport.EntryPreview[2].KnownName == "app/playgo-chunk.dat");

    byte[] paramPayload = Enumerable.Range(0, 0x80).Select(value => (byte)(value * 3)).ToArray();
    byte[] playGoPayload = Enumerable.Range(0, 0x20).Select(value => (byte)(255 - value)).ToArray();
    paramPayload.CopyTo(expandedKnownEntriesPkg, 0x1200);
    Enumerable.Range(0, 0x40).Select(value => (byte)(0xA0 + value))
        .ToArray().CopyTo(expandedKnownEntriesPkg, 0x1300);
    playGoPayload.CopyTo(expandedKnownEntriesPkg, 0x1400);
    File.WriteAllBytes(expandedKnownEntriesPath, expandedKnownEntriesPkg);
    IReadOnlyList<Ps4PkgEntryReport> enumeratedPkgEntries =
        new Ps4PkgHeaderInspector().ReadEntries(expandedKnownEntriesPath);
    Check("PS4 PKG entry enumeration returns every validated table record",
        enumeratedPkgEntries.Count == 3 &&
        enumeratedPkgEntries[2].KnownName == "app/playgo-chunk.dat");

    string pkgMetadataOutput = Path.Combine(temp, "pkg-metadata-output");
    Ps4PkgMetadataExtractionResult metadataExtraction =
        new Ps4PkgUnencryptedMetadataExtractor().Extract(
            expandedKnownEntriesPath, pkgMetadataOutput);
    Check("PS4 PKG metadata extraction copies only allowlisted plaintext entries",
        metadataExtraction.Report.ExtractedEntries.Count == 2 &&
        metadataExtraction.Report.SkippedEntries.Count == 1 &&
        metadataExtraction.Report.SkippedEntries[0].Reason.Contains("encrypted", StringComparison.OrdinalIgnoreCase) &&
        File.ReadAllBytes(Path.Combine(pkgMetadataOutput, "param.sfo")).SequenceEqual(paramPayload) &&
        File.ReadAllBytes(Path.Combine(pkgMetadataOutput, "app", "playgo-chunk.dat")).SequenceEqual(playGoPayload) &&
        !File.Exists(Path.Combine(pkgMetadataOutput, "license.info")));
    Check("PS4 PKG metadata extraction records SHA-256 and a portable extraction report",
        metadataExtraction.Report.ExtractedEntries.Single(entry => entry.RelativePath == "param.sfo").Sha256 ==
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(paramPayload)) &&
        File.Exists(metadataExtraction.ReportPath) &&
        !File.ReadAllText(metadataExtraction.ReportPath).Contains(temp, StringComparison.OrdinalIgnoreCase) &&
        metadataExtraction.Report.EntriesExamined == 3);

    using (var cancelledPkgMetadata = new CancellationTokenSource())
    {
        cancelledPkgMetadata.Cancel();
        string cancelledOutput = Path.Combine(temp, "cancelled-pkg-metadata");
        bool cancellationObserved = false;
        try
        {
            new Ps4PkgUnencryptedMetadataExtractor().Extract(
                expandedKnownEntriesPath, cancelledOutput, cancelledPkgMetadata.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("PS4 PKG metadata extraction honors pre-cancelled tokens without creating output",
            cancellationObserved && !Directory.Exists(cancelledOutput));
    }

    byte[] invalidExtractionPkg = (byte[])expandedKnownEntriesPkg.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(invalidExtractionPkg.AsSpan(0x1010), 0x2FF0);
    string invalidExtractionPath = Path.Combine(temp, "invalid-extraction.pkg");
    File.WriteAllBytes(invalidExtractionPath, invalidExtractionPkg);
    string invalidExtractionOutput = Path.Combine(temp, "invalid-extraction-output");
    bool invalidExtractionRejected = false;
    try
    {
        new Ps4PkgUnencryptedMetadataExtractor().Extract(
            invalidExtractionPath, invalidExtractionOutput);
    }
    catch (InvalidDataException) { invalidExtractionRejected = true; }
    Check("PS4 PKG metadata extraction rejects invalid payload ranges before creating output",
        invalidExtractionRejected && !Directory.Exists(invalidExtractionOutput));

    byte[] duplicateMetadataEntryPkg = (byte[])expandedKnownEntriesPkg.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(duplicateMetadataEntryPkg.AsSpan(0x1040), 0x1000);
    string duplicateMetadataEntryPath = Path.Combine(temp, "duplicate-metadata-entry.pkg");
    File.WriteAllBytes(duplicateMetadataEntryPath, duplicateMetadataEntryPkg);
    string duplicateMetadataOutput = Path.Combine(temp, "duplicate-metadata-output");
    bool duplicateMetadataPathRejected = false;
    try
    {
        new Ps4PkgUnencryptedMetadataExtractor().Extract(
            duplicateMetadataEntryPath, duplicateMetadataOutput);
    }
    catch (InvalidDataException) { duplicateMetadataPathRejected = true; }
    Check("PS4 PKG metadata extraction rejects duplicate allowlisted output paths without publishing files",
        duplicateMetadataPathRejected &&
        Directory.Exists(duplicateMetadataOutput) &&
        !Directory.EnumerateFileSystemEntries(duplicateMetadataOutput).Any());

    string nonEmptyPkgOutput = Path.Combine(temp, "non-empty-pkg-output");
    Directory.CreateDirectory(nonEmptyPkgOutput);
    string preservedOutputFile = Path.Combine(nonEmptyPkgOutput, "keep.txt");
    File.WriteAllText(preservedOutputFile, "preserve");
    bool nonEmptyPkgOutputRejected = false;
    try
    {
        new Ps4PkgUnencryptedMetadataExtractor().Extract(
            expandedKnownEntriesPath, nonEmptyPkgOutput);
    }
    catch (IOException) { nonEmptyPkgOutputRejected = true; }
    Check("PS4 PKG metadata extraction refuses to overwrite a non-empty output folder",
        nonEmptyPkgOutputRejected && File.ReadAllText(preservedOutputFile) == "preserve");

    byte[] mismatchedEntryCountPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt16BigEndian(mismatchedEntryCountPkg.AsSpan(0x16), 7);
    string mismatchedEntryCountPath = Path.Combine(temp, "mismatched-entry-count.pkg");
    File.WriteAllBytes(mismatchedEntryCountPath, mismatchedEntryCountPkg);
    Ps4PkgHeaderReport mismatchedEntryCountReport = new Ps4PkgHeaderInspector().Inspect(mismatchedEntryCountPath);
    Check("PS4 PKG inspector warns when the secondary entry count disagrees with the primary count",
        mismatchedEntryCountReport.Warnings.Any(w => w.Contains("secondary 16-bit entry-count", StringComparison.OrdinalIgnoreCase)));

    string minimumPkg = Path.Combine(temp, "minimum-header.pkg");
    byte[] minimumHeader = new byte[0x5A0];
    BinaryPrimitives.WriteUInt32BigEndian(minimumHeader.AsSpan(0x00), 0x7F434E54);
    BinaryPrimitives.WriteUInt32BigEndian(minimumHeader.AsSpan(0x04), 0x81000001);
    Encoding.ASCII.GetBytes("UP0000-CUSA00000_00-SYNTHETICPKG0000").CopyTo(minimumHeader, 0x40);
    BinaryPrimitives.WriteUInt64BigEndian(minimumHeader.AsSpan(0x430), 0x5A0);
    File.WriteAllBytes(minimumPkg, minimumHeader);
    Ps4PkgHeaderReport minimumReport = new Ps4PkgHeaderInspector().Inspect(minimumPkg);
    Check("PS4 PKG inspector accepts the documented 0x5A0-byte minimum header",
        minimumReport.ActualPackageSize == 0x5A0 &&
        minimumReport.DeclaredPackageSize == 0x5A0 &&
        minimumReport.Warnings.Count == 0);

    string badMagicPkg = Path.Combine(temp, "bad-magic.pkg");
    byte[] badMagic = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(badMagic.AsSpan(0x00), 0x12345678);
    File.WriteAllBytes(badMagicPkg, badMagic);
    bool badMagicRejected = false;
    try { _ = new Ps4PkgHeaderInspector().Inspect(badMagicPkg); }
    catch (InvalidDataException) { badMagicRejected = true; }
    Check("PS4 PKG inspector rejects unknown magic", badMagicRejected);

    string truncatedPkg = Path.Combine(temp, "truncated.pkg");
    File.WriteAllBytes(truncatedPkg, new byte[0x200]);
    bool truncatedRejected = false;
    try { _ = new Ps4PkgHeaderInspector().Inspect(truncatedPkg); }
    catch (InvalidDataException) { truncatedRejected = true; }
    Check("PS4 PKG inspector rejects truncated headers", truncatedRejected);


    string pkgGameFolder = Path.Combine(temp, "Ps4PkgGame");
    Directory.CreateDirectory(pkgGameFolder);
    File.Copy(syntheticPkg, Path.Combine(pkgGameFolder, "game.pkg"));
    File.Copy(syntheticSfo, Path.Combine(pkgGameFolder, "PARAM.SFO"));
    File.Copy(malformedSfoPath, Path.Combine(pkgGameFolder, "broken.SFO"));
    TtGamesGameAnalysisReport pkgGameReport = await new TtGamesGameAnalyzer().AnalyzeAsync(pkgGameFolder);
    Check("TT Games game analysis inventories and inspects PS4 PKG headers",
        pkgGameReport.Ps4Packages?.Count == 1 &&
        pkgGameReport.Ps4Packages[0].ContentId.StartsWith("UP0000-CUSA00000", StringComparison.Ordinal) &&
        pkgGameReport.RecognizedTypes.Any(x => x.Extension == ".PKG"));
    Check("TT Games game analysis includes readable standalone PARAM.SFO metadata",
        pkgGameReport.Ps4Metadata?.Count == 1 &&
        pkgGameReport.Ps4Metadata[0].GetValue("TITLE") == "LEGO Test" &&
        pkgGameReport.Warnings.Any(w => w.Contains("broken.SFO", StringComparison.Ordinal)) &&
        TtGamesGameAnalyzer.BuildSummary(pkgGameReport).Contains("CUSA00000", StringComparison.Ordinal));

    string ambiguousPkgGameFolder = Path.Combine(temp, "AmbiguousPs4PkgGame");
    Directory.CreateDirectory(ambiguousPkgGameFolder);
    File.Copy(syntheticPkg, Path.Combine(ambiguousPkgGameFolder, "game-a.pkg"));
    File.Copy(syntheticPkg, Path.Combine(ambiguousPkgGameFolder, "game-b.pkg"));
    File.Copy(syntheticSfo, Path.Combine(ambiguousPkgGameFolder, "PARAM.SFO"));
    TtGamesGameAnalysisReport ambiguousPkgGameReport =
        await new TtGamesGameAnalyzer().AnalyzeAsync(ambiguousPkgGameFolder);
    Check("TT Games analysis does not pair one adjacent SFO with multiple PKGs by proximity",
        ambiguousPkgGameReport.Ps4MetadataCorrelations?.Count == 0 &&
        ambiguousPkgGameReport.Warnings.Count(w =>
            w.Contains("metadata correlation", StringComparison.OrdinalIgnoreCase) &&
            w.Contains("ambiguous", StringComparison.OrdinalIgnoreCase)) == 2);

    byte[] outOfRangeContentPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt64BigEndian(outOfRangeContentPkg.AsSpan(0x38), 0x5000);
    File.WriteAllBytes(syntheticPkg, outOfRangeContentPkg);
    Ps4PkgHeaderReport outOfRangeContentReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector reports out-of-bounds content metadata without reading payload",
        outOfRangeContentReport.Warnings.Any(w => w.Contains("content range", StringComparison.OrdinalIgnoreCase)));

    byte[] outOfRangePkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt64BigEndian(outOfRangePkg.AsSpan(0x418), 0x5000);
    File.WriteAllBytes(syntheticPkg, outOfRangePkg);
    Ps4PkgHeaderReport outOfRangeReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector reports out-of-bounds PFS metadata without reading payload",
        outOfRangeReport.Warnings.Any(w => w.Contains("PFS image range", StringComparison.Ordinal)));

    byte[] overlappingEntryTablePkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(overlappingEntryTablePkg.AsSpan(0x18), 0x100);
    File.WriteAllBytes(syntheticPkg, overlappingEntryTablePkg);
    Ps4PkgHeaderReport overlappingEntryTableReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector refuses to parse entry records overlapping the fixed header",
        overlappingEntryTableReport.EntryPreview.Count == 0 &&
        overlappingEntryTableReport.Warnings.Any(w => w.Contains("overlaps the fixed", StringComparison.OrdinalIgnoreCase)));

    byte[] headerOverlappingEntryPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(headerOverlappingEntryPkg.AsSpan(0x1010), 0x100);
    BinaryPrimitives.WriteUInt32BigEndian(headerOverlappingEntryPkg.AsSpan(0x1014), 0x40);
    File.WriteAllBytes(syntheticPkg, headerOverlappingEntryPkg);
    Ps4PkgHeaderReport headerOverlappingEntryReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector flags entry payloads overlapping the fixed header",
        headerOverlappingEntryReport.InvalidEntryRangeCount == 1 &&
        headerOverlappingEntryReport.Warnings.Any(w => w.Contains("overlap fixed header/entry-table", StringComparison.OrdinalIgnoreCase)));

    byte[] tableOverlappingEntryPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(tableOverlappingEntryPkg.AsSpan(0x1010), 0x1000);
    BinaryPrimitives.WriteUInt32BigEndian(tableOverlappingEntryPkg.AsSpan(0x1014), 0x40);
    File.WriteAllBytes(syntheticPkg, tableOverlappingEntryPkg);
    Ps4PkgHeaderReport tableOverlappingEntryReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector flags entry payloads overlapping the entry table",
        tableOverlappingEntryReport.InvalidEntryRangeCount == 1 &&
        tableOverlappingEntryReport.Warnings.Any(w => w.Contains("overlap fixed header/entry-table", StringComparison.OrdinalIgnoreCase)));

    byte[] overlappingPayloadEntriesPkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(overlappingPayloadEntriesPkg.AsSpan(0x1030), 0x1240);
    BinaryPrimitives.WriteUInt32BigEndian(overlappingPayloadEntriesPkg.AsSpan(0x1034), 0x40);
    File.WriteAllBytes(syntheticPkg, overlappingPayloadEntriesPkg);
    Ps4PkgHeaderReport overlappingPayloadEntriesReport =
        new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    bool overlappingPayloadEnumerationRejected = false;
    try { _ = new Ps4PkgHeaderInspector().ReadEntries(syntheticPkg); }
    catch (InvalidDataException) { overlappingPayloadEnumerationRejected = true; }
    Check("PS4 PKG inspector detects overlapping entry payloads and blocks entry enumeration",
        overlappingPayloadEntriesReport.InvalidEntryRangeCount == 1 &&
        overlappingPayloadEntriesReport.Warnings.Any(w =>
            w.Contains("overlap another entry payload", StringComparison.OrdinalIgnoreCase)) &&
        overlappingPayloadEnumerationRejected);

    byte[] badEntryRangePkg = (byte[])pkgHeader.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(badEntryRangePkg.AsSpan(0x1010), 0x2F00);
    BinaryPrimitives.WriteUInt32BigEndian(badEntryRangePkg.AsSpan(0x1014), 0x300);
    File.WriteAllBytes(syntheticPkg, badEntryRangePkg);
    Ps4PkgHeaderReport badEntryReport = new Ps4PkgHeaderInspector().Inspect(syntheticPkg);
    Check("PS4 PKG inspector flags entry payloads that exceed package bounds",
        badEntryReport.InvalidEntryRangeCount == 1 &&
        badEntryReport.Warnings.Any(w => w.Contains("entry data range", StringComparison.Ordinal)));

    var identity = Matrix4x4.Identity;
    var validSkin = new SkeletalMeshData(
        new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
        new[] { new SkeletonJoint("root", -1, identity), new SkeletonJoint("arm", 0, identity) },
        new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(0, 1f) },
            new[] { new BoneWeight(0, 0.25f), new BoneWeight(1, 0.75f) },
            new[] { new BoneWeight(1, 1f) }
        },
        new[] { 0, 1, 2 });
    var skinReport = new SkeletalMeshDataValidator().Validate(validSkin);
    Check("Neutral skeletal mesh validates hierarchy, normalized weights and triangle indices",
        skinReport.VertexCount == 3 && skinReport.JointCount == 2 &&
        skinReport.TriangleCount == 1 && skinReport.MaximumInfluencesPerVertex == 2);

    using (var cancelledMeshValidation = new CancellationTokenSource())
    {
        cancelledMeshValidation.Cancel();
        bool observed = false;
        try { new SkeletalMeshDataValidator().Validate(validSkin, cancelledMeshValidation.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Skeletal mesh validation observes cancellation before traversing mesh data", observed);
    }
    Check("Neutral skeletal mesh reports proprietary decoding and target packing limitations",
        skinReport.Warnings.Any(w => w.Contains("proprietary source decoding", StringComparison.OrdinalIgnoreCase)));

    bool badWeightsRejected = false;
    try
    {
        var bad = validSkin with { VertexWeights = new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(0, 0.5f) }, validSkin.VertexWeights[1], validSkin.VertexWeights[2]
        }};
        new SkeletalMeshDataValidator().Validate(bad);
    }
    catch (InvalidDataException) { badWeightsRejected = true; }
    Check("Neutral skeletal mesh rejects non-normalized vertex weights", badWeightsRejected);

    bool hierarchyCycleRejected = false;
    try
    {
        var cyclic = validSkin with { Joints = new[]
        {
            new SkeletonJoint("root", 1, identity), new SkeletonJoint("arm", 0, identity)
        }};
        new SkeletalMeshDataValidator().Validate(cyclic);
    }
    catch (InvalidDataException) { hierarchyCycleRejected = true; }
    Check("Neutral skeletal mesh rejects cyclic joint hierarchies", hierarchyCycleRejected);

    bool invalidJointRejected = false;
    try
    {
        var badJointReferenceSkin = validSkin with { VertexWeights = new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(7, 1f) }, validSkin.VertexWeights[1], validSkin.VertexWeights[2]
        }};
        new SkeletalMeshDataValidator().Validate(badJointReferenceSkin);
    }
    catch (InvalidDataException) { invalidJointRejected = true; }
    Check("Neutral skeletal mesh rejects out-of-range joint references", invalidJointRejected);

    bool invalidTriangleRejected = false;
    try
    {
        var badTriangleIndexSkin = validSkin with { TriangleIndices = new[] { 0, 1, 9 } };
        new SkeletalMeshDataValidator().Validate(badTriangleIndexSkin);
    }
    catch (InvalidDataException) { invalidTriangleRejected = true; }
    Check("Neutral skeletal mesh rejects out-of-range triangle indices", invalidTriangleRejected);

    bool nonFiniteTransformRejected = false;
    try
    {
        var badInverseBindSkin = validSkin with { Joints = new[]
        {
            new SkeletonJoint("root", -1, new Matrix4x4(float.NaN, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)),
            validSkin.Joints[1]
        }};
        new SkeletalMeshDataValidator().Validate(badInverseBindSkin);
    }
    catch (InvalidDataException) { nonFiniteTransformRejected = true; }
    Check("Neutral skeletal mesh rejects non-finite inverse bind matrices", nonFiniteTransformRejected);


    string skeletalInterchangePath = Path.Combine(temp, "skeletal-interchange.json");
    var skeletalFileService = new SkeletalInterchangeFileService();
    var animationForInterchange = new SkeletalAnimationClip("walk", 1f, new[]
    {
        new JointAnimationTrack(0, new[]
        {
            new JointTransformKeyframe(0f, Vector3.Zero, System.Numerics.Quaternion.Identity, Vector3.One),
            new JointTransformKeyframe(1f, Vector3.UnitX, System.Numerics.Quaternion.Identity, Vector3.One)
        })
    });
    skeletalFileService.Save(skeletalInterchangePath, validSkin, animationForInterchange);
    SkeletalInterchangeLoadResult skeletalRoundTrip = skeletalFileService.Load(skeletalInterchangePath);
    Check("Skeletal interchange round-trips mesh, inverse-bind matrices and animation",
        skeletalRoundTrip.MeshReport.VertexCount == 3 &&
        skeletalRoundTrip.MeshReport.JointCount == 2 &&
        skeletalRoundTrip.AnimationReport?.KeyframeCount == 2 &&
        skeletalRoundTrip.Document.Mesh.Joints[1].InverseBindMatrix == Matrix4x4.Identity &&
        skeletalRoundTrip.Document.Mesh.Positions[1] == Vector3.UnitX);

    using (var preCancelledSkeletalLoad = new CancellationTokenSource())
    {
        preCancelledSkeletalLoad.Cancel();
        bool observed = false;
        try { skeletalFileService.Load(skeletalInterchangePath, preCancelledSkeletalLoad.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Skeletal interchange loading observes cancellation before opening the source", observed);
    }

    string cancelledSkeletalOutput = Path.Combine(temp, "cancelled-skeletal-output.psskel.json");
    using (var preCancelledSkeletalSave = new CancellationTokenSource())
    {
        preCancelledSkeletalSave.Cancel();
        bool observed = false;
        try { skeletalFileService.Save(cancelledSkeletalOutput, validSkin, cancellationToken: preCancelledSkeletalSave.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Skeletal interchange saving observes cancellation before publishing output",
            observed && !File.Exists(cancelledSkeletalOutput));
    }

    string skeletalJson = File.ReadAllText(skeletalInterchangePath);
    File.WriteAllText(skeletalInterchangePath,
        skeletalJson.Replace(SkeletalInterchangeFileService.CurrentSchema, "Unsupported.Schema", StringComparison.Ordinal));
    bool unsupportedSkeletalSchemaRejected = false;
    try { skeletalFileService.Load(skeletalInterchangePath); }
    catch (InvalidDataException) { unsupportedSkeletalSchemaRejected = true; }
    Check("Skeletal interchange rejects unsupported schema versions", unsupportedSkeletalSchemaRejected);

    skeletalFileService.Save(skeletalInterchangePath, validSkin);
    File.WriteAllText(skeletalInterchangePath, "{ malformed json");
    bool malformedSkeletalJsonRejected = false;
    try { skeletalFileService.Load(skeletalInterchangePath); }
    catch (InvalidDataException) { malformedSkeletalJsonRejected = true; }
    Check("Skeletal interchange rejects malformed JSON", malformedSkeletalJsonRejected);

    var animationKeyA = new JointTransformKeyframe(0f, Vector3.Zero, System.Numerics.Quaternion.Identity, Vector3.One);
    var animationKeyB = new JointTransformKeyframe(1f, Vector3.UnitX, System.Numerics.Quaternion.Identity, Vector3.One);
    var validAnimation = new SkeletalAnimationClip("walk", 1f, new[]
    {
        new JointAnimationTrack(0, new[] { animationKeyA, animationKeyB }),
        new JointAnimationTrack(1, new[] { animationKeyA })
    });
    var animationReport = new SkeletalAnimationDataValidator().Validate(validAnimation, 2);
    Check("Neutral skeletal animation validates tracks and transform keyframes",
        animationReport.TrackCount == 2 && animationReport.KeyframeCount == 3);

    using (var cancelledAnimationValidation = new CancellationTokenSource())
    {
        cancelledAnimationValidation.Cancel();
        bool observed = false;
        try { new SkeletalAnimationDataValidator().Validate(validAnimation, 2, cancelledAnimationValidation.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Skeletal animation validation observes cancellation before traversing keyframes", observed);
    }
    Check("Neutral skeletal animation reports proprietary decode and export limitations",
        animationReport.Warnings.Any(w => w.Contains("proprietary PS4 animation decoding", StringComparison.OrdinalIgnoreCase)));

    bool animationTimeRejected = false;
    try
    {
        var malformedAnimation = validAnimation with
        {
            Tracks = new[] { new JointAnimationTrack(0, new[] { animationKeyB, animationKeyA }) }
        };
        new SkeletalAnimationDataValidator().Validate(malformedAnimation, 2);
    }
    catch (InvalidDataException) { animationTimeRejected = true; }
    Check("Neutral skeletal animation rejects unordered keyframe times", animationTimeRejected);

    bool animationJointRejected = false;
    try
    {
        var malformedAnimation = validAnimation with
        {
            Tracks = new[] { new JointAnimationTrack(4, new[] { animationKeyA }) }
        };
        new SkeletalAnimationDataValidator().Validate(malformedAnimation, 2);
    }
    catch (InvalidDataException) { animationJointRejected = true; }
    Check("Neutral skeletal animation rejects unknown joint indices", animationJointRejected);

    bool animationQuaternionRejected = false;
    try
    {
        var malformedAnimation = validAnimation with
        {
            Tracks = new[] { new JointAnimationTrack(0, new[]
            {
                new JointTransformKeyframe(0f, Vector3.Zero, new System.Numerics.Quaternion(0, 0, 0, 2), Vector3.One)
            })}
        };
        new SkeletalAnimationDataValidator().Validate(malformedAnimation, 2);
    }
    catch (InvalidDataException) { animationQuaternionRejected = true; }
    Check("Neutral skeletal animation rejects non-normalized quaternions", animationQuaternionRejected);

    bool animationDuplicateTrackRejected = false;
    try
    {
        var malformedAnimation = validAnimation with
        {
            Tracks = new[]
            {
                new JointAnimationTrack(0, new[] { animationKeyA }),
                new JointAnimationTrack(0, new[] { animationKeyB })
            }
        };
        new SkeletalAnimationDataValidator().Validate(malformedAnimation, 2);
    }
    catch (InvalidDataException) { animationDuplicateTrackRejected = true; }
    Check("Neutral skeletal animation rejects duplicate joint tracks", animationDuplicateTrackRejected);

    bool animationZeroScaleRejected = false;
    try
    {
        var malformedAnimation = validAnimation with
        {
            Tracks = new[] { new JointAnimationTrack(0, new[]
            {
                new JointTransformKeyframe(0f, Vector3.Zero, System.Numerics.Quaternion.Identity, new Vector3(1, 0, 1))
            })}
        };
        new SkeletalAnimationDataValidator().Validate(malformedAnimation, 2);
    }
    catch (InvalidDataException) { animationZeroScaleRejected = true; }
    Check("Neutral skeletal animation rejects zero scale components", animationZeroScaleRejected);

    var coordinateConversion = new CoordinateSystemConversionService();
    var identityCoordinateResult = coordinateConversion.Convert(
        validSkin, new MeshCoordinateTransform());
    Check("Skeletal coordinate conversion preserves data under the identity transform",
        identityCoordinateResult.Mesh.Positions.SequenceEqual(validSkin.Positions) &&
        identityCoordinateResult.Mesh.TriangleIndices.SequenceEqual(validSkin.TriangleIndices) &&
        identityCoordinateResult.Mesh.VertexWeights.SelectMany(weights => weights)
            .SequenceEqual(validSkin.VertexWeights.SelectMany(weights => weights)) &&
        identityCoordinateResult.Mesh.Joints.Select(joint => joint.InverseBindMatrix)
            .SequenceEqual(validSkin.Joints.Select(joint => joint.InverseBindMatrix)));

    var reflectedCoordinateResult = coordinateConversion.Convert(
        validSkin, new MeshCoordinateTransform(Scale: 2, FlipX: true));
    Check("Skeletal coordinate conversion scales and reflects positions and reverses triangle winding",
        reflectedCoordinateResult.Mesh.Positions[1] == new Vector3(-2, 0, 0) &&
        reflectedCoordinateResult.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 2, 1 }) &&
        reflectedCoordinateResult.Mesh.VertexWeights.SelectMany(weights => weights)
            .SequenceEqual(validSkin.VertexWeights.SelectMany(weights => weights)));

    var orientedSkin = validSkin with
    {
        Normals = Enumerable.Repeat(Vector3.UnitZ, 3).ToArray(),
        Tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 3).ToArray(),
        TextureCoordinates = new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY }
    };
    SkeletalMeshData convertedOrientedSkin = coordinateConversion.Convert(
        orientedSkin, new MeshCoordinateTransform(Scale: 2, FlipX: true)).Mesh;
    Check("Skeletal coordinate conversion preserves UVs and transforms normal/tangent orientation",
        convertedOrientedSkin.Normals!.SequenceEqual(Enumerable.Repeat(Vector3.UnitZ, 3)) &&
        convertedOrientedSkin.Tangents!.All(tangent =>
            tangent.X == -1f && tangent.Y == 0f && tangent.Z == 0f && tangent.W == -1f) &&
        convertedOrientedSkin.TextureCoordinates!.SequenceEqual(orientedSkin.TextureCoordinates!));

    var translatedBindSkin = validSkin with
    {
        Joints = new[]
        {
            validSkin.Joints[0] with { InverseBindMatrix = Matrix4x4.CreateTranslation(1, 2, 3) },
            validSkin.Joints[1]
        }
    };
    var convertedBindSkin = coordinateConversion.Convert(
        translatedBindSkin, new MeshCoordinateTransform(Scale: 2));
    Check("Skeletal coordinate conversion scales inverse-bind translation consistently",
        convertedBindSkin.Mesh.Joints[0].InverseBindMatrix ==
            Matrix4x4.CreateTranslation(2, 4, 6));

    var rotationKey = new JointTransformKeyframe(
        0f, Vector3.UnitX,
        System.Numerics.Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
        Vector3.One);
    var coordinateAnimation = new SkeletalAnimationClip("coordinate-test", 1f, new[]
    {
        new JointAnimationTrack(0, new[] { rotationKey })
    });
    var convertedAnimationResult = coordinateConversion.Convert(
        validSkin, new MeshCoordinateTransform(Scale: 2, FlipX: true),
        coordinateAnimation);
    JointTransformKeyframe convertedKey =
        convertedAnimationResult.Animation!.Tracks[0].Keyframes[0];
    Check("Skeletal coordinate conversion transforms animation translation and reflected rotation",
        convertedKey.Translation == new Vector3(-2, 0, 0) &&
        Math.Abs(convertedKey.Rotation.Z + rotationKey.Rotation.Z) < 0.001f &&
        Math.Abs(convertedKey.Rotation.W - rotationKey.Rotation.W) < 0.001f);

    bool skeletalTextureFlipRejected = false;
    try
    {
        coordinateConversion.Convert(
            validSkin, new MeshCoordinateTransform(FlipTextureV: true));
    }
    catch (ArgumentException) { skeletalTextureFlipRejected = true; }
    Check("Skeletal coordinate conversion rejects texture-only V flipping",
        skeletalTextureFlipRejected);

    using (var preCancelledSkeletalConversion = new CancellationTokenSource())
    {
        preCancelledSkeletalConversion.Cancel();
        bool observed = false;
        try
        {
            coordinateConversion.Convert(
                validSkin, new MeshCoordinateTransform(),
                cancellationToken: preCancelledSkeletalConversion.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("Skeletal coordinate conversion observes cancellation before processing",
            observed);
    }

    bool underflowingCoordinateScaleRejected = false;
    try
    {
        coordinateConversion.Convert(
            validSkin, new MeshCoordinateTransform(Scale: 1e-50));
    }
    catch (InvalidOperationException) { underflowingCoordinateScaleRejected = true; }
    Check("Skeletal coordinate conversion rejects scales that underflow at 32-bit precision",
        underflowingCoordinateScaleRejected);

    var unorderedSkeleton = new[]
    {
        new SkeletonJoint("hand", 2, Matrix4x4.Identity),
        new SkeletonJoint("root", -1, Matrix4x4.Identity),
        new SkeletonJoint("arm", 1, Matrix4x4.Identity),
        new SkeletonJoint("leg", 1, Matrix4x4.Identity)
    };
    var hierarchyPlan = new SkeletonHierarchyPlanner().CreatePlan(unorderedSkeleton);
    Check("Skeleton planner creates parent-before-child order and remaps parent indices",
        hierarchyPlan.OrderedJoints[0].Name == "root" &&
        hierarchyPlan.OrderedJoints[1].Name == "arm" &&
        hierarchyPlan.OrderedJoints[2].Name == "leg" &&
        hierarchyPlan.OrderedJoints[3].Name == "hand" &&
        hierarchyPlan.OrderedJoints[3].ParentIndex == 1 &&
        hierarchyPlan.SourceToTargetJointMap[0] == 3);
    var repeatedHierarchyPlan = new SkeletonHierarchyPlanner().CreatePlan(unorderedSkeleton);
    Check("Skeleton planner produces deterministic sibling ordering",
        hierarchyPlan.TargetToSourceJointMap.SequenceEqual(repeatedHierarchyPlan.TargetToSourceJointMap));

    bool plannerMultipleRootsRejected = false;
    try
    {
        new SkeletonHierarchyPlanner().CreatePlan(new[]
        {
            new SkeletonJoint("rootA", -1, Matrix4x4.Identity),
            new SkeletonJoint("rootB", -1, Matrix4x4.Identity)
        });
    }
    catch (InvalidDataException) { plannerMultipleRootsRejected = true; }
    Check("Skeleton planner rejects multiple roots", plannerMultipleRootsRejected);

    bool plannerCycleRejected = false;
    try
    {
        new SkeletonHierarchyPlanner().CreatePlan(new[]
        {
            new SkeletonJoint("root", -1, Matrix4x4.Identity),
            new SkeletonJoint("arm", 2, Matrix4x4.Identity),
            new SkeletonJoint("hand", 1, Matrix4x4.Identity)
        });
    }
    catch (InvalidDataException) { plannerCycleRejected = true; }
    Check("Skeleton planner rejects disconnected cyclic joints", plannerCycleRejected);

    var unorderedSkin = new SkeletalMeshData(
        new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
        unorderedSkeleton,
        new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(1, 1f) },
            new[] { new BoneWeight(1, 0.25f), new BoneWeight(2, 0.75f) },
            new[] { new BoneWeight(0, 1f) }
        },
        new[] { 0, 1, 2 });
    var hierarchyAnimation = new SkeletalAnimationClip("hierarchy-remap", 1f, new[]
    {
        new JointAnimationTrack(0, new[]
        {
            new JointTransformKeyframe(0f, Vector3.Zero, System.Numerics.Quaternion.Identity, Vector3.One),
            new JointTransformKeyframe(1f, Vector3.UnitX, System.Numerics.Quaternion.Identity, Vector3.One)
        }),
        new JointAnimationTrack(2, new[]
        {
            new JointTransformKeyframe(0f, Vector3.Zero, System.Numerics.Quaternion.Identity, Vector3.One)
        })
    });
    SkeletonHierarchyConversionResult hierarchyConversion =
        new SkeletonHierarchyConversionService().Convert(unorderedSkin, hierarchyAnimation);
    Check("Skeleton conversion remaps skin influences into parent-first joint order",
        hierarchyConversion.Mesh.Joints.Select(joint => joint.Name)
            .SequenceEqual(new[] { "root", "arm", "leg", "hand" }) &&
        hierarchyConversion.Mesh.VertexWeights[1]
            .Any(weight => weight.JointIndex == 1 && Math.Abs(weight.Weight - 0.75f) < 0.0001f) &&
        hierarchyConversion.Mesh.VertexWeights[2].Single().JointIndex == 3);
    Check("Skeleton conversion remaps animation tracks and preserves keyframe values",
        hierarchyConversion.Animation is not null &&
        hierarchyConversion.Animation.Tracks.Select(track => track.JointIndex)
            .SequenceEqual(new[] { 1, 3 }) &&
        hierarchyConversion.Animation.Tracks[1].Keyframes[1].Translation == Vector3.UnitX &&
        hierarchyConversion.Warnings.Any(w => w.Contains("Xbox 360", StringComparison.OrdinalIgnoreCase)));

    SkeletonHierarchyConversionResult normalizedAgain =
        new SkeletonHierarchyConversionService().Convert(
            hierarchyConversion.Mesh, hierarchyConversion.Animation);
    Check("Skeleton normalization is idempotent for hierarchy, weights and animation track indices",
        normalizedAgain.Mesh.Joints.Select(joint => joint.Name)
            .SequenceEqual(hierarchyConversion.Mesh.Joints.Select(joint => joint.Name)) &&
        normalizedAgain.Mesh.VertexWeights.SelectMany(weights => weights)
            .SequenceEqual(hierarchyConversion.Mesh.VertexWeights.SelectMany(weights => weights)) &&
        normalizedAgain.Animation?.Tracks.Select(track => track.JointIndex)
            .SequenceEqual(hierarchyConversion.Animation!.Tracks.Select(track => track.JointIndex)) == true);

    Check("Skeleton conversion leaves the caller's source mesh and animation unchanged",
        unorderedSkin.Joints.Select(joint => joint.Name)
            .SequenceEqual(new[] { "hand", "root", "arm", "leg" }) &&
        unorderedSkin.VertexWeights[1].Select(weight => weight.JointIndex)
            .SequenceEqual(new[] { 1, 2 }) &&
        hierarchyAnimation.Tracks.Select(track => track.JointIndex)
            .SequenceEqual(new[] { 0, 2 }));

    // Source asset classification is signature-led; extensions are candidate hints only.
    var sourceClassifier = new SourceAssetClassifier();
    string pngPath = Path.Combine(temp, "signature-test.png");
    byte[] validPngIhdrBytes = new byte[33];
    new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }.CopyTo(validPngIhdrBytes, 0);
    BinaryPrimitives.WriteUInt32BigEndian(validPngIhdrBytes.AsSpan(8, 4), 13);
    "IHDR"u8.CopyTo(validPngIhdrBytes.AsSpan(12, 4));
    BinaryPrimitives.WriteUInt32BigEndian(validPngIhdrBytes.AsSpan(16, 4), 640);
    BinaryPrimitives.WriteUInt32BigEndian(validPngIhdrBytes.AsSpan(20, 4), 480);
    validPngIhdrBytes[24] = 8;
    validPngIhdrBytes[25] = 6;
    uint pngIhdrCrc = 0xFFFF_FFFF;
    foreach (byte value in validPngIhdrBytes.AsSpan(12, 17))
    {
        pngIhdrCrc ^= value;
        for (int bit = 0; bit < 8; bit++)
            pngIhdrCrc = (pngIhdrCrc & 1) != 0 ? (pngIhdrCrc >> 1) ^ 0xEDB8_8320 : pngIhdrCrc >> 1;
    }
    BinaryPrimitives.WriteUInt32BigEndian(validPngIhdrBytes.AsSpan(29, 4), ~pngIhdrCrc);
    File.WriteAllBytes(pngPath, validPngIhdrBytes);
    SourceAssetClassification pngClassification = sourceClassifier.Classify(pngPath);
    Check("Source classifier verifies PNG signatures only after validating the fixed IHDR header",
        pngClassification.Kind == SourceAssetKind.PngTexture &&
        pngClassification.Evidence == SourceAssetEvidence.SignatureVerified &&
        pngClassification.HasVerifiedFormatSignature);

    string badSourcePngIhdrCrcPath = Path.Combine(temp, "bad-ihdr-crc.png");
    byte[] badSourcePngIhdrCrcBytes = validPngIhdrBytes.ToArray();
    badSourcePngIhdrCrcBytes[32] ^= 0x01;
    File.WriteAllBytes(badSourcePngIhdrCrcPath, badSourcePngIhdrCrcBytes);
    SourceAssetClassification badSourcePngIhdrCrcClassification = sourceClassifier.Classify(badSourcePngIhdrCrcPath);
    Check("Source classifier rejects PNG files with an invalid IHDR CRC",
        badSourcePngIhdrCrcClassification.Evidence == SourceAssetEvidence.MalformedSignature &&
        !badSourcePngIhdrCrcClassification.HasVerifiedFormatSignature);

    string truncatedPngPath = Path.Combine(temp, "truncated-signature.png");
    File.WriteAllBytes(truncatedPngPath, validPngIhdrBytes.AsSpan(0, 12).ToArray());
    SourceAssetClassification truncatedPngClassification = sourceClassifier.Classify(truncatedPngPath);
    Check("Source classifier marks PNG signature-only truncated files as malformed rather than verified",
        truncatedPngClassification.Evidence == SourceAssetEvidence.MalformedSignature &&
        !truncatedPngClassification.HasVerifiedFormatSignature);

    string jpegSignaturePath = Path.Combine(temp, "signature-test.jpg");
    byte[] validJpegFrame = { 0xff, 0xd8, 0xff, 0xc0, 0x00, 0x0b, 0x08, 0x00, 0xc8, 0x01, 0x40, 0x01, 0x01, 0x11, 0x00 };
    File.WriteAllBytes(jpegSignaturePath, validJpegFrame);
    SourceAssetClassification jpegClassification = sourceClassifier.Classify(jpegSignaturePath);
    Check("Source classifier verifies JPEG only after reading a structurally valid SOF frame header",
        jpegClassification.Kind == SourceAssetKind.JpegTexture &&
        jpegClassification.Evidence == SourceAssetEvidence.SignatureVerified &&
        jpegClassification.HasVerifiedFormatSignature);

    string jpegWithAppPath = Path.Combine(temp, "signature-with-app.jpg");
    byte[] jpegWithAppAndFrame =
    {
        0xff, 0xd8,
        0xff, 0xe0, 0x00, 0x04, 0x12, 0x34,
        0xff, 0xc0, 0x00, 0x0b, 0x08, 0x00, 0xc8, 0x01, 0x40, 0x01, 0x01, 0x11, 0x00
    };
    File.WriteAllBytes(jpegWithAppPath, jpegWithAppAndFrame);
    SourceAssetClassification jpegWithAppClassification = sourceClassifier.Classify(jpegWithAppPath);
    Check("Source classifier skips bounded JPEG APP segments before validating the SOF frame",
        jpegWithAppClassification.Kind == SourceAssetKind.JpegTexture &&
        jpegWithAppClassification.Evidence == SourceAssetEvidence.SignatureVerified);

    string invalidJpegFramePath = Path.Combine(temp, "invalid-frame.jpg");
    byte[] invalidJpegFrame = validJpegFrame.ToArray();
    invalidJpegFrame[5] = 0x0a;
    File.WriteAllBytes(invalidJpegFramePath, invalidJpegFrame);
    SourceAssetClassification invalidJpegFrameClassification = sourceClassifier.Classify(invalidJpegFramePath);
    Check("Source classifier rejects JPEG SOF segments whose declared length disagrees with component count",
        invalidJpegFrameClassification.Evidence == SourceAssetEvidence.ExtensionCandidate &&
        !invalidJpegFrameClassification.HasVerifiedFormatSignature);

    string truncatedJpegPath = Path.Combine(temp, "truncated-signature.jpg");
    File.WriteAllBytes(truncatedJpegPath, new byte[] { 0xff, 0xd8, 0xff });
    SourceAssetClassification truncatedJpegClassification = sourceClassifier.Classify(truncatedJpegPath);
    Check("Source classifier does not treat a JPEG SOI prefix alone as a verified image",
        truncatedJpegClassification.Evidence == SourceAssetEvidence.ExtensionCandidate &&
        !truncatedJpegClassification.HasVerifiedFormatSignature);

    string signatureDdsPath = Path.Combine(temp, "signature-test.dds");
    byte[] ddsHeader = new byte[128];
    "DDS "u8.CopyTo(ddsHeader);
    BinaryPrimitives.WriteUInt32LittleEndian(ddsHeader.AsSpan(4, 4), 124);
    File.WriteAllBytes(signatureDdsPath, ddsHeader);
    SourceAssetClassification ddsClassification = sourceClassifier.Classify(signatureDdsPath);
    Check("Source classifier verifies bounded DDS header signature and fixed header size",
        ddsClassification.Kind == SourceAssetKind.DdsTexture &&
        ddsClassification.Evidence == SourceAssetEvidence.SignatureVerified);

    string pkgPath = Path.Combine(temp, "signature-test.pkg");
    File.WriteAllBytes(pkgPath, new byte[] { 0x7f, (byte)'C', (byte)'N', (byte)'T', 1, 2, 3, 4 });
    SourceAssetClassification pkgClassification = sourceClassifier.Classify(pkgPath);
    Check("Source classifier recognizes PS4 PKG header magic without claiming extraction",
        pkgClassification.Kind == SourceAssetKind.Ps4Package &&
        pkgClassification.HasVerifiedFormatSignature &&
        pkgClassification.Assessment.Contains("signature", StringComparison.OrdinalIgnoreCase));

    string sfoPath = Path.Combine(temp, "signature-test.sfo");
    File.WriteAllBytes(sfoPath, new byte[] { 0, (byte)'P', (byte)'S', (byte)'F', 1, 0, 0, 0 });
    SourceAssetClassification sfoClassification = sourceClassifier.Classify(sfoPath);
    Check("Source classifier recognizes PARAM.SFO magic",
        sfoClassification.Kind == SourceAssetKind.Ps4ParamSfo &&
        sfoClassification.Evidence == SourceAssetEvidence.SignatureVerified);

    string mismatchPath = Path.Combine(temp, "dds-disguised-as-png.png");
    File.WriteAllBytes(mismatchPath, ddsHeader);
    SourceAssetClassification mismatchClassification = sourceClassifier.Classify(mismatchPath);
    Check("Source classifier trusts a verified signature over a conflicting extension",
        mismatchClassification.Kind == SourceAssetKind.DdsTexture &&
        mismatchClassification.Evidence == SourceAssetEvidence.SignatureExtensionMismatch &&
        mismatchClassification.Assessment.Contains("not one of its expected extensions", StringComparison.Ordinal));

    string datCandidatePath = Path.Combine(temp, "unknown-layout.dat");
    File.WriteAllBytes(datCandidatePath, new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 });
    SourceAssetClassification datCandidate = sourceClassifier.Classify(datCandidatePath);
    Check("Source classifier labels DAT by extension only and leaves its layout unverified",
        datCandidate.Kind == SourceAssetKind.TtGamesDatCandidate &&
        datCandidate.Evidence == SourceAssetEvidence.ExtensionCandidate &&
        !datCandidate.HasVerifiedFormatSignature);

    string signatureTruncatedDdsPath = Path.Combine(temp, "truncated.dds");
    File.WriteAllBytes(signatureTruncatedDdsPath, "DDS "u8.ToArray());
    SourceAssetClassification signatureTruncatedDds = sourceClassifier.Classify(signatureTruncatedDdsPath);
    Check("Source classifier rejects truncated DDS signature as malformed rather than verified",
        signatureTruncatedDds.Kind == SourceAssetKind.Unknown &&
        signatureTruncatedDds.Evidence == SourceAssetEvidence.MalformedSignature);

    string unknownPath = Path.Combine(temp, "opaque.resource");
    File.WriteAllBytes(unknownPath, new byte[] { 0x13, 0x37, 0x00, 0x42 });
    SourceAssetClassification unknownClassification = sourceClassifier.Classify(unknownPath);
    Check("Source classifier keeps unknown binary formats explicitly unknown",
        unknownClassification.Kind == SourceAssetKind.Unknown &&
        unknownClassification.Evidence == SourceAssetEvidence.Unknown);

    using (var preCancelledSourceClassification = new CancellationTokenSource())
    {
        preCancelledSourceClassification.Cancel();
        bool observed = false;
        try { sourceClassifier.Classify(Path.Combine(temp, "not-opened.pkg"), preCancelledSourceClassification.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Source asset classification observes cancellation before filesystem access", observed);
    }

    SourceAssetInventoryReport sourceInventory = sourceClassifier.ClassifyFiles(
        new[] { pngPath, signatureDdsPath, datCandidatePath, mismatchPath, unknownPath });
    Check("Source asset inventory aggregates classifications and byte counts deterministically",
        sourceInventory.FilesClassified == 5 &&
        sourceInventory.TotalBytes == new FileInfo(pngPath).Length +
            new FileInfo(signatureDdsPath).Length + new FileInfo(datCandidatePath).Length +
            new FileInfo(mismatchPath).Length + new FileInfo(unknownPath).Length &&
        sourceInventory.KindCounts[SourceAssetKind.PngTexture] == 1 &&
        sourceInventory.KindCounts[SourceAssetKind.DdsTexture] == 2 &&
        sourceInventory.KindCounts[SourceAssetKind.TtGamesDatCandidate] == 1 &&
        sourceInventory.KindCounts[SourceAssetKind.Unknown] == 1 &&
        sourceInventory.Files.Select(item => item.FileName)
            .SequenceEqual(sourceInventory.Files.Select(item => item.FileName)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)));

    string sourceInventoryFixture = Path.Combine(temp, "source-inventory-game");
    Directory.CreateDirectory(Path.Combine(sourceInventoryFixture, "Textures"));
    Directory.CreateDirectory(Path.Combine(sourceInventoryFixture, "Archives"));
    File.WriteAllBytes(Path.Combine(sourceInventoryFixture, "Textures", "verified.png"),
        validPngIhdrBytes);
    File.WriteAllBytes(Path.Combine(sourceInventoryFixture, "Textures", "wrong-extension.png"), ddsHeader);
    File.WriteAllBytes(Path.Combine(sourceInventoryFixture, "Archives", "sample.dat"),
        new byte[] { 0x10, 0x20, 0x30, 0x40 });
    File.WriteAllBytes(Path.Combine(sourceInventoryFixture, "opaque.resource"),
        new byte[] { 0x13, 0x37, 0x42, 0x00 });
    TtGamesGameAnalysisReport sourceInventoryAnalysis =
        await new TtGamesGameAnalyzer().AnalyzeAsync(sourceInventoryFixture);
    Check("TT Games game analysis includes signature inventory for discovered files",
        sourceInventoryAnalysis.SourceAssetInventory is { FilesClassified: 4 } integratedInventory &&
        integratedInventory.KindCounts[SourceAssetKind.PngTexture] == 1 &&
        integratedInventory.KindCounts[SourceAssetKind.DdsTexture] == 1 &&
        integratedInventory.KindCounts[SourceAssetKind.TtGamesDatCandidate] == 1 &&
        integratedInventory.KindCounts[SourceAssetKind.Unknown] == 1 &&
        integratedInventory.Files.Any(item =>
            item.FileName == "wrong-extension.png" &&
            item.Evidence == SourceAssetEvidence.SignatureExtensionMismatch) &&
        sourceInventoryAnalysis.DatArchives.Count == 1 &&
        sourceInventoryAnalysis.DatArchives[0].StructuralAssessment.Contains(
            "rejected this candidate safely", StringComparison.OrdinalIgnoreCase) &&
        TtGamesGameAnalyzer.BuildSummary(sourceInventoryAnalysis)
            .Contains("Source signature inventory", StringComparison.Ordinal));

    string psmbPath = Path.Combine(temp, "intermediate-mesh.psmb");
    byte[] psmbHeader = new byte[12];
    "PSMB"u8.CopyTo(psmbHeader);
    BinaryPrimitives.WriteUInt16LittleEndian(psmbHeader.AsSpan(4, 2), 2);
    File.WriteAllBytes(psmbPath, psmbHeader);
    SourceAssetClassification psmbClassification = sourceClassifier.Classify(psmbPath);
    Check("Source classifier recognizes PSMB as a Porting Studio intermediate, not a native console mesh",
        psmbClassification.Kind == SourceAssetKind.PsmbIntermediateMesh &&
        psmbClassification.Evidence == SourceAssetEvidence.SignatureVerified);

    string glbPath = Path.Combine(temp, "binary-model.glb");
    byte[] glbHeader = new byte[12];
    "glTF"u8.CopyTo(glbHeader);
    BinaryPrimitives.WriteUInt32LittleEndian(glbHeader.AsSpan(4, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(glbHeader.AsSpan(8, 4), (uint)glbHeader.Length);
    File.WriteAllBytes(glbPath, glbHeader);
    SourceAssetClassification glbClassification = sourceClassifier.Classify(glbPath);
    Check("Source classifier recognizes a GLB 2.0 prefix with a matching declared file length",
        glbClassification.Kind == SourceAssetKind.GltfBinary &&
        glbClassification.Evidence == SourceAssetEvidence.SignatureVerified);


    string validGlbPath = Path.Combine(temp, "valid-minimal.glb");
    File.WriteAllBytes(validGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}],\"meshes\":[{}],\"nodes\":[{}],\"materials\":[{}]}",
        new byte[] { 1, 2, 3, 4 }));
    GlbStructuralInspectionReport validGlb = new GlbStructuralInspector().Inspect(validGlbPath);
    Check("GLB inspector validates a minimal version-2 container and embedded buffer",
        validGlb.MeshCount == 1 && validGlb.NodeCount == 1 && validGlb.MaterialCount == 1 &&
        validGlb.BufferCount == 1 && validGlb.BinaryChunkLength == 4 &&
        validGlb.ChunkTypes.SequenceEqual(new[] { "JSON", "BIN" }));

    string jsonOnlyGlbPath = Path.Combine(temp, "json-only.glb");
    File.WriteAllBytes(jsonOnlyGlbPath, CreateGlbFixture("{\"asset\":{\"version\":\"2.0\"}}", null));
    Check("GLB inspector accepts a JSON-only container without an embedded buffer",
        new GlbStructuralInspector().Inspect(jsonOnlyGlbPath).BufferCount == 0);

    string unknownChunkPath = Path.Combine(temp, "unknown-chunk.glb");
    File.WriteAllBytes(unknownChunkPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"}}", null, ("TEST", new byte[] { 1, 2, 3, 4 })));
    GlbStructuralInspectionReport unknownChunk = new GlbStructuralInspector().Inspect(unknownChunkPath);
    Check("GLB inspector skips and warns about unknown chunks without losing container validation",
        unknownChunk.Warnings.Any(w => w.Contains("Unrecognized GLB chunk", StringComparison.Ordinal)) &&
        unknownChunk.ChunkTypes.Count == 2);

    string badLengthPath = Path.Combine(temp, "bad-declared-length.glb");
    byte[] badLength = File.ReadAllBytes(jsonOnlyGlbPath);
    BinaryPrimitives.WriteUInt32LittleEndian(badLength.AsSpan(8), checked((uint)(badLength.Length + 4)));
    File.WriteAllBytes(badLengthPath, badLength);
    bool badGlbLengthRejected = false;
    try { new GlbStructuralInspector().Inspect(badLengthPath); }
    catch (InvalidDataException) { badGlbLengthRejected = true; }
    Check("GLB inspector rejects a declared container length that differs from the file", badGlbLengthRejected);

    string invalidJsonPath = Path.Combine(temp, "invalid-json.glb");
    File.WriteAllBytes(invalidJsonPath, CreateGlbFixture("{not-json}", null));
    bool invalidGlbJsonRejected = false;
    try { new GlbStructuralInspector().Inspect(invalidJsonPath); }
    catch (InvalidDataException) { invalidGlbJsonRejected = true; }
    Check("GLB inspector rejects malformed JSON chunks", invalidGlbJsonRejected);

    string wrongVersionPath = Path.Combine(temp, "wrong-asset-version.glb");
    File.WriteAllBytes(wrongVersionPath, CreateGlbFixture("{\"asset\":{\"version\":\"1.0\"}}", null));
    bool wrongGlbAssetVersionRejected = false;
    try { new GlbStructuralInspector().Inspect(wrongVersionPath); }
    catch (InvalidDataException) { wrongGlbAssetVersionRejected = true; }
    Check("GLB inspector rejects JSON asset versions other than 2.0", wrongGlbAssetVersionRejected);

    string missingBinPath = Path.Combine(temp, "missing-bin.glb");
    File.WriteAllBytes(missingBinPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}]}", null));
    bool missingGlbBinRejected = false;
    try { new GlbStructuralInspector().Inspect(missingBinPath); }
    catch (InvalidDataException) { missingGlbBinRejected = true; }
    Check("GLB inspector rejects an embedded buffer without a BIN chunk", missingGlbBinRejected);

    string oversizedBinPaddingPath = Path.Combine(temp, "oversized-bin-padding.glb");
    File.WriteAllBytes(oversizedBinPaddingPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}]}",
        new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    bool oversizedGlbPaddingRejected = false;
    try { new GlbStructuralInspector().Inspect(oversizedBinPaddingPath); }
    catch (InvalidDataException) { oversizedGlbPaddingRejected = true; }
    Check("GLB inspector rejects BIN padding greater than three bytes", oversizedGlbPaddingRejected);

    string externalBufferPath = Path.Combine(temp, "external-buffer-in-glb.glb");
    File.WriteAllBytes(externalBufferPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4,\"uri\":\"external.bin\"}]}", null));
    bool externalGlbBufferRejected = false;
    try { new GlbStructuralInspector().Inspect(externalBufferPath); }
    catch (InvalidDataException) { externalGlbBufferRejected = true; }
    Check("GLB inspector rejects external URI on the embedded GLB buffer", externalGlbBufferRejected);

    string duplicateJsonPath = Path.Combine(temp, "duplicate-json.glb");
    File.WriteAllBytes(duplicateJsonPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"}}", null, ("JSON", new byte[] { 0x7B, 0x7D, 0x20, 0x20 })));
    bool duplicateGlbJsonRejected = false;
    try { new GlbStructuralInspector().Inspect(duplicateJsonPath); }
    catch (InvalidDataException) { duplicateGlbJsonRejected = true; }
    Check("GLB inspector rejects duplicate JSON chunks", duplicateGlbJsonRejected);


    string badChunkAlignmentPath = Path.Combine(temp, "bad-chunk-alignment.glb");
    byte[] badChunkAlignment = File.ReadAllBytes(jsonOnlyGlbPath);
    uint originalJsonChunkLength = BinaryPrimitives.ReadUInt32LittleEndian(badChunkAlignment.AsSpan(12));
    BinaryPrimitives.WriteUInt32LittleEndian(badChunkAlignment.AsSpan(12), originalJsonChunkLength - 1);
    File.WriteAllBytes(badChunkAlignmentPath, badChunkAlignment);
    bool badChunkAlignmentRejected = false;
    try { new GlbStructuralInspector().Inspect(badChunkAlignmentPath); }
    catch (InvalidDataException) { badChunkAlignmentRejected = true; }
    Check("GLB inspector rejects chunk lengths that are not four-byte aligned", badChunkAlignmentRejected);

    string wrongFirstChunkPath = Path.Combine(temp, "wrong-first-chunk.glb");
    byte[] wrongFirstChunk = File.ReadAllBytes(jsonOnlyGlbPath);
    new byte[] { (byte)'B', (byte)'I', (byte)'N', 0 }.CopyTo(wrongFirstChunk, 16);
    File.WriteAllBytes(wrongFirstChunkPath, wrongFirstChunk);
    bool wrongFirstChunkRejected = false;
    try { new GlbStructuralInspector().Inspect(wrongFirstChunkPath); }
    catch (InvalidDataException) { wrongFirstChunkRejected = true; }
    Check("GLB inspector requires the JSON chunk to be first", wrongFirstChunkRejected);

    string duplicateBinPath = Path.Combine(temp, "duplicate-bin.glb");
    File.WriteAllBytes(duplicateBinPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}]}",
        new byte[] { 1, 2, 3, 4 },
        ("BIN\0", new byte[] { 5, 6, 7, 8 })));
    bool duplicateBinRejected = false;
    try { new GlbStructuralInspector().Inspect(duplicateBinPath); }
    catch (InvalidDataException) { duplicateBinRejected = true; }
    Check("GLB inspector rejects duplicate BIN chunks", duplicateBinRejected);

    string bufferExceedsBinPath = Path.Combine(temp, "buffer-exceeds-bin.glb");
    File.WriteAllBytes(bufferExceedsBinPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":8}]}",
        new byte[] { 1, 2, 3, 4 }));
    bool bufferExceedsBinRejected = false;
    try { new GlbStructuralInspector().Inspect(bufferExceedsBinPath); }
    catch (InvalidDataException) { bufferExceedsBinRejected = true; }
    Check("GLB inspector rejects an embedded buffer larger than its BIN chunk", bufferExceedsBinRejected);

    string multipleBuffersPath = Path.Combine(temp, "multiple-embedded-buffers.glb");
    File.WriteAllBytes(multipleBuffersPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4},{\"byteLength\":4}]}",
        new byte[] { 1, 2, 3, 4 }));
    bool multipleBuffersRejected = false;
    try { new GlbStructuralInspector().Inspect(multipleBuffersPath); }
    catch (InvalidDataException) { multipleBuffersRejected = true; }
    Check("GLB inspector rejects more than one embedded buffer declaration", multipleBuffersRejected);

    string unsupportedContainerVersionPath = Path.Combine(temp, "unsupported-glb-version.glb");
    byte[] unsupportedContainerVersion = File.ReadAllBytes(jsonOnlyGlbPath);
    BinaryPrimitives.WriteUInt32LittleEndian(unsupportedContainerVersion.AsSpan(4), 1);
    File.WriteAllBytes(unsupportedContainerVersionPath, unsupportedContainerVersion);
    bool unsupportedContainerVersionRejected = false;
    try { new GlbStructuralInspector().Inspect(unsupportedContainerVersionPath); }
    catch (InvalidDataException) { unsupportedContainerVersionRejected = true; }
    Check("GLB inspector rejects container versions other than 2", unsupportedContainerVersionRejected);

    string validAccessorGlbPath = Path.Combine(temp, "valid-accessor.glb");
    File.WriteAllBytes(validAccessorGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":12}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":12}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":1,\"type\":\"VEC3\"}],\"meshes\":[{}],\"nodes\":[{\"mesh\":0}]}", new byte[12]));
    Check("GLB inspector accepts an in-range FLOAT3 accessor and valid node-to-mesh reference",
        new GlbStructuralInspector().Inspect(validAccessorGlbPath).MeshCount == 1);

    string outOfRangeAccessorPath = Path.Combine(temp, "out-of-range-accessor.glb");
    File.WriteAllBytes(outOfRangeAccessorPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":12}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":12}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":2,\"type\":\"VEC3\"}]}", new byte[12]));
    bool outOfRangeAccessorRejected = false;
    try { new GlbStructuralInspector().Inspect(outOfRangeAccessorPath); }
    catch (InvalidDataException) { outOfRangeAccessorRejected = true; }
    Check("GLB inspector rejects accessors whose element range exceeds their bufferView", outOfRangeAccessorRejected);

    string deepNodeJson = "{\"asset\":{\"version\":\"2.0\"},\"bufferViews\":[],\"accessors\":[],\"meshes\":[],\"nodes\":[" +
        string.Join(",", Enumerable.Range(0, 258).Select(i => i == 257 ? "{}" : $"{{\"children\":[{i + 1}]}}")) +
        "],\"scenes\":[{\"nodes\":[0]}]}";
    string deepNodeGlbPath = Path.Combine(temp, "deep-node-hierarchy.glb");
    File.WriteAllBytes(deepNodeGlbPath, CreateGlbFixture(deepNodeJson, null));
    bool deepNodeHierarchyRejected = false;
    try { new GlbGeometryImporter().ExportObj(deepNodeGlbPath, Path.Combine(temp, "deep-node.obj")); }
    catch (InvalidDataException ex) { deepNodeHierarchyRejected = ex.Message.Contains("depth limit", StringComparison.Ordinal); }
    Check("GLB geometry importer rejects node hierarchies beyond its bounded traversal depth", deepNodeHierarchyRejected);

    string triangleGlbPath = Path.Combine(temp, "triangle-geometry.glb");
    byte[] trianglePositions = new byte[36];
    float[] triangleValues = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f];
    for (int i = 0; i < triangleValues.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(trianglePositions.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(triangleValues[i]));
    byte[] triangleAttributeData = new byte[96];
    trianglePositions.CopyTo(triangleAttributeData, 0);
    float[] triangleNormals = [0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f];
    float[] triangleUvs = [0f, 0f, 1f, 0f, 0f, 1f];
    for (int i = 0; i < triangleNormals.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(triangleAttributeData.AsSpan(36 + i * 4, 4),
            BitConverter.SingleToInt32Bits(triangleNormals[i]));
    for (int i = 0; i < triangleUvs.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(triangleAttributeData.AsSpan(72 + i * 4, 4),
            BitConverter.SingleToInt32Bits(triangleUvs[i]));
    File.WriteAllBytes(triangleGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":96}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":72,\"byteLength\":24}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":2,\"componentType\":5126,\"count\":3,\"type\":\"VEC2\"}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0,\"NORMAL\":1,\"TEXCOORD_0\":2}}]}]}",
        triangleAttributeData));
    string triangleObjPath = Path.Combine(temp, "triangle-geometry.obj");
    GlbGeometryImportResult triangleImport = new GlbGeometryImporter().ExportObj(
        triangleGlbPath, triangleObjPath);
    ObjMeshData importedTriangle = new ObjMeshLoader().Load(triangleObjPath);
    Check("GLB geometry importer exports embedded FLOAT3 triangle positions into a readable OBJ",
        triangleImport.MeshesImported == 1 && triangleImport.PrimitivesImported == 1 &&
        triangleImport.VerticesWritten == 3 && triangleImport.TrianglesWritten == 1 &&
        importedTriangle.Parts.Count == 1 &&
        importedTriangle.Parts.Sum(part => part.Mesh.TriangleIndices.Count / 3) == 1 &&
        importedTriangle.Parts[0].Mesh.Normals.Count == 3 &&
        importedTriangle.Parts[0].Mesh.TextureCoordinates.Count == 3 &&
        File.ReadAllLines(triangleObjPath).Any(line => line == "f 1/1/1 2/2/2 3/3/3"));
    
    byte[] topologyBinary = new byte[56];
    float[] topologyPositions = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 1f, 1f, 0f];
    for (int i = 0; i < topologyPositions.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(topologyBinary.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(topologyPositions[i]));
    for (int i = 0; i < 4; i++)
        BinaryPrimitives.WriteUInt16LittleEndian(topologyBinary.AsSpan(48 + i * 2, 2), (ushort)i);

    string stripGlbPath = Path.Combine(temp, "triangle-strip.glb");
    string stripObjPath = Path.Combine(temp, "triangle-strip.obj");
    File.WriteAllBytes(stripGlbPath, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":56}],"bufferViews":[{"buffer":0,"byteLength":48},{"buffer":0,"byteOffset":48,"byteLength":8}],"accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":4,"type":"SCALAR"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"mode":5}]}]}""",
        topologyBinary));
    GlbGeometryImportResult stripImport = new GlbGeometryImporter().ExportObj(stripGlbPath, stripObjPath);
    string[] stripFaces = File.ReadAllLines(stripObjPath).Where(line => line.StartsWith("f ", StringComparison.Ordinal)).ToArray();
    Check("GLB geometry importer expands triangle strips with alternating winding",
        stripImport.TrianglesWritten == 2 && stripFaces.SequenceEqual(["f 1 2 3", "f 3 2 4"]) &&
        stripImport.Warnings.Any(warning => warning.Contains("triangle-strip", StringComparison.Ordinal)));

    string fanGlbPath = Path.Combine(temp, "triangle-fan.glb");
    string fanObjPath = Path.Combine(temp, "triangle-fan.obj");
    File.WriteAllBytes(fanGlbPath, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":56}],"bufferViews":[{"buffer":0,"byteLength":48},{"buffer":0,"byteOffset":48,"byteLength":8}],"accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":4,"type":"SCALAR"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"mode":6}]}]}""",
        topologyBinary));
    GlbGeometryImportResult fanImport = new GlbGeometryImporter().ExportObj(fanGlbPath, fanObjPath);
    string[] fanFaces = File.ReadAllLines(fanObjPath).Where(line => line.StartsWith("f ", StringComparison.Ordinal)).ToArray();
    Check("GLB geometry importer expands triangle fans around the first index",
        fanImport.TrianglesWritten == 2 && fanFaces.SequenceEqual(["f 1 2 3", "f 1 3 4"]) &&
        fanImport.Warnings.Any(warning => warning.Contains("triangle-fan", StringComparison.Ordinal)));

    string unsupportedTopologyGlbPath = Path.Combine(temp, "unsupported-line-topology.glb");
    string unsupportedTopologyObjPath = Path.Combine(temp, "unsupported-line-topology.obj");
    File.WriteAllBytes(unsupportedTopologyGlbPath, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":56}],"bufferViews":[{"buffer":0,"byteLength":48},{"buffer":0,"byteOffset":48,"byteLength":8}],"accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":4,"type":"SCALAR"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"mode":1}]}]}""",
        topologyBinary));
    bool unsupportedTopologyRejected = false;
    try { new GlbGeometryImporter().ExportObj(unsupportedTopologyGlbPath, unsupportedTopologyObjPath); }
    catch (InvalidDataException) { unsupportedTopologyRejected = true; }
    Check("GLB geometry importer rejects line topology without publishing OBJ",
        unsupportedTopologyRejected && !File.Exists(unsupportedTopologyObjPath));




    byte[] normalizedAttributeData = new byte[56];
    trianglePositions.CopyTo(normalizedAttributeData, 0);
    for (int i = 0; i < 3; i++)
    {
        normalizedAttributeData[36 + i * 3] = 0;
        normalizedAttributeData[37 + i * 3] = 0;
        normalizedAttributeData[38 + i * 3] = 127;
    }
    byte[] normalizedUvs = [0, 0, 255, 0, 0, 255];
    normalizedUvs.CopyTo(normalizedAttributeData, 48);
    string normalizedAttributeGlb = Path.Combine(temp, "normalized-integer-attributes.glb");
    File.WriteAllBytes(normalizedAttributeGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":54}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":9},{"buffer":0,"byteOffset":48,"byteLength":6}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5120,"normalized":true,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5121,"normalized":true,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}]}""",
        normalizedAttributeData));
    string normalizedAttributeObj = Path.Combine(temp, "normalized-integer-attributes.obj");
    new GlbGeometryImporter().ExportObj(normalizedAttributeGlb, normalizedAttributeObj);
    string[] normalizedAttributeLines = File.ReadAllLines(normalizedAttributeObj);
    Check("GLB geometry importer decodes normalized signed-byte normals and unsigned-byte UVs",
        normalizedAttributeLines.Contains("vn 0 0 1") &&
        normalizedAttributeLines.Contains("vt 1 0") &&
        normalizedAttributeLines.Contains("vt 0 1"));

    string translatedSceneGlb = Path.Combine(temp, "translated-scene.glb");
    File.WriteAllBytes(translatedSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"translation":[2,3,4],"mesh":0}],"scenes":[{"nodes":[0]}],"scene":0}""",
        triangleAttributeData));
    string translatedSceneObj = Path.Combine(temp, "translated-scene.obj");
    GlbGeometryImportResult translatedScene = new GlbGeometryImporter().ExportObj(translatedSceneGlb, translatedSceneObj);
    string[] translatedLines = File.ReadAllLines(translatedSceneObj);
    Check("GLB scene importer applies node translation to positions",
        translatedScene.MeshesImported == 1 && translatedLines.Contains("v 2 3 4") &&
        translatedLines.Contains("v 3 3 4") && translatedLines.Contains("v 2 4 4"));

    string nestedSceneGlb = Path.Combine(temp, "nested-scene.glb");
    File.WriteAllBytes(nestedSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"translation":[1,0,0],"children":[1]},{"translation":[0,2,0],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string nestedSceneObj = Path.Combine(temp, "nested-scene.obj");
    new GlbGeometryImporter().ExportObj(nestedSceneGlb, nestedSceneObj);
    Check("GLB scene importer composes nested parent and child transforms",
        File.ReadAllLines(nestedSceneObj).Contains("v 1 2 0") &&
        File.ReadAllLines(nestedSceneObj).Contains("v 2 2 0") &&
        File.ReadAllLines(nestedSceneObj).Contains("v 1 3 0"));

    string instancedSceneGlb = Path.Combine(temp, "instanced-scene.glb");
    File.WriteAllBytes(instancedSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"mesh":0},{"mesh":0,"translation":[5,0,0]}],"scenes":[{"nodes":[0,1]}]}""",
        triangleAttributeData));
    string instancedSceneObj = Path.Combine(temp, "instanced-scene.obj");
    GlbGeometryImportResult instancedScene = new GlbGeometryImporter().ExportObj(instancedSceneGlb, instancedSceneObj);
    string[] instancedLines = File.ReadAllLines(instancedSceneObj);
    Check("GLB scene importer exports each node instance of a shared mesh",
        instancedScene.MeshesImported == 2 && instancedScene.PrimitivesImported == 2 &&
        instancedLines.Contains("v 0 0 0") && instancedLines.Contains("v 5 0 0"));

    string mirroredSceneGlb = Path.Combine(temp, "mirrored-scene.glb");
    File.WriteAllBytes(mirroredSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"scale":[-1,1,1],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string mirroredSceneObj = Path.Combine(temp, "mirrored-scene.obj");
    new GlbGeometryImporter().ExportObj(mirroredSceneGlb, mirroredSceneObj);
    Check("GLB scene importer reverses triangle winding for mirrored transforms",
        File.ReadAllLines(mirroredSceneObj).Any(line => line == "f 1/1/1 3/3/3 2/2/2"));

    string matrixSceneGlb = Path.Combine(temp, "matrix-scene.glb");
    File.WriteAllBytes(matrixSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"matrix":[1,0,0,0,0,1,0,0,0,0,1,0,7,8,9,1],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string matrixSceneObj = Path.Combine(temp, "matrix-scene.obj");
    new GlbGeometryImporter().ExportObj(matrixSceneGlb, matrixSceneObj);
    Check("GLB scene importer reads column-major node matrix translation",
        File.ReadAllLines(matrixSceneObj).Contains("v 7 8 9"));

    string cyclicSceneGlb = Path.Combine(temp, "cyclic-scene.glb");
    File.WriteAllBytes(cyclicSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"bufferViews":[],"accessors":[],"meshes":[{"primitives":[]}],"nodes":[{"children":[1]},{"children":[0],"mesh":0}],"scenes":[{"nodes":[0]}]}""", null));
    string cyclicSceneObj = Path.Combine(temp, "cyclic-scene.obj");
    bool cyclicSceneRejected = false;
    try { new GlbGeometryImporter().ExportObj(cyclicSceneGlb, cyclicSceneObj); }
    catch (InvalidDataException) { cyclicSceneRejected = true; }
    Check("GLB scene importer rejects cyclic node hierarchies without publishing output",
        cyclicSceneRejected && !File.Exists(cyclicSceneObj));



    string rotatedSceneGlb = Path.Combine(temp, "rotated-scene.glb");
    File.WriteAllBytes(rotatedSceneGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"rotation":[0,0,1,0],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string rotatedSceneObj = Path.Combine(temp, "rotated-scene.obj");
    new GlbGeometryImporter().ExportObj(rotatedSceneGlb, rotatedSceneObj);
    Check("GLB scene importer applies normalized quaternion rotation",
        File.ReadAllLines(rotatedSceneObj).Contains("v -1 0 0") &&
        File.ReadAllLines(rotatedSceneObj).Contains("v 0 -1 0"));

    string conflictingTransformGlb = Path.Combine(temp, "conflicting-node-transform.glb");
    File.WriteAllBytes(conflictingTransformGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"matrix":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],"translation":[1,0,0],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string conflictingTransformObj = Path.Combine(temp, "conflicting-node-transform.obj");
    bool conflictingTransformRejected = false;
    try { new GlbGeometryImporter().ExportObj(conflictingTransformGlb, conflictingTransformObj); }
    catch (InvalidDataException) { conflictingTransformRejected = true; }
    Check("GLB scene importer rejects nodes that define both matrix and TRS",
        conflictingTransformRejected && !File.Exists(conflictingTransformObj));

    string multipleParentGlb = Path.Combine(temp, "multiple-parent-scene.glb");
    File.WriteAllBytes(multipleParentGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"children":[2]},{"children":[2]},{"mesh":0}],"scenes":[{"nodes":[0,1]}]}""",
        triangleAttributeData));
    string multipleParentObj = Path.Combine(temp, "multiple-parent-scene.obj");
    bool multipleParentRejected = false;
    try { new GlbGeometryImporter().ExportObj(multipleParentGlb, multipleParentObj); }
    catch (InvalidDataException) { multipleParentRejected = true; }
    Check("GLB scene importer rejects nodes with multiple parents without publishing output",
        multipleParentRejected && !File.Exists(multipleParentObj));

    string singularNormalGlb = Path.Combine(temp, "singular-normal-scene.glb");
    File.WriteAllBytes(singularNormalGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":96}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},{"buffer":0,"byteOffset":72,"byteLength":24}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],"nodes":[{"scale":[0,1,1],"mesh":0}],"scenes":[{"nodes":[0]}]}""",
        triangleAttributeData));
    string singularNormalObj = Path.Combine(temp, "singular-normal-scene.obj");
    bool singularNormalRejected = false;
    try { new GlbGeometryImporter().ExportObj(singularNormalGlb, singularNormalObj); }
    catch (InvalidDataException) { singularNormalRejected = true; }
    Check("GLB scene importer rejects singular transforms when normals require inverse-transpose",
        singularNormalRejected && !File.Exists(singularNormalObj));


    string missingNodeTableGlb = Path.Combine(temp, "missing-node-table.glb");
    File.WriteAllBytes(missingNodeTableGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"bufferViews":[],"accessors":[],"meshes":[{"primitives":[]}],"scenes":[{"nodes":[0]}]}""", null));
    string missingNodeTableObj = Path.Combine(temp, "missing-node-table.obj");
    bool missingNodeTableRejected = false;
    try { new GlbGeometryImporter().ExportObj(missingNodeTableGlb, missingNodeTableObj); }
    catch (InvalidDataException) { missingNodeTableRejected = true; }
    Check("GLB scene importer rejects scene roots without a node table",
        missingNodeTableRejected && !File.Exists(missingNodeTableObj));

    byte[] sparseOnlyPositionData = new byte[40];
    sparseOnlyPositionData[0] = 0;
    sparseOnlyPositionData[1] = 1;
    sparseOnlyPositionData[2] = 2;
    float[] sparseOnlyPositions = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f];
    for (int i = 0; i < sparseOnlyPositions.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(sparseOnlyPositionData.AsSpan(4 + i * 4, 4),
            BitConverter.SingleToInt32Bits(sparseOnlyPositions[i]));
    string sparseOnlyGlbPath = Path.Combine(temp, "sparse-only-position.glb");
    File.WriteAllBytes(sparseOnlyGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":40}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":3},{\"buffer\":0,\"byteOffset\":4,\"byteLength\":36}],\"accessors\":[{\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":3,\"indices\":{\"bufferView\":0,\"componentType\":5121},\"values\":{\"bufferView\":1}}}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]}",
        sparseOnlyPositionData));
    string sparseOnlyObjPath = Path.Combine(temp, "sparse-only-position.obj");
    GlbGeometryImportResult sparseOnlyImport = new GlbGeometryImporter().ExportObj(
        sparseOnlyGlbPath, sparseOnlyObjPath);
    Check("GLB geometry importer decodes sparse-only FLOAT3 positions",
        sparseOnlyImport.VerticesWritten == 3 && sparseOnlyImport.TrianglesWritten == 1 &&
        File.ReadAllLines(sparseOnlyObjPath).Contains("v 1 0 0") &&
        File.ReadAllLines(sparseOnlyObjPath).Contains("v 0 1 0"));

    string excessiveSparseCountGlb = Path.Combine(temp, "excessive-sparse-count.glb");
    File.WriteAllBytes(excessiveSparseCountGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":40}],"bufferViews":[{"buffer":0,"byteLength":3},{"buffer":0,"byteOffset":4,"byteLength":36}],"accessors":[{"componentType":5126,"count":3,"type":"VEC3","sparse":{"count":4,"indices":{"bufferView":0,"componentType":5121},"values":{"bufferView":1}}}],"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}]}""",
        sparseOnlyPositionData));
    string excessiveSparseCountObj = Path.Combine(temp, "excessive-sparse-count.obj");
    bool excessiveSparseCountRejected = false;
    try { new GlbGeometryImporter().ExportObj(excessiveSparseCountGlb, excessiveSparseCountObj); }
    catch (InvalidDataException) { excessiveSparseCountRejected = true; }
    Check("GLB geometry importer rejects sparse override counts larger than accessor counts",
        excessiveSparseCountRejected && !File.Exists(excessiveSparseCountObj));

    byte[] sparseOverlayData = new byte[64];
    sparseOverlayData[36] = 0;
    sparseOverlayData[37] = 2;
    float[] sparseOverlayValues = [0f, 0f, 0f, 0f, 0f, 1f];
    for (int i = 0; i < sparseOverlayValues.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(sparseOverlayData.AsSpan(40 + i * 4, 4),
            BitConverter.SingleToInt32Bits(sparseOverlayValues[i]));
    string sparseOverlayGlbPath = Path.Combine(temp, "sparse-overlay-position.glb");
    File.WriteAllBytes(sparseOverlayGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":64}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":2},{\"buffer\":0,\"byteOffset\":40,\"byteLength\":24}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":2,\"indices\":{\"bufferView\":1,\"componentType\":5121},\"values\":{\"bufferView\":2}}}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]}",
        sparseOverlayData));
    string sparseOverlayObjPath = Path.Combine(temp, "sparse-overlay-position.obj");
    new GlbGeometryImporter().ExportObj(sparseOverlayGlbPath, sparseOverlayObjPath);
    string[] sparseOverlayLines = File.ReadAllLines(sparseOverlayObjPath);
    Check("GLB geometry importer applies sparse FLOAT3 overrides over a zero/base accessor",
        sparseOverlayLines.Count(line => line == "v 0 0 0") == 2 &&
        sparseOverlayLines.Contains("v 0 0 1"));

    byte[] sparseIndexData = new byte[43];
    float[] sparseIndexPositions = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f];
    for (int i = 0; i < sparseIndexPositions.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(sparseIndexData.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(sparseIndexPositions[i]));
    sparseIndexData[36] = 0;
    sparseIndexData[37] = 1;
    sparseIndexData[38] = 2;
    sparseIndexData[40] = 0;
    sparseIndexData[41] = 1;
    sparseIndexData[42] = 2;
    string sparseIndexGlbPath = Path.Combine(temp, "sparse-triangle-indices.glb");
    File.WriteAllBytes(sparseIndexGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":43}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":3},{\"buffer\":0,\"byteOffset\":40,\"byteLength\":3}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"componentType\":5121,\"count\":3,\"type\":\"SCALAR\",\"sparse\":{\"count\":3,\"indices\":{\"bufferView\":1,\"componentType\":5121},\"values\":{\"bufferView\":2}}}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]}",
        sparseIndexData));
    string sparseIndexObjPath = Path.Combine(temp, "sparse-triangle-indices.obj");
    GlbGeometryImportResult sparseIndexImport = new GlbGeometryImporter().ExportObj(
        sparseIndexGlbPath, sparseIndexObjPath);
    Check("GLB geometry importer decodes sparse-only unsigned triangle indices",
        sparseIndexImport.TrianglesWritten == 1 &&
        File.ReadAllLines(sparseIndexObjPath).Contains("f 1 2 3"));

    byte[] stridedIndexBinary = new byte[48];
    trianglePositions.CopyTo(stridedIndexBinary, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(stridedIndexBinary.AsSpan(36, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(stridedIndexBinary.AsSpan(40, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(stridedIndexBinary.AsSpan(44, 2), 2);
    string stridedIndexGlbPath = Path.Combine(temp, "strided-triangle-indices.glb");
    File.WriteAllBytes(stridedIndexGlbPath, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":48}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":12,"byteStride":4}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1}]}]}""",
        stridedIndexBinary));
    string stridedIndexObjPath = Path.Combine(temp, "strided-triangle-indices.obj");
    bool stridedIndexRejected = false;
    try { new GlbGeometryImporter().ExportObj(stridedIndexGlbPath, stridedIndexObjPath); }
    catch (InvalidDataException) { stridedIndexRejected = true; }
    Check("GLB geometry importer rejects byteStride on triangle index bufferViews",
        stridedIndexRejected && !File.Exists(stridedIndexObjPath));


    byte[] embeddedPngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    string materialTextureGlb = Path.Combine(temp, "material-texture.glb");
    File.WriteAllBytes(materialTextureGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":8}],"bufferViews":[{"buffer":0,"byteLength":8}],"images":[{"bufferView":0,"mimeType":"image/png"}],"samplers":[{"magFilter":9729,"minFilter":9987,"wrapS":33071,"wrapT":33648}],"textures":[{"source":0,"sampler":0}],"materials":[{"name":"TestPbr","emissiveFactor":[0.25,0.5,0.75],"pbrMetallicRoughness":{"baseColorFactor":[0.5,0.6,0.7,1],"metallicFactor":0.25,"roughnessFactor":0.75,"baseColorTexture":{"index":0,"texCoord":1,"extensions":{"KHR_texture_transform":{"offset":[0.25,0.5],"rotation":0.75,"scale":[2,3],"texCoord":2}}}},"alphaMode":"MASK","alphaCutoff":0.4,"doubleSided":true,"extensions":{"KHR_materials_clearcoat":{"clearcoatFactor":0.5},"KHR_materials_unlit":{},"KHR_materials_emissive_strength":{"emissiveStrength":2}}}]}""",
        embeddedPngSignature));
    string materialTextureOutput = Path.Combine(temp, "material-texture-output");
    GlbMaterialTextureExtractionResult materialTextureResult =
        new GlbMaterialTextureExtractor().Extract(materialTextureGlb, materialTextureOutput);
    using var materialTextureManifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(materialTextureResult.ManifestPath));
    using var materialTextureMtlReport = System.Text.Json.JsonDocument.Parse(File.ReadAllText(materialTextureResult.MtlReportPath));
    Check("GLB material extractor exports embedded PNG and PBR material bindings",
        materialTextureResult.MaterialsWritten == 1 && materialTextureResult.Images.Count == 1 &&
        File.ReadAllBytes(Path.Combine(materialTextureOutput, "image_0000.png")).SequenceEqual(embeddedPngSignature) &&
        materialTextureManifest.RootElement.GetProperty("materials")[0].GetProperty("metallicFactor").GetDouble() == 0.25 &&
        materialTextureManifest.RootElement.GetProperty("materials")[0].GetProperty("textures").GetProperty("baseColor").GetProperty("file").GetString() == "image_0000.png" &&
        materialTextureManifest.RootElement.GetProperty("sourceSha256").GetString()?.Length == 64 &&
        materialTextureManifest.RootElement.GetProperty("materials")[0].GetProperty("textures").GetProperty("baseColor").GetProperty("sampler").GetProperty("wrapS").GetInt32() == 33071 &&
        materialTextureManifest.RootElement.GetProperty("materials")[0].GetProperty("textures").GetProperty("baseColor").GetProperty("transform").GetProperty("texCoord").GetInt32() == 2 &&
        materialTextureManifest.RootElement.GetProperty("materials")[0].GetProperty("extensions").GetProperty("KHR_materials_clearcoat").GetProperty("clearcoatFactor").GetDouble() == 0.5 &&
        materialTextureResult.Warnings.Any(warning => warning.Contains("KHR_materials_clearcoat", StringComparison.Ordinal)) &&
        !materialTextureResult.Warnings.Any(warning => warning.Contains("KHR_materials_unlit", StringComparison.Ordinal)) &&
        materialTextureResult.Warnings.Any(warning => warning.Contains("target renderer must disable culling", StringComparison.Ordinal)) &&
        File.Exists(materialTextureResult.MtlPath) &&
        File.ReadAllText(materialTextureResult.MtlPath).Contains("illum 0", StringComparison.Ordinal) &&
        File.ReadAllText(materialTextureResult.MtlPath).Contains("ps_double_sided on", StringComparison.Ordinal) &&
        File.ReadAllText(materialTextureResult.MtlPath).Contains("Ke 0.5 1 1.5", StringComparison.Ordinal) &&
        File.ReadAllText(materialTextureResult.MtlPath).Contains("-s 2 3 1 -o 0.25 0.5 0", StringComparison.Ordinal) &&
        !File.ReadAllText(materialTextureResult.MtlPath).Contains("-clamp on", StringComparison.Ordinal) &&
        materialTextureResult.Warnings.Any(warning => warning.Contains("per-axis glTF texture wrapping", StringComparison.Ordinal)) &&
        materialTextureResult.Warnings.Any(warning => warning.Contains("magnification filter", StringComparison.Ordinal)) &&
        materialTextureResult.Warnings.Any(warning => warning.Contains("minification filter", StringComparison.Ordinal)) &&
        File.Exists(materialTextureResult.MtlReportPath) &&
        materialTextureMtlReport.RootElement.GetProperty("outputFile").GetString() == "materials.mtl" &&
        materialTextureMtlReport.RootElement.GetProperty("warnings").EnumerateArray()
            .Any(warning => warning.GetString()?.Contains("KHR_texture_transform", StringComparison.Ordinal) == true));

    MaterialConversionResult extractedMaterialInspection =
        new MtlMaterialConversionService().Inspect(materialTextureResult.MtlPath, materialTextureOutput);
    Xbox360ShaderPackage extractedMaterialShaderPackage =
        new Xbox360MaterialShaderGenerator().Generate(extractedMaterialInspection.MaterialDescriptions!);
    Xbox360MaterialBinding extractedMaterialBinding = extractedMaterialShaderPackage.Materials.Single();
    string extractedMaterialPixelShader =
        extractedMaterialShaderPackage.Shaders[extractedMaterialBinding.PixelShader];
    Check("GLB material extraction feeds unlit, masked, double-sided metadata into shader generation",
        extractedMaterialBinding.AlphaMode == Xbox360AlphaMode.AlphaTest &&
        extractedMaterialBinding.DoubleSided &&
        extractedMaterialBinding.PixelConstants.Single(constant => constant.Name == "EmissiveCutoff").Value[3] == 0.4f &&
        extractedMaterialPixelShader.Contains("float3 color = albedo + emissive;", StringComparison.Ordinal) &&
        !extractedMaterialPixelShader.Contains("LightDirection", StringComparison.Ordinal) &&
        extractedMaterialPixelShader.Contains("clip(alpha - EmissiveCutoff.a)", StringComparison.Ordinal));

    MaterialShaderTranslationPlanResult extractedGlbPlan =
        new MaterialShaderTranslationPlanner().CreateAndWrite(
            extractedMaterialInspection.MaterialDescriptions!,
            Path.Combine(temp, "extracted-glb-material-plan.json"));
    MaterialShaderTranslationItem extractedGlbPlanItem = extractedGlbPlan.Plan.Materials.Single();
    Check("Extracted GLB material semantics survive through the translation planner",
        extractedGlbPlanItem.LightingModel.Contains("Unlit", StringComparison.Ordinal) &&
        extractedGlbPlanItem.AlphaMode == "Alpha test (source MASK)" &&
        extractedGlbPlanItem.DoubleSided &&
        extractedGlbPlanItem.ManualReviewItems.Any(item =>
            item.Contains("double-sided", StringComparison.OrdinalIgnoreCase)));

    string externalImageFile = Path.Combine(temp, "external-image.png");
    File.WriteAllBytes(externalImageFile, embeddedPngSignature);
    string externalImageGlb = Path.Combine(temp, "external-image.glb");
    File.WriteAllBytes(externalImageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"images":[{"uri":"external-image.png"}],"textures":[{"source":0}],"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]}""",
        Array.Empty<byte>()));
    string externalImageOutput = Path.Combine(temp, "external-image-output");
    GlbMaterialTextureExtractionResult externalImageResult =
        new GlbMaterialTextureExtractor().Extract(externalImageGlb, externalImageOutput);
    Check("GLB material extractor safely copies a local relative PNG URI",
        externalImageResult.Images.Count == 1 &&
        File.ReadAllBytes(Path.Combine(externalImageOutput, "image_0000.png")).SequenceEqual(embeddedPngSignature));

    string dataImageGlb = Path.Combine(temp, "data-image.glb");
    string embeddedPngDataUri = Convert.ToBase64String(embeddedPngSignature);
    File.WriteAllBytes(dataImageGlb, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64," +
            embeddedPngDataUri + "\"}]}",

        Array.Empty<byte>()));
    string dataImageOutput = Path.Combine(temp, "data-image-output");
    GlbMaterialTextureExtractionResult dataImageResult =
        new GlbMaterialTextureExtractor().Extract(dataImageGlb, dataImageOutput);
    Check("GLB material extractor decodes bounded base64 PNG data URIs",
        dataImageResult.Images.Count == 1 &&
        File.ReadAllBytes(Path.Combine(dataImageOutput, "image_0000.png")).SequenceEqual(embeddedPngSignature));

    string escapingImageGlb = Path.Combine(temp, "escaping-image.glb");
    File.WriteAllBytes(escapingImageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"images":[{"uri":"../outside.png"}]}""",
        Array.Empty<byte>()));
    string escapingImageOutput = Path.Combine(temp, "escaping-image-output");
    bool escapingImageRejected = false;
    try { new GlbMaterialTextureExtractor().Extract(escapingImageGlb, escapingImageOutput); }
    catch (InvalidDataException) { escapingImageRejected = true; }
    Check("GLB material extractor rejects external image paths escaping the source directory",
        escapingImageRejected && !Directory.Exists(escapingImageOutput));

    string remoteImageGlb = Path.Combine(temp, "remote-image.glb");
    File.WriteAllBytes(remoteImageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"images":[{"uri":"https://example.invalid/texture.png"}]}""",
        Array.Empty<byte>()));
    string remoteImageOutput = Path.Combine(temp, "remote-image-output");
    bool remoteImageRejected = false;
    try { new GlbMaterialTextureExtractor().Extract(remoteImageGlb, remoteImageOutput); }
    catch (InvalidDataException) { remoteImageRejected = true; }
    Check("GLB material extractor rejects remote image URLs without network access",
        remoteImageRejected && !Directory.Exists(remoteImageOutput));

    string invalidSamplerGlb = Path.Combine(temp, "invalid-sampler.glb");
    File.WriteAllBytes(invalidSamplerGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":8}],"bufferViews":[{"buffer":0,"byteLength":8}],"images":[{"bufferView":0,"mimeType":"image/png"}],"samplers":[{"wrapS":12345}],"textures":[{"source":0,"sampler":0}],"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]}""",
        embeddedPngSignature));
    string invalidSamplerOutput = Path.Combine(temp, "invalid-sampler-output");
    bool invalidSamplerRejected = false;
    try { new GlbMaterialTextureExtractor().Extract(invalidSamplerGlb, invalidSamplerOutput); }
    catch (InvalidDataException) { invalidSamplerRejected = true; }
    Check("GLB material extractor rejects invalid sampler enums without publishing output",
        invalidSamplerRejected && !Directory.Exists(invalidSamplerOutput));

    string invalidEmbeddedImageGlb = Path.Combine(temp, "invalid-embedded-image.glb");
    File.WriteAllBytes(invalidEmbeddedImageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":8}],"bufferViews":[{"buffer":0,"byteLength":8}],"images":[{"bufferView":0,"mimeType":"image/png"}]}""",
        new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    string invalidEmbeddedImageOutput = Path.Combine(temp, "invalid-embedded-image-output");
    bool invalidEmbeddedImageRejected = false;
    try { new GlbMaterialTextureExtractor().Extract(invalidEmbeddedImageGlb, invalidEmbeddedImageOutput); }
    catch (InvalidDataException) { invalidEmbeddedImageRejected = true; }
    Check("GLB material extractor rejects image bytes that do not match the declared MIME type without publishing output",
        invalidEmbeddedImageRejected && !Directory.Exists(invalidEmbeddedImageOutput));

    string ambiguousImageGlb = Path.Combine(temp, "ambiguous-image-source.glb");
    File.WriteAllBytes(ambiguousImageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":8}],"bufferViews":[{"buffer":0,"byteLength":8}],"images":[{"bufferView":0,"uri":"image.png","mimeType":"image/png"}]}""",
        embeddedPngSignature));
    string ambiguousImageOutput = Path.Combine(temp, "ambiguous-image-source-output");
    bool ambiguousImageSourceRejected = false;
    try { new GlbMaterialTextureExtractor().Extract(ambiguousImageGlb, ambiguousImageOutput); }
    catch (InvalidDataException) { ambiguousImageSourceRejected = true; }
    Check("GLB material extractor rejects images declaring both bufferView and URI sources",
        ambiguousImageSourceRejected && !Directory.Exists(ambiguousImageOutput));


    string cancelledMaterialOutput = Path.Combine(temp, "cancelled-glb-material-output");
    using (var cancelledMaterialToken = new CancellationTokenSource())
    {
        cancelledMaterialToken.Cancel();
        bool cancelledMaterialRejected = false;
        try
        {
            new GlbMaterialTextureExtractor().Extract(
                materialTextureGlb, cancelledMaterialOutput, cancelledMaterialToken.Token);
        }
        catch (OperationCanceledException) { cancelledMaterialRejected = true; }
        Check("GLB material extraction observes pre-cancellation without publishing output",
            cancelledMaterialRejected && !Directory.Exists(cancelledMaterialOutput));
    }

    string trianglePsmbPath = Path.Combine(temp, "triangle-geometry.psmb");
    GlbToPsmbConversionResult glbPsmbConversion = new GlbToPsmbConversionService()
        .Convert(triangleGlbPath, trianglePsmbPath);
    IndexedMeshBufferDocument glbPsmbReadBack = new IndexedMeshBufferReader().Read(trianglePsmbPath);
    using var glbAuditJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(glbPsmbConversion.AuditManifestPath));
    Check("GLB to PSMB pipeline publishes a production-reader-validated mesh intermediate",
        File.Exists(trianglePsmbPath) &&
        glbPsmbConversion.MeshExport.IsValid &&
        glbPsmbConversion.GeometryImport.TrianglesWritten == 1 &&
        glbPsmbReadBack.TriangleCount == 1 &&
        glbPsmbReadBack.VertexCount == 3 &&
        glbPsmbConversion.Warnings.Any(warning => warning.Contains("not an Xbox 360-native", StringComparison.OrdinalIgnoreCase)) &&
        File.Exists(glbPsmbConversion.AuditManifestPath) &&
        glbPsmbConversion.AuditManifest.ProductionReaderValidationPassed &&
        glbPsmbConversion.AuditManifest.SourceSha256.Length == 64 &&
        glbPsmbConversion.AuditManifest.OutputSha256.Length == 64 &&
        glbPsmbConversion.AuditManifest.OutputLengthBytes == new FileInfo(trianglePsmbPath).Length &&
        glbPsmbConversion.AuditManifest.TrianglesWritten == 1 &&
        glbAuditJson.RootElement.GetProperty("SourceSha256").GetString() == glbPsmbConversion.AuditManifest.SourceSha256 &&
        glbAuditJson.RootElement.GetProperty("OutputSha256").GetString() == glbPsmbConversion.AuditManifest.OutputSha256);

    byte[] combinedPackageBinary = new byte[52];
    trianglePositions.CopyTo(combinedPackageBinary, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(combinedPackageBinary.AsSpan(36, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(combinedPackageBinary.AsSpan(38, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(combinedPackageBinary.AsSpan(40, 2), 2);
    byte[] packagePngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    packagePngSignature.CopyTo(combinedPackageBinary, 44);
    string combinedPackageGlb = Path.Combine(temp, "combined-geometry-material.glb");
    File.WriteAllBytes(combinedPackageGlb, CreateGlbFixture(
        """{"asset":{"version":"2.0"},"buffers":[{"byteLength":52}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6},{"buffer":0,"byteOffset":44,"byteLength":8}],"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}],"images":[{"bufferView":2,"mimeType":"image/png"}],"textures":[{"source":0}],"materials":[{"name":"PackageMaterial","pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}]}""",
        combinedPackageBinary));
    string glbAssetPackagePath = Path.Combine(temp, "triangle-glb-asset-package");
    GlbAssetPackageBuildResult glbAssetPackage = new GlbAssetPackageBuilder().Build(
        combinedPackageGlb, glbAssetPackagePath);
    PreparedPackageVerificationResult glbAssetPackageVerification =
        new PreparedPackageManifestService().Verify(
            glbAssetPackagePath, glbAssetPackage.PackageManifestPath);
    Xbox360VertexStreamPackageVerificationReport glbStaticVertexStreams =
        new Xbox360VertexStreamPackageVerifier().Verify(glbAssetPackage.StaticVertexStreamDirectory!);
    IndexedMeshBufferDocument packageMeshReadBack =
        new IndexedMeshBufferReader().Read(glbAssetPackage.MeshPath);
    Check("GLB asset package combines read-back-validated geometry, material manifest and package hashes",
        File.Exists(glbAssetPackage.MeshPath) &&
        File.Exists(Path.Combine(glbAssetPackage.MaterialsDirectory, "materials.json")) &&
        File.Exists(glbAssetPackage.MaterialsMtlPath) &&
        File.Exists(glbAssetPackage.MaterialsMtlReportPath) &&
        File.Exists(Path.Combine(glbAssetPackage.PackageDirectory, "geometry.psmb.json")) &&
        glbAssetPackage.MeshInstances == 1 &&
        glbAssetPackage.Triangles == 1 &&
        glbAssetPackage.Materials == 1 &&
        glbAssetPackage.Images == 1 &&
        File.ReadAllBytes(Path.Combine(glbAssetPackage.MaterialsDirectory, "image_0000.png")).SequenceEqual(packagePngSignature) &&
        packageMeshReadBack.TriangleCount == 1 &&
        glbStaticVertexStreams.IsValid &&
        glbStaticVertexStreams.SubmeshesVerified == packageMeshReadBack.Submeshes.Count &&
        glbAssetPackage.StaticVertexStreamPackagesValidated > 0 &&
        glbAssetPackage.StaticVertexStreamPayloadBytes > 0 &&
        glbAssetPackageVerification.IsValid &&
        glbAssetPackage.PackageFiles == glbAssetPackageVerification.VerifiedFileCount);

    string cancelledGlbPackagePath = Path.Combine(temp, "cancelled-glb-asset-package");
    using (var cancelledPackageToken = new CancellationTokenSource())
    {
        cancelledPackageToken.Cancel();
        bool cancelledPackageRejected = false;
        try
        {
            new GlbAssetPackageBuilder().Build(
                triangleGlbPath, cancelledGlbPackagePath,
                cancellationToken: cancelledPackageToken.Token);
        }
        catch (OperationCanceledException) { cancelledPackageRejected = true; }
        Check("GLB asset package builder observes pre-cancellation without publishing output",
            cancelledPackageRejected && !Directory.Exists(cancelledGlbPackagePath));
    }

    bool glbAssetPackageOverwriteRejected = false;
    try { new GlbAssetPackageBuilder().Build(triangleGlbPath, glbAssetPackagePath); }
    catch (IOException) { glbAssetPackageOverwriteRejected = true; }
    Check("GLB asset package builder refuses to overwrite an existing package",
        glbAssetPackageOverwriteRejected && File.Exists(glbAssetPackage.MeshPath));

    bool glbPsmbOverwriteRejected = false;
    try { new GlbToPsmbConversionService().Convert(triangleGlbPath, trianglePsmbPath); }
    catch (IOException) { glbPsmbOverwriteRejected = true; }
    Check("GLB to PSMB pipeline never overwrites an existing destination", glbPsmbOverwriteRejected);

    string occupiedAuditTarget = Path.Combine(temp, "occupied-audit.psmb");
    string occupiedAuditSidecar = occupiedAuditTarget + ".json";
    File.WriteAllText(occupiedAuditSidecar, "preserve existing audit");
    bool glbPsmbAuditOverwriteRejected = false;
    try { new GlbToPsmbConversionService().Convert(triangleGlbPath, occupiedAuditTarget); }
    catch (IOException) { glbPsmbAuditOverwriteRejected = true; }
    Check("GLB to PSMB pipeline refuses an existing audit sidecar without publishing a mesh",
        glbPsmbAuditOverwriteRejected && !File.Exists(occupiedAuditTarget) &&
        File.ReadAllText(occupiedAuditSidecar) == "preserve existing audit");

    string cancelledGlbPsmbPath = Path.Combine(temp, "cancelled-glb-geometry.psmb");
    using (var cancelledGlbPsmb = new CancellationTokenSource())
    {
        cancelledGlbPsmb.Cancel();
        bool cancellationObserved = false;
        try
        {
            new GlbToPsmbConversionService().Convert(
                triangleGlbPath, cancelledGlbPsmbPath, cancellationToken: cancelledGlbPsmb.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("GLB to PSMB pipeline observes pre-cancellation without publishing output",
            cancellationObserved && !File.Exists(cancelledGlbPsmbPath));
    }

    string invalidTriangleGlbPath = Path.Combine(temp, "invalid-triangle-index.glb");
    byte[] invalidTriangleBinary = new byte[42];
    trianglePositions.CopyTo(invalidTriangleBinary, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(invalidTriangleBinary.AsSpan(36, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(invalidTriangleBinary.AsSpan(38, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(invalidTriangleBinary.AsSpan(40, 2), 9);
    File.WriteAllBytes(invalidTriangleGlbPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":42}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":6}],\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":5123,\"count\":3,\"type\":\"SCALAR\"}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]}",
        invalidTriangleBinary));
    string invalidTriangleObjPath = Path.Combine(temp, "invalid-triangle.obj");
    bool invalidGlbTriangleIndexRejected = false;
    try { new GlbGeometryImporter().ExportObj(invalidTriangleGlbPath, invalidTriangleObjPath); }
    catch (InvalidDataException) { invalidGlbTriangleIndexRejected = true; }
    Check("GLB geometry importer rejects out-of-range triangle indices without publishing OBJ",
        invalidGlbTriangleIndexRejected && !File.Exists(invalidTriangleObjPath));

    string validSparseAccessorPath = Path.Combine(temp, "valid-sparse-accessor.glb");
    File.WriteAllBytes(validSparseAccessorPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":16}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":4},{\"buffer\":0,\"byteOffset\":4,\"byteLength\":12}],\"accessors\":[{\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":1,\"indices\":{\"bufferView\":0,\"componentType\":5121},\"values\":{\"bufferView\":1}}}]}", new byte[16]));
    Check("GLB inspector accepts a bounded sparse-only FLOAT3 accessor",
        new GlbStructuralInspector().Inspect(validSparseAccessorPath).BufferCount == 1);

    string oversizedSparseValuesPath = Path.Combine(temp, "oversized-sparse-values.glb");
    File.WriteAllBytes(oversizedSparseValuesPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":16}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":4},{\"buffer\":0,\"byteOffset\":4,\"byteLength\":12}],\"accessors\":[{\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":2,\"indices\":{\"bufferView\":0,\"componentType\":5121},\"values\":{\"bufferView\":1}}}]}", new byte[16]));
    bool oversizedSparseValuesRejected = false;
    try { new GlbStructuralInspector().Inspect(oversizedSparseValuesPath); }
    catch (InvalidDataException) { oversizedSparseValuesRejected = true; }
    Check("GLB inspector rejects sparse values exceeding their bufferView", oversizedSparseValuesRejected);

    string sparseStridePath = Path.Combine(temp, "sparse-buffer-view-stride.glb");
    File.WriteAllBytes(sparseStridePath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":16}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":4,\"byteStride\":4},{\"buffer\":0,\"byteOffset\":4,\"byteLength\":12}],\"accessors\":[{\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":1,\"indices\":{\"bufferView\":0,\"componentType\":5121},\"values\":{\"bufferView\":1}}}]}", new byte[16]));
    bool sparseStrideRejected = false;
    try { new GlbStructuralInspector().Inspect(sparseStridePath); }
    catch (InvalidDataException) { sparseStrideRejected = true; }
    Check("GLB inspector rejects byteStride on sparse bufferViews", sparseStrideRejected);

    string invalidNodeMeshPath = Path.Combine(temp, "invalid-node-mesh.glb");
    File.WriteAllBytes(invalidNodeMeshPath, CreateGlbFixture(
        "{\"asset\":{\"version\":\"2.0\"},\"meshes\":[{}],\"nodes\":[{\"mesh\":1}]}", null));
    bool invalidNodeMeshRejected = false;
    try { new GlbStructuralInspector().Inspect(invalidNodeMeshPath); }
    catch (InvalidDataException) { invalidNodeMeshRejected = true; }
    Check("GLB inspector rejects node references to missing meshes", invalidNodeMeshRejected);

    using (var preCancelledGlb = new CancellationTokenSource())
    {
        preCancelledGlb.Cancel();
        bool observed = false;
        try { new GlbStructuralInspector().Inspect(Path.Combine(temp, "not-opened.glb"), preCancelledGlb.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("GLB structural inspection observes cancellation before opening the source", observed);
    }



    string validPngPath = Path.Combine(temp, "valid-rgba.png");
    File.WriteAllBytes(validPngPath, CreatePngFixture(8, 6,
        ("IDAT", new byte[] { 1, 2, 3, 4 }),
        ("IEND", Array.Empty<byte>())));
    PngStructuralInspectionReport validPng = new PngStructuralInspector().Inspect(validPngPath);
    Check("PNG inspector validates IHDR, IDAT and IEND chunks with correct CRCs",
        validPng.Width == 2 && validPng.Height == 1 && validPng.BitDepth == 8 &&
        validPng.ColorType == 6 && validPng.IdatPayloadBytes == 4 &&
        validPng.ChunkTypes.SequenceEqual(new[] { "IHDR", "IDAT", "IEND" }));

    string indexedPngPath = Path.Combine(temp, "valid-indexed.png");
    File.WriteAllBytes(indexedPngPath, CreatePngFixture(2, 3,
        ("PLTE", new byte[] { 255, 0, 0, 0, 255, 0 }),
        ("IDAT", new byte[] { 1, 2, 3 }),
        ("IEND", Array.Empty<byte>())));
    PngStructuralInspectionReport indexedPng = new PngStructuralInspector().Inspect(indexedPngPath);
    Check("PNG inspector accepts indexed images with a palette sized for their bit depth",
        indexedPng.ColorType == 3 && indexedPng.BitDepth == 2 && indexedPng.ChunkTypes.Contains("PLTE"));

    string badPngCrcPath = Path.Combine(temp, "bad-crc.png");
    byte[] badPngCrc = File.ReadAllBytes(validPngPath);
    badPngCrc[badPngCrc.Length - 1] ^= 0x01;
    File.WriteAllBytes(badPngCrcPath, badPngCrc);
    bool badPngCrcRejected = false;
    try { new PngStructuralInspector().Inspect(badPngCrcPath); }
    catch (InvalidDataException) { badPngCrcRejected = true; }
    Check("PNG inspector rejects a chunk with an invalid CRC", badPngCrcRejected);

    string invalidPngBitDepthPath = Path.Combine(temp, "invalid-bit-depth.png");
    File.WriteAllBytes(invalidPngBitDepthPath, CreatePngFixture(4, 6,
        ("IDAT", new byte[] { 1 }),
        ("IEND", Array.Empty<byte>())));
    bool invalidPngBitDepthRejected = false;
    try { new PngStructuralInspector().Inspect(invalidPngBitDepthPath); }
    catch (InvalidDataException) { invalidPngBitDepthRejected = true; }
    Check("PNG inspector rejects bit depths invalid for the declared color type", invalidPngBitDepthRejected);

    string missingPngEndPath = Path.Combine(temp, "missing-iend.png");
    File.WriteAllBytes(missingPngEndPath, CreatePngFixture(8, 6,
        ("IDAT", new byte[] { 1, 2, 3 })));
    bool missingPngEndRejected = false;
    try { new PngStructuralInspector().Inspect(missingPngEndPath); }
    catch (InvalidDataException) { missingPngEndRejected = true; }
    Check("PNG inspector rejects files without a final IEND chunk", missingPngEndRejected);

    string duplicatePngHeaderPath = Path.Combine(temp, "duplicate-ihdr.png");
    byte[] repeatedHeader = new byte[13];
    BinaryPrimitives.WriteUInt32BigEndian(repeatedHeader, 2);
    BinaryPrimitives.WriteUInt32BigEndian(repeatedHeader.AsSpan(4), 1);
    repeatedHeader[8] = 8;
    repeatedHeader[9] = 6;
    File.WriteAllBytes(duplicatePngHeaderPath, CreatePngFixture(8, 6,
        ("IHDR", repeatedHeader),
        ("IDAT", new byte[] { 1 }),
        ("IEND", Array.Empty<byte>())));
    bool duplicatePngHeaderRejected = false;
    try { new PngStructuralInspector().Inspect(duplicatePngHeaderPath); }
    catch (InvalidDataException) { duplicatePngHeaderRejected = true; }
    Check("PNG inspector rejects duplicate IHDR chunks", duplicatePngHeaderRejected);

    string nonconsecutiveIdatPath = Path.Combine(temp, "nonconsecutive-idat.png");
    File.WriteAllBytes(nonconsecutiveIdatPath, CreatePngFixture(8, 6,
        ("IDAT", new byte[] { 1 }),
        ("tEXt", Encoding.ASCII.GetBytes("key\0value")),
        ("IDAT", new byte[] { 2 }),
        ("IEND", Array.Empty<byte>())));
    bool nonconsecutiveIdatRejected = false;
    try { new PngStructuralInspector().Inspect(nonconsecutiveIdatPath); }
    catch (InvalidDataException) { nonconsecutiveIdatRejected = true; }
    Check("PNG inspector rejects IDAT chunks separated by ancillary chunks", nonconsecutiveIdatRejected);

    string unknownCriticalPngPath = Path.Combine(temp, "unknown-critical.png");
    File.WriteAllBytes(unknownCriticalPngPath, CreatePngFixture(8, 6,
        ("ABCD", new byte[] { 1 }),
        ("IDAT", new byte[] { 2 }),
        ("IEND", Array.Empty<byte>())));
    bool unknownCriticalPngRejected = false;
    try { new PngStructuralInspector().Inspect(unknownCriticalPngPath); }
    catch (InvalidDataException) { unknownCriticalPngRejected = true; }
    Check("PNG inspector rejects unknown critical chunks", unknownCriticalPngRejected);

    string unknownAncillaryPngPath = Path.Combine(temp, "unknown-ancillary.png");
    File.WriteAllBytes(unknownAncillaryPngPath, CreatePngFixture(8, 6,
        ("vpAg", new byte[] { 1, 2 }),
        ("IDAT", new byte[] { 3 }),
        ("IEND", Array.Empty<byte>())));
    PngStructuralInspectionReport unknownAncillaryPng = new PngStructuralInspector().Inspect(unknownAncillaryPngPath);
    Check("PNG inspector CRC-checks and warns about unknown ancillary chunks",
        unknownAncillaryPng.Warnings.Any(w => w.Contains("vpAg", StringComparison.Ordinal)));

    string trailingPngPath = Path.Combine(temp, "trailing-after-iend.png");
    File.WriteAllBytes(trailingPngPath, File.ReadAllBytes(validPngPath).Concat(new byte[] { 0x7f }).ToArray());
    bool trailingPngRejected = false;
    try { new PngStructuralInspector().Inspect(trailingPngPath); }
    catch (InvalidDataException) { trailingPngRejected = true; }
    Check("PNG inspector rejects trailing bytes after IEND", trailingPngRejected);

    string missingPalettePath = Path.Combine(temp, "missing-palette.png");
    File.WriteAllBytes(missingPalettePath, CreatePngFixture(2, 3,
        ("IDAT", new byte[] { 1 }),
        ("IEND", Array.Empty<byte>())));
    bool missingPaletteRejected = false;
    try { new PngStructuralInspector().Inspect(missingPalettePath); }
    catch (InvalidDataException) { missingPaletteRejected = true; }
    Check("PNG inspector requires PLTE for indexed color type 3", missingPaletteRejected);

    using (var preCancelledPng = new CancellationTokenSource())
    {
        preCancelledPng.Cancel();
        bool observed = false;
        try { new PngStructuralInspector().Inspect(Path.Combine(temp, "not-opened.png"), preCancelledPng.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("PNG structural inspection observes cancellation before opening the source", observed);
    }



    string duplicateA = Path.Combine(temp, "duplicate-a.bin");
    string duplicateB = Path.Combine(temp, "nested", "duplicate-b.bin");
    string uniqueAsset = Path.Combine(temp, "unique-asset.bin");
    Directory.CreateDirectory(Path.GetDirectoryName(duplicateB)!);
    File.WriteAllBytes(duplicateA, new byte[] { 1, 3, 5, 7, 9 });
    File.WriteAllBytes(duplicateB, new byte[] { 1, 3, 5, 7, 9 });
    File.WriteAllBytes(uniqueAsset, new byte[] { 2, 4, 6, 8 });
    SourceAssetDuplicateAuditReport duplicateAudit = new SourceAssetDuplicateAnalyzer().Analyze(
        new[] { duplicateA, duplicateB, uniqueAsset, Path.Combine(temp, "missing-duplicate.bin") });
    Check("Source duplicate audit groups byte-identical assets by SHA-256 without modifying them",
        duplicateAudit.FilesHashed == 3 &&
        duplicateAudit.DuplicateGroups.Count == 1 &&
        duplicateAudit.DuplicateGroups[0].Files.Count == 2 &&
        duplicateAudit.DuplicateGroups[0].SizeBytes == 5 &&
        duplicateAudit.Warnings.Count == 1 &&
        File.ReadAllBytes(duplicateA).SequenceEqual(new byte[] { 1, 3, 5, 7, 9 }));
    SourceAssetDuplicateAuditReport repeatedPathAudit = new SourceAssetDuplicateAnalyzer().Analyze(
        new[] { duplicateA, Path.Combine(Path.GetDirectoryName(duplicateA)!, ".", Path.GetFileName(duplicateA)) });
    Check("Source duplicate audit does not report a repeated input path as a duplicate asset",
        repeatedPathAudit.FilesHashed == 1 &&
        repeatedPathAudit.DuplicateGroups.Count == 0 &&
        repeatedPathAudit.Warnings.Count == 1);
    string sameSizeUnique = Path.Combine(temp, "same-size-unique.bin");
    File.WriteAllBytes(sameSizeUnique, new byte[] { 1, 3, 5, 7, 8 });
    SourceAssetDuplicateAuditReport sameSizeAudit = new SourceAssetDuplicateAnalyzer().Analyze(
        new[] { duplicateA, sameSizeUnique });
    Check("Source duplicate audit does not group different same-size content",
        sameSizeAudit.FilesHashed == 2 && sameSizeAudit.DuplicateGroups.Count == 0);

    byte[] streamedPayload = new byte[1024 * 1024 + 17];
    new Random(12345).NextBytes(streamedPayload);
    string streamedA = Path.Combine(temp, "streamed-a.bin");
    string streamedB = Path.Combine(temp, "streamed-b.bin");
    File.WriteAllBytes(streamedA, streamedPayload);
    File.WriteAllBytes(streamedB, streamedPayload);
    SourceAssetDuplicateAuditReport streamedAudit = new SourceAssetDuplicateAnalyzer().Analyze(
        new[] { streamedA, streamedB });
    Check("Source duplicate audit hashes files larger than its streaming buffer",
        streamedAudit.FilesHashed == 2 &&
        streamedAudit.BytesHashed == streamedPayload.LongLength * 2 &&
        streamedAudit.DuplicateGroups.Count == 1 &&
        streamedAudit.DuplicateGroups[0].SizeBytes == streamedPayload.LongLength);

    using (var cancelledDuplicateAudit = new CancellationTokenSource())
    {
        cancelledDuplicateAudit.Cancel();
        bool observed = false;
        try { new SourceAssetDuplicateAnalyzer().Analyze(new[] { duplicateA }, cancelledDuplicateAudit.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check("Source duplicate audit observes cancellation before hashing", observed);
    }


    Console.WriteLine($"\nRESULT: {passed} passed, {failed} failed");
    Environment.ExitCode = failed == 0 ? 0 : 1;
}

finally { try { Directory.Delete(temp, true); } catch { } }

async Task<CompatibilityReport> AnalyzeManifestFixture(
    string tempRoot,
    string fixtureName,
    string manifestJson,
    params string[] assetPaths)
{
    string fixtureRoot = Path.Combine(tempRoot, fixtureName);
    Directory.CreateDirectory(fixtureRoot);

    foreach (string assetPath in assetPaths)
    {
        string fullPath = Path.Combine(
            fixtureRoot,
            assetPath.Replace('/', Path.DirectorySeparatorChar)
                     .Replace('\\', Path.DirectorySeparatorChar));

        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(fullPath, "manifest test fixture");
    }

    File.WriteAllText(Path.Combine(fixtureRoot, "game.json"), manifestJson);

    ScanReport fixtureScan = await new DirectoryAnalyzer().AnalyzeAsync(fixtureRoot);
    return new CompatibilityAnalyzer().Analyze(fixtureScan, CompatibilityProfile.BuiltIns[0]);
}
void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine($"PASS  {name}"); }
    else { failed++; Console.WriteLine($"FAIL  {name}"); }
}

static long ReferenceXeniaTiled3DOffset(
    int x, int y, int z, int pitchInBlocks, int paddedHeightInBlocks, int bytesPerBlock)
{
    int bytesPerBlockLog2 = bytesPerBlock switch
    {
        1 => 0,
        2 => 1,
        4 => 2,
        8 => 3,
        16 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(bytesPerBlock))
    };

    ulong outerBlocks =
        (((((ulong)(z >> 2) * (uint)(paddedHeightInBlocks >> 4)) +
            (uint)(y >> 4)) * (uint)(pitchInBlocks >> 5)) +
            (uint)(x >> 5)) << 7;
    ulong innerBlocks =
        (((ulong)(z & 0b11) << 5) |
         ((ulong)((y >> 1) & 0b11) << 3) |
         (uint)(x & 0b111));
    ulong outerInnerBytes = (outerBlocks | innerBlocks) << bytesPerBlockLog2;
    ulong bank = (uint)(((y >> 3) ^ (z >> 2)) & 1);
    ulong pipe = (uint)(((ulong)(x >> 3) & 0b11UL) ^ (bank << 1));
    ulong yLsb = (uint)(y & 1);

    return checked((long)(
        (yLsb << 4) |
        (pipe << 6) |
        (bank << 11) |
        (outerInnerBytes & 0b1111UL) |
        (((outerInnerBytes >> 4) & 1UL) << 5) |
        (((outerInnerBytes >> 5) & 0b111UL) << 8) |
        ((outerInnerBytes >> 8) << 12)));
}

static long ReferenceXeniaTiled2DOffset(int x, int y, int pitchInBlocks, int bytesPerBlock)
{
    int bytesPerBlockLog2 = bytesPerBlock switch
    {
        1 => 0,
        2 => 1,
        4 => 2,
        8 => 3,
        16 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(bytesPerBlock))
    };

    ulong outerBlocks =
        (((ulong)(y >> 5) * (uint)(pitchInBlocks >> 5)) + (uint)(x >> 5)) << 6;
    ulong innerBlocks = (((ulong)(y >> 1) & 0b111UL) << 3) | (uint)(x & 0b111);
    ulong outerInnerBytes = (outerBlocks | innerBlocks) << bytesPerBlockLog2;
    ulong bank = (uint)((y >> 4) & 1);
    ulong pipe = (uint)(((x >> 3) & 0b11) ^ (((y >> 3) & 1) << 1));
    ulong yLsb = (uint)(y & 1);

    return checked((long)(
        (yLsb << 4) |
        (pipe << 6) |
        (bank << 11) |
        (outerInnerBytes & 0b1111UL) |
        (((outerInnerBytes >> 4) & 1UL) << 5) |
        (((outerInnerBytes >> 5) & 0b111UL) << 8) |
        ((outerInnerBytes >> 8) << 12)));
}




byte[] CreateGlbFixture(
    string json,
    byte[]? binary,
    params (string Type, byte[] Payload)[] extraChunks)
{
    byte[] jsonPayload = Encoding.UTF8.GetBytes(json);
    int jsonPaddedLength = (jsonPayload.Length + 3) & ~3;
    int binaryPaddedLength = binary is null ? 0 : (binary.Length + 3) & ~3;
    int totalLength = checked(12 + 8 + jsonPaddedLength +
        (binary is null ? 0 : 8 + binaryPaddedLength) +
        extraChunks.Sum(chunk => 8 + ((chunk.Payload.Length + 3) & ~3)));
    byte[] result = new byte[totalLength];
    Encoding.ASCII.GetBytes("glTF").CopyTo(result, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), checked((uint)totalLength));
    int offset = 12;

    void AddChunk(string type, byte[] payload)
    {
        int paddedLength = (payload.Length + 3) & ~3;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), checked((uint)paddedLength));
        Encoding.ASCII.GetBytes(type).CopyTo(result, offset + 4);
        payload.CopyTo(result, offset + 8);
        if (paddedLength > payload.Length)
            Array.Fill(result, (byte)0x20, offset + 8 + payload.Length, paddedLength - payload.Length);
        offset += 8 + paddedLength;
    }

    AddChunk("JSON", jsonPayload);
    if (binary is not null)
    {
        int paddedLength = (binary.Length + 3) & ~3;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), checked((uint)paddedLength));
        new byte[] { (byte)'B', (byte)'I', (byte)'N', 0 }.CopyTo(result, offset + 4);
        binary.CopyTo(result, offset + 8);
        offset += 8 + paddedLength;
    }
    foreach (var chunk in extraChunks)
        AddChunk(chunk.Type, chunk.Payload);
    return result;
}

byte[] CreatePngFixture(byte bitDepth, byte colorType, params (string Type, byte[] Data)[] chunks)
{
    using var output = new MemoryStream();
    output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    byte[] header = new byte[13];
    BinaryPrimitives.WriteUInt32BigEndian(header, 2);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
    header[8] = bitDepth;
    header[9] = colorType;
    AddChunk("IHDR", header);
    foreach (var chunk in chunks)
        AddChunk(chunk.Type, chunk.Data);
    return output.ToArray();

    void AddChunk(string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        byte[] lengthBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, checked((uint)data.Length));
        output.Write(lengthBytes);
        output.Write(typeBytes);
        output.Write(data);
        uint crc = 0xffffffffu;
        foreach (byte value in typeBytes.Concat(data))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc ^ 0xffffffffu);
        output.Write(crcBytes);
    }
}
