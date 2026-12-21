using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PortingStudio.Core;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "PortingStudioZipInventory_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0, failed = 0;
byte[] MakeDdsChain(string fourCc, int width, int height, int bytesPerBlock, int mipCount)
{
    const int dataOffset = 128;
    int topBytes = checked(Math.Max(1, (width + 3) / 4) *
        Math.Max(1, (height + 3) / 4) * bytesPerBlock);
    var header = new byte[dataOffset + topBytes];
    Encoding.ASCII.GetBytes("DDS ").CopyTo(header, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), 0x0002100F);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28, 4), (uint)mipCount);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(80, 4), 4);
    Encoding.ASCII.GetBytes(fourCc).CopyTo(header, 84);
    new Random(width * 19 + height * 23 + mipCount).NextBytes(header.AsSpan(dataOffset));
    int total = header.Length, mipWidth = width, mipHeight = height;
    for (int level = 1; level < mipCount; level++)
    {
        mipWidth = Math.Max(1, mipWidth / 2);
        mipHeight = Math.Max(1, mipHeight / 2);
        total = checked(total + Math.Max(1, (mipWidth + 3) / 4) *
            Math.Max(1, (mipHeight + 3) / 4) * bytesPerBlock);
    }
    byte[] result = new byte[total];
    header.CopyTo(result, 0);
    int offset = header.Length;
    mipWidth = width; mipHeight = height;
    for (int level = 1; level < mipCount; level++)
    {
        mipWidth = Math.Max(1, mipWidth / 2);
        mipHeight = Math.Max(1, mipHeight / 2);
        int length = checked(Math.Max(1, (mipWidth + 3) / 4) *
            Math.Max(1, (mipHeight + 3) / 4) * bytesPerBlock);
        new Random(width * 31 + height * 17 + level).NextBytes(result.AsSpan(offset, length));
        offset += length;
    }
    return result;
}
try
{
    string safePath = Path.Combine(root, "safe.zip");
    using (var stream = File.Create(safePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(zip.CreateEntry("textures/albedo.dds").Open())) writer.Write("fixture");
        zip.CreateEntry("models/hero.glb");
        zip.CreateEntry("textures/console.xpr2");
        zip.CreateEntry("models/");
        using (var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open())) writer.Write("metadata only");
    }
    var safe = new ZipArchiveInventoryService().Inspect(safePath);
    Check("Inventories ordinary ZIP files and directories without extraction", safe.EntryCount == 5 && safe.FileCount == 4 && safe.DirectoryCount == 1 && safe.IsSafeToExtractAsListed &&
        safe.AssetCandidates.Count == 4 && safe.AssetCandidates.Any(item => item.AssetFamily == "Texture") &&
        safe.AssetCandidates.Any(item => item.AssetFamily == "Texture / Console package candidate") &&
        safe.AssetCandidates.Any(item => item.AssetFamily == "Geometry / Model"));


    string inventoryReportPath = Path.Combine(root, "safe-inventory.json");
    var inventoryFiles = new ZipArchiveInventoryReportFileService();
    inventoryFiles.WriteAtomic(inventoryReportPath, safePath, safe);
    var reopenedInventory = inventoryFiles.Read(inventoryReportPath);
    Check("Persists ZIP inventory as strict JSON with a source SHA-256", reopenedInventory.Report.EntryCount == safe.EntryCount && reopenedInventory.ArchiveSha256.Length == 64);
    bool staleInventoryRejected = false;
    try { inventoryFiles.WriteAtomic(Path.Combine(root, "stale-inventory.json"), safePath, safe with { FileCount = safe.FileCount + 1 }); }
    catch (InvalidDataException) { staleInventoryRejected = true; }
    Check("Refuses to persist an inventory object that no longer matches the source archive", staleInventoryRejected);

    var verifiedInventory = inventoryFiles.VerifyAgainstArchive(inventoryReportPath, safePath);
    Check("Revalidates a saved ZIP inventory against the unchanged source archive", verifiedInventory.EntryCount == safe.EntryCount);
    string candidateExportPath = Path.Combine(root, "candidate-export");
    string sourceHashBeforeExport = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(safePath)));
    var exportManifest = new ZipArchiveCandidateExportService().ExportCandidates(safePath, candidateExportPath);
    string exportedGlbPath = Path.Combine(candidateExportPath, "models", "hero.glb");
    string exportedGlbHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exportedGlbPath)));
    Check("Exports inventoried candidate bytes into a new staged directory with per-file SHA-256 evidence",
        exportManifest.ExportedFileCount == safe.AssetCandidates.Count &&
        File.ReadAllText(Path.Combine(candidateExportPath, "textures", "albedo.dds")) == "fixture" &&
        exportManifest.Files.Any(item => item.ArchivePath == "models/hero.glb" && item.Sha256 == exportedGlbHash) &&
        File.Exists(Path.Combine(candidateExportPath, "candidate-export-manifest.json")) &&
        exportManifest.SourceArchiveSha256 == sourceHashBeforeExport &&
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(safePath))) == sourceHashBeforeExport);

    var exportService = new ZipArchiveCandidateExportService();
    var verifiedExport = exportService.VerifyExport(candidateExportPath, safePath);
    Check("Verifies candidate export source provenance and every listed output hash", verifiedExport.ExportedFileCount == exportManifest.ExportedFileCount);
    string signatureArchivePath = Path.Combine(root, "signature-candidates.zip");
    byte[] glbJson = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}} ");
    byte[] validGlb = new byte[48];
    Encoding.ASCII.GetBytes("glTF").CopyTo(validGlb, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(validGlb.AsSpan(4, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(validGlb.AsSpan(8, 4), (uint)validGlb.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(validGlb.AsSpan(12, 4), (uint)glbJson.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(validGlb.AsSpan(16, 4), 0x4E4F534A);
    glbJson.CopyTo(validGlb, 20);

    byte[] validDds = new byte[132];
    Encoding.ASCII.GetBytes("DDS ").CopyTo(validDds, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(4, 4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(8, 4), 0x100F);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(12, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(16, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(20, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(76, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(80, 4), 0x40);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(88, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(92, 4), 0x00FF0000);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(96, 4), 0x0000FF00);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(100, 4), 0x000000FF);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(104, 4), 0xFF000000);
    BinaryPrimitives.WriteUInt32LittleEndian(validDds.AsSpan(108, 4), 0x1000);

    using (var stream = File.Create(signatureArchivePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        byte[] glbHeader = { 0x67, 0x6C, 0x54, 0x46, 0x02, 0x00, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00 };
        using (var output = zip.CreateEntry("models/verified.glb").Open()) output.Write(validGlb);
        using (var output = zip.CreateEntry("textures/valid.dds").Open()) output.Write(validDds);
        using (var output = zip.CreateEntry("textures/mislabeled.dds").Open()) output.Write(glbHeader);
        using (var output = zip.CreateEntry("textures/truncated.dds").Open()) output.Write(new byte[] { 0x44, 0x44, 0x53, 0x20 });
        using (var output = zip.CreateEntry("models/mesh.obj").Open()) output.Write(new byte[] { 0x76, 0x20, 0x30, 0x20, 0x30, 0x20, 0x30 });
        using (var output = zip.CreateEntry("textures/opaque.xpr2").Open()) output.Write(new byte[] { 0x01, 0x02, 0x03, 0x04 });
    }
    string signatureExportPath = Path.Combine(root, "signature-export");
    var signatureExport = new ZipArchiveCandidateExportService().ExportCandidates(signatureArchivePath, signatureExportPath);
    var signatureInspection = new ZipArchiveCandidateAssetInspectionService().Inspect(signatureExportPath, signatureArchivePath);
    Check("Connects verified ZIP exports to bounded content-signature classification",
        signatureExport.ExportedFileCount == 6 &&
        signatureInspection.AssetInventory.FilesClassified == 6 &&
        signatureInspection.SignatureVerifiedCount == 2 &&
        signatureInspection.SignatureExtensionMismatchCount == 1 &&
        signatureInspection.MalformedSignatureCount == 1 &&
        signatureInspection.ExtensionOnlyCandidateCount == 1 &&
        signatureInspection.UnknownCount == 1 &&
        signatureInspection.StructuralChecks.Count == 3 &&
        signatureInspection.StructurallyValidCount == 2 &&
        signatureInspection.StructurallyInvalidCount == 1);
    Check("Retains relative archive paths and distinguishes signature evidence from extension-only candidates",
        signatureInspection.AssetInventory.Files.Any(item =>
            item.RelativePath == "models/verified.glb" && item.Evidence == SourceAssetEvidence.SignatureVerified) &&
        signatureInspection.AssetInventory.Files.Any(item =>
            item.RelativePath == "models/mesh.obj" && item.Evidence == SourceAssetEvidence.ExtensionCandidate) &&
        signatureInspection.AssetInventory.Files.Any(item =>
            item.RelativePath == "textures/mislabeled.dds" && item.Evidence == SourceAssetEvidence.SignatureExtensionMismatch));

    Check("Runs existing GLB and DDS structural inspectors only after signature recognition",
        signatureInspection.StructuralChecks.Any(item =>
            item.RelativePath == "models/verified.glb" && item.Kind == SourceAssetKind.GltfBinary && item.IsValid) &&
        signatureInspection.StructuralChecks.Any(item =>
            item.RelativePath == "textures/valid.dds" && item.Kind == SourceAssetKind.DdsTexture && item.IsValid) &&
        signatureInspection.StructuralChecks.Any(item =>
            item.RelativePath == "textures/mislabeled.dds" && item.Kind == SourceAssetKind.GltfBinary && !item.IsValid));
    byte[] triangleBuffer = new byte[104];
    float[] triangleValues =
    {
        0, 0, 0, 1, 0, 0, 0, 1, 0,
        0, 0, 1, 0, 0, 1, 0, 0, 1,
        0, 0, 1, 0, 1, 0
    };
    for (int i = 0; i < triangleValues.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(triangleBuffer.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(triangleValues[i]));
    BinaryPrimitives.WriteUInt16LittleEndian(triangleBuffer.AsSpan(96, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(triangleBuffer.AsSpan(98, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(triangleBuffer.AsSpan(100, 2), 2);
    BitmapSource onePixel = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
        new byte[] { 0, 0, 255, 255 }, 4);
    onePixel.Freeze();
    var pngEncoder = new PngBitmapEncoder();
    pngEncoder.Frames.Add(BitmapFrame.Create(onePixel));
    using var pngStream = new MemoryStream();
    pngEncoder.Save(pngStream);
    byte[] pngImage = pngStream.ToArray();
    int pngPadding = (4 - pngImage.Length % 4) % 4;
    byte[] triangleBinary = new byte[triangleBuffer.Length + pngImage.Length + pngPadding];
    triangleBuffer.CopyTo(triangleBinary, 0);
    pngImage.CopyTo(triangleBinary, triangleBuffer.Length);

    var triangleGlbDocument = new
    {
        asset = new { version = "2.0" },
        buffers = new[] { new { byteLength = triangleBuffer.Length + pngImage.Length } },
        bufferViews = new object[]
        {
            new { buffer = 0, byteOffset = 0, byteLength = 36 },
            new { buffer = 0, byteOffset = 36, byteLength = 36 },
            new { buffer = 0, byteOffset = 72, byteLength = 24 },
            new { buffer = 0, byteOffset = 96, byteLength = 6 },
            new { buffer = 0, byteOffset = 104, byteLength = pngImage.Length }
        },
        accessors = new object[]
        {
            new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3", min = new[] { 0f, 0f, 0f }, max = new[] { 1f, 1f, 0f } },
            new { bufferView = 1, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 2, componentType = 5126, count = 3, type = "VEC2" },
            new { bufferView = 3, componentType = 5123, count = 3, type = "SCALAR" }
        },
        images = new[] { new { bufferView = 4, mimeType = "image/png" } },
        textures = new[] { new { source = 0 } },
        materials = new[]
        {
            new
            {
                name = "HeroPaint",
                pbrMetallicRoughness = new
                {
                    baseColorTexture = new { index = 0, texCoord = 0 },
                    baseColorFactor = new[] { 1.0, 0.5, 0.25, 1.0 },
                    metallicFactor = 0.25,
                    roughnessFactor = 0.75
                },
                alphaMode = "MASK",
                alphaCutoff = 0.4,
                doubleSided = true
            }
        },
        meshes = new[]
        {
            new
            {
                primitives = new[]
                {
                    new
                    {
                        attributes = new Dictionary<string, int>
                        {
                            ["POSITION"] = 0, ["NORMAL"] = 1, ["TEXCOORD_0"] = 2
                        },
                        indices = 3,
                        material = 0,
                        mode = 4
                    }
                }
            }
        },
        nodes = new[] { new { mesh = 0 } },
        scenes = new[] { new { nodes = new[] { 0 } } },
        scene = 0
    };
    byte[] triangleJson = JsonSerializer.SerializeToUtf8Bytes(triangleGlbDocument);
    int triangleJsonPadding = (4 - triangleJson.Length % 4) % 4;
    int triangleJsonLength = triangleJson.Length + triangleJsonPadding;
    byte[] triangleGlb = new byte[12 + 8 + triangleJsonLength + 8 + triangleBinary.Length];
    Encoding.ASCII.GetBytes("glTF").CopyTo(triangleGlb, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(4, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(8, 4), (uint)triangleGlb.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(12, 4), (uint)triangleJsonLength);
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(16, 4), 0x4E4F534A);
    triangleJson.CopyTo(triangleGlb, 20);
    triangleGlb.AsSpan(20 + triangleJson.Length, triangleJsonPadding).Fill(0x20);
    int triangleBinHeader = 20 + triangleJsonLength;
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(triangleBinHeader, 4), (uint)triangleBinary.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(triangleGlb.AsSpan(triangleBinHeader + 4, 4), 0x004E4942);
    triangleBinary.CopyTo(triangleGlb, triangleBinHeader + 8);

    string conversionArchivePath = Path.Combine(root, "glb-conversion.zip");
    using (var stream = File.Create(conversionArchivePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var output = zip.CreateEntry("models/triangle.glb").Open()) output.Write(triangleGlb);
        using (var output = zip.CreateEntry("models/broken.glb").Open())
            output.Write(new byte[] { 0x67, 0x6C, 0x54, 0x46, 0x02, 0x00, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00 });
    }
    string conversionExportPath = Path.Combine(root, "glb-conversion-export");
    _ = new ZipArchiveCandidateExportService().ExportCandidates(conversionArchivePath, conversionExportPath);
    string conversionOutputPath = Path.Combine(root, "glb-conversion-output");
    var conversionReport = new ZipArchiveGlbCandidateConversionService().ConvertVerifiedCandidates(
        conversionExportPath, conversionArchivePath, conversionOutputPath);
    Console.WriteLine("GLB conversion item diagnostics: " + JsonSerializer.Serialize(conversionReport.Items));
    Check("Routes verified ZIP GLB candidates through PSMB conversion and typed AssetScene validation",
        conversionReport.GlbCandidatesFound == 2 &&
        conversionReport.PsmbConversionsPassed == 1 &&
        conversionReport.AssetSceneImportsPassed == 1 &&
        conversionReport.MaterialsImported == 1 &&
        conversionReport.TexturesImported == 1 &&
        conversionReport.Items.Any(item => item.ArchivePath == "models/triangle.glb" &&
            item.StructuralValidationPassed && item.PsmbProductionReaderValidationPassed &&
            item.AssetSceneValidationPassed && item.VerticesWritten == 3 && item.TrianglesWritten == 1 &&
            item.MaterialsImported == 1 && item.TexturesImported == 1 &&
            item.OutputMaterialExtractionDirectory == "models/triangle.psmb.glb-materials") &&
        conversionReport.Items.Any(item => item.ArchivePath == "models/broken.glb" &&
            !item.StructuralValidationPassed && !item.PsmbProductionReaderValidationPassed));
    string convertedPsmbPath = Path.Combine(conversionOutputPath, "models", "triangle.psmb");
    string convertedScenePath = convertedPsmbPath + ".assetscene.json";
    AssetScene? glbAssetScene = File.Exists(convertedScenePath) ? AssetSceneJson.Read(convertedScenePath) : null;
    Check("Publishes PSMB, conversion audit, enriched AssetScene JSON and aggregate conversion manifest",
        File.Exists(convertedPsmbPath) &&
        File.Exists(convertedPsmbPath + ".json") &&
        glbAssetScene is not null &&
        File.Exists(Path.Combine(conversionOutputPath, "models", "triangle.psmb.glb-materials", "materials.json")) &&
        File.Exists(Path.Combine(conversionOutputPath, "models", "triangle.psmb.glb-materials", "image_0000.png")) &&
        File.Exists(Path.Combine(conversionOutputPath, ZipArchiveGlbCandidateConversionService.ManifestFileName)) &&
        (glbAssetScene is null || AssetSceneValidator.Validate(glbAssetScene).IsValid));
    if (glbAssetScene is not null)
    {
        MaterialAsset glbMaterial = glbAssetScene.Materials.Single(item => item.Name == "HeroPaint");
        TextureAsset glbTexture = glbAssetScene.Textures.Single();
        Check("Maps glTF PBR factors, alpha mode, double-sided state and decoded sRGB base-color texture into AssetScene",
            glbMaterial.Alpha == AlphaMode.Cutout &&
            glbMaterial.TwoSided &&
            Math.Abs(glbMaterial.Parameters["metallicFactor"][0] - 0.25f) < 0.0001f &&
            Math.Abs(glbMaterial.Parameters["roughnessFactor"][0] - 0.75f) < 0.0001f &&
            Math.Abs(glbMaterial.Parameters["baseColorFactor"][1] - 0.5f) < 0.0001f &&
            glbMaterial.TextureSlots.TryGetValue("baseColor", out string? baseColorTextureId) &&
            baseColorTextureId == glbTexture.Id &&
            glbAssetScene.Meshes.SelectMany(mesh => mesh.SubMeshes).Any(subMesh => subMesh.MaterialId == glbMaterial.Id) &&
            glbTexture.Format == TextureFormat.Bgra8 &&
            glbTexture.ColorSpace == ColorSpace.Srgb &&
            glbTexture.Width == 1 && glbTexture.Height == 1 && glbTexture.Data.Length == 4);
    }

    string objConversionArchivePath = Path.Combine(root, "obj-conversion.zip");
    string objSource = """
        mtllib hero.mtl
        o Hero
        v 0 0 0
        v 1 0 0
        v 0 1 0
        vt 0 0
        vt 1 0
        vt 0 1
        vn 0 0 1
        usemtl HeroMaterial
        f 1/1/1 2/2/1 3/3/1
        """;
    string mtlSource = """
        newmtl HeroMaterial
        Ka 0.1 0.1 0.1
        Kd 1.0 1.0 1.0
        Ks 0.0 0.0 0.0
        Ns 16
        d 1.0
        illum 2
        map_Kd albedo.png
        map_Bump -bm 0.5 albedo.png
        map_Ke albedo.png
        map_d albedo.png
        map_Pr albedo.png
        """;
    using (var stream = File.Create(objConversionArchivePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var output = new StreamWriter(zip.CreateEntry("models/hero.obj").Open())) output.Write(objSource);
        using (var output = new StreamWriter(zip.CreateEntry("models/hero.mtl").Open())) output.Write(mtlSource);
        using (var output = zip.CreateEntry("models/albedo.png").Open()) output.Write(pngImage);
        using (var output = new StreamWriter(zip.CreateEntry("models/bad.obj").Open())) output.Write("not a valid OBJ mesh");
    }
    string objConversionExportPath = Path.Combine(root, "obj-conversion-export");
    ZipArchiveCandidateExportManifest objExportManifest =
        new ZipArchiveCandidateExportService().ExportCandidates(objConversionArchivePath, objConversionExportPath);
    string objConversionOutputPath = Path.Combine(root, "obj-conversion-output");
    ZipArchiveObjCandidateConversionManifest objConversionReport =
        new ZipArchiveObjCandidateConversionService().ConvertVerifiedCandidates(
            objConversionExportPath, objConversionArchivePath, objConversionOutputPath);
    string objAssetScenePath = Path.Combine(objConversionOutputPath, "models", "hero.assetscene.json");
    string objPsmbPath = Path.Combine(objConversionOutputPath, "models", "hero.psmb");
    AssetScene? objAssetScene = File.Exists(objAssetScenePath) ? AssetSceneJson.Read(objAssetScenePath) : null;
    Check("Routes verified ZIP OBJ candidates through MTL texture import, typed AssetScene and PSMB read-back",
        objExportManifest.Files.Any(item => item.ArchivePath == "models/hero.obj") &&
        objExportManifest.Files.Any(item => item.ArchivePath == "models/hero.mtl") &&
        objExportManifest.Files.Any(item => item.ArchivePath == "models/albedo.png") &&
        objConversionReport.ObjCandidatesFound == 2 &&
        objConversionReport.AssetSceneImportsPassed == 1 &&
        objConversionReport.PsmbConversionsPassed == 1 &&
        objConversionReport.MeshesImported == 1 &&
        objConversionReport.VerticesWritten == 3 &&
        objConversionReport.TrianglesWritten == 1 &&
        objConversionReport.MaterialsImported == 1 &&
        objConversionReport.TexturesImported == 2 &&
        objConversionReport.Items.Any(item => item.ArchivePath == "models/bad.obj" &&
            !item.AssetSceneValidationPassed && !item.PsmbProductionReaderValidationPassed) &&
        objAssetScene is not null &&
        AssetSceneValidator.Validate(objAssetScene).IsValid &&
        File.Exists(objPsmbPath) &&
        new IndexedMeshBufferReader().Read(objPsmbPath).TriangleCount == 1);
    if (objAssetScene is not null)
    {
        MaterialAsset objMaterial = objAssetScene.Materials.Single();
        TextureAsset diffuseTexture = objAssetScene.Textures.Single(item => item.ColorSpace == ColorSpace.Srgb);
        TextureAsset normalTexture = objAssetScene.Textures.Single(item => item.ColorSpace == ColorSpace.Linear);
        Check("Preserves archive-relative OBJ provenance and MTL diffuse, normal, emissive, opacity and roughness maps",
            objAssetScene.Meshes.Single().Coordinates == CoordinateSystem.Unknown &&
            objMaterial.Name == "HeroMaterial" &&
            objMaterial.TextureSlots.TryGetValue("diffuse", out string? diffuseTextureId) &&
            diffuseTextureId == diffuseTexture.Id &&
            objMaterial.TextureSlots.TryGetValue("normal", out string? normalTextureId) &&
            normalTextureId == normalTexture.Id &&
            objMaterial.TextureSlots.ContainsKey("emissive") &&
            objMaterial.TextureSlots.ContainsKey("opacity") &&
            objMaterial.TextureSlots.ContainsKey("roughness") &&
            diffuseTexture.Provenance.Source.LogicalPath == "models/albedo.png" &&
            normalTexture.Provenance.Source.LogicalPath == "models/albedo.png" &&
            objAssetScene.Meshes.Single().Provenance.Source.LogicalPath == "models/hero.obj" &&
            diffuseTexture.Format == TextureFormat.Bgra8 &&
            diffuseTexture.Alpha == AlphaMode.Straight &&
            diffuseTexture.ColorSpace == ColorSpace.Srgb &&
            normalTexture.Alpha == AlphaMode.None &&
            normalTexture.ColorSpace == ColorSpace.Linear &&
            diffuseTexture.Width == 1 && diffuseTexture.Height == 1 && diffuseTexture.Data.Length == 4 &&
            normalTexture.Data.SequenceEqual(diffuseTexture.Data));
    }

    string ddsConversionArchivePath = Path.Combine(root, "dds-conversion.zip");
    byte[] validDdsChain = MakeDdsChain("DXT1", 16, 8, 8, 4);
    byte[] malformedDds = new byte[128];
    Encoding.ASCII.GetBytes("DDS ").CopyTo(malformedDds, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(malformedDds.AsSpan(4, 4), 124);
    byte[] bc7Dx10Dds = new byte[164];
    Encoding.ASCII.GetBytes("DDS ").CopyTo(bc7Dx10Dds, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(4, 4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(8, 4), 0x1007);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(12, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(16, 4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(28, 4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(76, 4), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(80, 4), 4);
    Encoding.ASCII.GetBytes("DX10").CopyTo(bc7Dx10Dds, 84);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(108, 4), 0x1000);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(128, 4), 99);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(132, 4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(bc7Dx10Dds.AsSpan(140, 4), 1);
    new Random(707).NextBytes(bc7Dx10Dds.AsSpan(148));
    using (var stream = File.Create(ddsConversionArchivePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var output = zip.CreateEntry("textures/valid.dds").Open()) output.Write(validDdsChain);
        using (var output = zip.CreateEntry("textures/bc7-srgb.dds").Open()) output.Write(bc7Dx10Dds);
        using (var output = zip.CreateEntry("textures/malformed.dds").Open()) output.Write(malformedDds);
    }
    string ddsConversionExportPath = Path.Combine(root, "dds-conversion-export");
    _ = new ZipArchiveCandidateExportService().ExportCandidates(
        ddsConversionArchivePath, ddsConversionExportPath);
    string ddsConversionOutputPath = Path.Combine(root, "dds-conversion-output");
    var ddsConversionReport = await new ZipArchiveDdsCandidateMipPackageService()
        .BuildVerifiedCandidatesAsync(ddsConversionExportPath, ddsConversionArchivePath, ddsConversionOutputPath);
    string validDdsCandidatePath = Path.Combine(ddsConversionExportPath, "textures", "valid.dds");
    string validDdsPackagePath = Path.Combine(ddsConversionOutputPath, "textures", "valid.xenos-mips");
    Check("Routes verified ZIP DDS candidates through complete BC1 Xenos mip packaging and source replay verification",
        ddsConversionReport.DdsCandidatesFound == 3 &&
        ddsConversionReport.PackagesVerified == 1 &&
        ddsConversionReport.MipsPackaged == 4 &&
        ddsConversionReport.TotalTiledBytes > 0 &&
        ddsConversionReport.AssetSceneImportsPassed == 2 &&
        ddsConversionReport.Items.Any(item => item.ArchivePath == "textures/valid.dds" &&
            item.StructuralInspectionPassed && item.PackageVerificationPassed &&
            item.AssetSceneValidationPassed && item.PixelFormat == "BC1/DXT1" &&
            item.MipCount == 4 && item.OutputAssetScenePath == "textures/valid.assetscene.json") &&
        ddsConversionReport.Items.Any(item => item.ArchivePath == "textures/bc7-srgb.dds" &&
            item.StructuralInspectionPassed && !item.PackageVerificationPassed &&
            item.AssetSceneValidationPassed && item.PixelFormat == "DXGI BC7_UNORM_SRGB") &&
        ddsConversionReport.Items.Any(item => item.ArchivePath == "textures/malformed.dds" &&
            !item.StructuralInspectionPassed && !item.PackageVerificationPassed &&
            !item.AssetSceneValidationPassed));
    Check("Publishes independently hashed DDS mip payloads and a source-fingerprinted aggregate manifest",
        File.Exists(Path.Combine(validDdsPackagePath, Xbox360TiledDdsMipPackageWriter.ManifestFileName)) &&
        Enumerable.Range(0, 4).All(level => File.Exists(Path.Combine(validDdsPackagePath, $"mip-{level:D2}.bin"))) &&
        File.Exists(Path.Combine(ddsConversionOutputPath, ZipArchiveDdsCandidateMipPackageService.ManifestFileName)) &&
        Xbox360TiledDdsMipPackageVerifier.Verify(validDdsPackagePath, originalSourcePath: validDdsCandidatePath).MipCount == 4);
    string ddsAssetScenePath = Path.Combine(ddsConversionOutputPath, "textures", "valid.assetscene.json");
    AssetScene ddsAssetScene = AssetSceneJson.Read(ddsAssetScenePath);
    Check("Preserves compressed DDS mip bytes and unknown color/alpha semantics in typed AssetScene",
        AssetSceneValidator.Validate(ddsAssetScene).IsValid &&
        ddsAssetScene.Textures.Count == 1 &&
        ddsAssetScene.Textures[0].Format == TextureFormat.Bc1 &&
        ddsAssetScene.Textures[0].ColorSpace == ColorSpace.Unknown &&
        ddsAssetScene.Textures[0].Alpha == AlphaMode.Unknown &&
        ddsAssetScene.Textures[0].Layout == MemoryLayout.Linear &&
        ddsAssetScene.Textures[0].Mips.Count == 4 &&
        ddsAssetScene.Textures[0].Data.Length == 96);
    AssetScene bc7AssetScene = AssetSceneJson.Read(
        Path.Combine(ddsConversionOutputPath, "textures", "bc7-srgb.assetscene.json"));
    Check("Preserves BC7 sRGB AssetScene data while explicitly rejecting unsupported Xenos mip packaging",
        AssetSceneValidator.Validate(bc7AssetScene).IsValid &&
        bc7AssetScene.Textures.Single().Format == TextureFormat.Bc7 &&
        bc7AssetScene.Textures.Single().ColorSpace == ColorSpace.Srgb &&
        bc7AssetScene.Textures.Single().Alpha == AlphaMode.Unknown &&
        bc7AssetScene.Textures.Single().Data.Length == 16 &&
        ddsConversionReport.Items.Single(item => item.ArchivePath == "textures/bc7-srgb.dds").AssetSceneValidationPassed &&
        !ddsConversionReport.Items.Single(item => item.ArchivePath == "textures/bc7-srgb.dds").PackageVerificationPassed);

    using var cancelledCandidateInspection = new CancellationTokenSource();
    cancelledCandidateInspection.Cancel();
    bool candidateInspectionCancellationObserved = false;
    try
    {
        _ = new ZipArchiveCandidateAssetInspectionService().Inspect(
            signatureExportPath, signatureArchivePath, cancelledCandidateInspection.Token);
    }
    catch (OperationCanceledException) { candidateInspectionCancellationObserved = true; }
    Check("Honors cancellation before candidate export verification and signature inspection",
        candidateInspectionCancellationObserved);

    string tamperTarget = Path.Combine(candidateExportPath, "textures", "albedo.dds");
    File.WriteAllText(tamperTarget, "tampered");
    bool tamperedCandidateRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { tamperedCandidateRejected = true; }
    File.WriteAllText(tamperTarget, "fixture");
    Check("Rejects candidate export files whose bytes no longer match the manifest SHA-256", tamperedCandidateRejected);
    string unlistedPath = Path.Combine(candidateExportPath, "unlisted.bin");
    File.WriteAllText(unlistedPath, "unexpected");
    bool unlistedCandidateRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { unlistedCandidateRejected = true; }
    File.Delete(unlistedPath);
    Check("Rejects unlisted files added to a candidate export directory", unlistedCandidateRejected);

    string exportManifestPath = Path.Combine(candidateExportPath, "candidate-export-manifest.json");
    string originalExportManifest = File.ReadAllText(exportManifestPath);
    string originalFixtureHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("fixture")));
    string forgedFixtureHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("forgery")));
    File.WriteAllText(tamperTarget, "forgery");
    File.WriteAllText(exportManifestPath,
        originalExportManifest.Replace(originalFixtureHash, forgedFixtureHash, StringComparison.Ordinal));
    bool forgedManifestRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { forgedManifestRejected = true; }
    File.WriteAllText(tamperTarget, "fixture");
    File.WriteAllText(exportManifestPath, originalExportManifest);
    Check("Rejects substituted candidate bytes even when an attacker rewrites the manifest SHA-256", forgedManifestRejected);
    File.WriteAllText(exportManifestPath, originalExportManifest.Replace("\"schema\":", "\"schema\":\"tampered\",\"schema\":", StringComparison.Ordinal));
    bool duplicateExportJsonRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { duplicateExportJsonRejected = true; }
    File.WriteAllText(exportManifestPath, originalExportManifest);
    Check("Rejects duplicate JSON properties in candidate export manifests", duplicateExportJsonRejected);

    File.WriteAllText(exportManifestPath, originalExportManifest.Replace("\"outputPath\": \"models/hero.glb\"", "\"outputPath\": \"../escape.glb\"", StringComparison.Ordinal));
    bool traversalManifestRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { traversalManifestRejected = true; }
    File.WriteAllText(exportManifestPath, originalExportManifest);
    Check("Rejects candidate export manifest paths that traverse outside the export directory", traversalManifestRejected);

    string missingCandidatePath = Path.Combine(candidateExportPath, "models", "hero.glb");
    byte[] missingCandidateBytes = File.ReadAllBytes(missingCandidatePath);
    File.Delete(missingCandidatePath);
    bool missingCandidateRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (FileNotFoundException) { missingCandidateRejected = true; }
    File.WriteAllBytes(missingCandidatePath, missingCandidateBytes);
    Check("Rejects candidate export directories with missing manifest-listed files", missingCandidateRejected);

    string changedSourcePath = Path.Combine(root, "changed-source.zip");
    File.Copy(safePath, changedSourcePath);
    using (var stream = new FileStream(changedSourcePath, FileMode.Append, FileAccess.Write)) stream.WriteByte(0x42);
    bool changedSourceRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, changedSourcePath); }
    catch (InvalidDataException) { changedSourceRejected = true; }
    Check("Rejects candidate exports when the selected source archive fingerprint changes", changedSourceRejected);

    using var cancelledExportVerification = new CancellationTokenSource();
    cancelledExportVerification.Cancel();
    bool exportVerificationCancellationObserved = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath, cancelledExportVerification.Token); }
    catch (OperationCanceledException) { exportVerificationCancellationObserved = true; }
    Check("Honors pre-cancellation during candidate export verification", exportVerificationCancellationObserved);
    bool existingExportRejected = false;
    try { _ = new ZipArchiveCandidateExportService().ExportCandidates(safePath, candidateExportPath); }
    catch (IOException) { existingExportRejected = true; }
    Check("Refuses to merge with or overwrite an existing candidate export directory", existingExportRejected);
    string modifiedArchivePath = Path.Combine(root, "modified.zip");
    File.Copy(safePath, modifiedArchivePath);
    using (var stream = new FileStream(modifiedArchivePath, FileMode.Append, FileAccess.Write)) stream.WriteByte(0x42);
    bool changedArchiveRejected = false;
    try { _ = inventoryFiles.VerifyAgainstArchive(inventoryReportPath, modifiedArchivePath); }
    catch (InvalidDataException) { changedArchiveRejected = true; }
    Check("Rejects a saved inventory when the source archive fingerprint changes", changedArchiveRejected);

    string duplicateJsonPath = Path.Combine(root, "duplicate-inventory-property.json");
    string inventoryJson = File.ReadAllText(inventoryReportPath);
    File.WriteAllText(duplicateJsonPath, inventoryJson.Replace("\"schema\":", "\"schema\":\"tampered\",\"schema\":", StringComparison.Ordinal));
    bool duplicateJsonRejected = false;
    try { _ = inventoryFiles.Read(duplicateJsonPath); }
    catch (InvalidDataException) { duplicateJsonRejected = true; }
    Check("Rejects duplicate JSON properties in saved ZIP inventories", duplicateJsonRejected);

    string hostilePath = Path.Combine(root, "hostile.zip");
    using (var stream = File.Create(hostilePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("../escape.txt");
        zip.CreateEntry("/rooted.txt");
        zip.CreateEntry("safe/item.bin");
        zip.CreateEntry("safe/item.bin");
        zip.CreateEntry("CON.txt");
        zip.CreateEntry("trailing-dot.");
        zip.CreateEntry("trailing-space ");
        zip.CreateEntry("bad<name>.dds");
        var link = zip.CreateEntry("link");
        link.ExternalAttributes = unchecked((int)0xA1FF0000);
    }
    var hostile = new ZipArchiveInventoryService().Inspect(hostilePath);
    Check("Flags traversal, rooted paths, duplicate targets, and Unix symbolic links",
        hostile.UnsafePathCount == 6 && hostile.DuplicatePathCount == 1 && hostile.SymbolicLinkCount == 1 && !hostile.IsSafeToExtractAsListed);

    bool hostileExportRejected = false;
    try { _ = new ZipArchiveCandidateExportService().ExportCandidates(hostilePath, Path.Combine(root, "hostile-export")); }
    catch (InvalidDataException) { hostileExportRejected = true; }
    Check("Blocks candidate export from archives with unsafe paths or duplicate targets", hostileExportRejected);

    string conflictPath = Path.Combine(root, "conflict.zip");
    using (var stream = File.Create(conflictPath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("assets");
        zip.CreateEntry("assets/texture.dds");
    }
    var conflict = new ZipArchiveInventoryService().Inspect(conflictPath);
    Check("Rejects file-versus-directory path conflicts", conflict.PathConflictCount == 1 && !conflict.IsSafeToExtractAsListed);

    string reverseConflictPath = Path.Combine(root, "reverse-conflict.zip");
    using (var stream = File.Create(reverseConflictPath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("assets/texture.dds");
        zip.CreateEntry("assets");
    }
    var reverseConflict = new ZipArchiveInventoryService().Inspect(reverseConflictPath);
    Check("Rejects reverse-ordered file-versus-directory path conflicts", reverseConflict.PathConflictCount == 1 && !reverseConflict.IsSafeToExtractAsListed);

    byte[] validTga = new byte[18 + (2 * 2 * 3)];
    validTga[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(validTga.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(validTga.AsSpan(14, 2), 2);
    validTga[16] = 24;
    for (int i = 18; i < validTga.Length; i++) validTga[i] = (byte)(i * 7);

    string tgaPath = Path.Combine(root, "tiny.tga");
    File.WriteAllBytes(tgaPath, validTga);
    var tgaImport = new TgaAssetSceneImporter().ImportToAssetScene(tgaPath, "textures/tiny.tga");
    Check("Imports structurally valid TGA pixels into a typed BGRA8 AssetScene texture",
        tgaImport.Texture.Format == TextureFormat.Bgra8 &&
        tgaImport.Texture.ColorSpace == ColorSpace.Unknown &&
        tgaImport.Texture.Alpha == AlphaMode.Unknown &&
        tgaImport.Texture.Width == 2 && tgaImport.Texture.Height == 2 &&
        tgaImport.Texture.Data.Length == 16 &&
        AssetSceneValidator.Validate(tgaImport.Scene).IsValid);

    string tgaArchivePath = Path.Combine(root, "tga-candidates.zip");
    using (var stream = File.Create(tgaArchivePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var output = zip.CreateEntry("textures/tiny.tga").Open()) output.Write(validTga);
        using (var output = zip.CreateEntry("textures/fake.tga").Open())
            output.Write(Encoding.ASCII.GetBytes("not a TGA image"));
    }
    string tgaExportPath = Path.Combine(root, "tga-candidate-export");
    _ = new ZipArchiveCandidateExportService().ExportCandidates(tgaArchivePath, tgaExportPath);
    string tgaPackagePath = Path.Combine(root, "tga-xenos-output");
    var tgaPackages = new ZipArchiveTgaCandidatePackageService().BuildVerifiedCandidates(
        tgaExportPath, tgaArchivePath, tgaPackagePath, Xbox360TextureEndianMode.None);
    Check("Builds a replay-verified ZIP TGA Xenos surface and a read-back-validated AssetScene",
        tgaPackages.TgaCandidatesFound == 2 &&
        tgaPackages.PackagesVerified == 1 &&
        tgaPackages.AssetSceneImportsPassed == 1 &&
        tgaPackages.Items.Any(item => item.ArchivePath == "textures/tiny.tga" &&
            item.PackageVerificationPassed && item.AssetSceneValidationPassed &&
            item.OutputPackageDirectory == "textures/tiny.xenos-surface" &&
            item.OutputAssetScenePath == "textures/tiny.assetscene.json") &&
        tgaPackages.Items.Any(item => item.ArchivePath == "textures/fake.tga" &&
            !item.StructuralInspectionPassed && !item.PackageVerificationPassed) &&
        File.Exists(Path.Combine(tgaPackagePath, ZipArchiveTgaCandidatePackageService.ManifestFileName)) &&
        File.Exists(Path.Combine(tgaPackagePath, "textures", "tiny.assetscene.json")));

    bool existingTgaOutputRejected = false;
    try
    {
        _ = new ZipArchiveTgaCandidatePackageService().BuildVerifiedCandidates(
            tgaExportPath, tgaArchivePath, tgaPackagePath, Xbox360TextureEndianMode.None);
    }
    catch (IOException) { existingTgaOutputRejected = true; }
    Check("Refuses to overwrite an existing ZIP TGA conversion output", existingTgaOutputRejected);

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    bool cancellationObserved = false;
    try { new ZipArchiveInventoryService().Inspect(safePath, cancelled.Token); }
    catch (OperationCanceledException) { cancellationObserved = true; }
    Check("Honors cancellation before opening an archive", cancellationObserved);
}
finally { Directory.Delete(root, recursive: true); }

void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine("PASS " + name); }
    else { failed++; Console.WriteLine("FAIL " + name); }
}
Console.WriteLine($"ZIP archive inventory: {passed} passed, {failed} failed.");
if (failed != 0) Environment.Exit(1);
