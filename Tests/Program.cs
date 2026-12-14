using System.Text.Json;
using PortingStudio.Models;
using PortingStudio.Services;
using System.Windows.Media;
using System.Windows.Media.Imaging;

int passed = 0, failed = 0;
string temp = Path.Combine(Path.GetTempPath(), "PortingStudioRegression_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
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

    string project = Path.Combine(temp, "DemoGame"); Directory.CreateDirectory(project);
    Directory.CreateDirectory(Path.Combine(project, "Models")); Directory.CreateDirectory(Path.Combine(project, "Textures"));
    string ppm = Path.Combine(project, "Textures", "tiny.ppm");
    File.WriteAllText(ppm, "P3\n2 2\n255\n255 0 0  0 255 0\n0 0 255  255 255 255\n");
    string alphaPng = Path.Combine(project, "Textures", "alpha.png");
    BitmapSource alphaBitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 255, 0 }, 4);
    var alphaEncoder = new PngBitmapEncoder();
    alphaEncoder.Frames.Add(BitmapFrame.Create(alphaBitmap));
    using (var alphaStream = File.Create(alphaPng)) alphaEncoder.Save(alphaStream);
    string mtl = Path.Combine(project, "Models", "tiny.mtl");
    File.WriteAllText(mtl, "newmtl Demo\nKa 0 0 0\nKd 1 1 1\nKs 0 0 0\nNs 20\nNi 1.45\nmap_Kd ../Textures/tiny.ppm\n");
    string obj = Path.Combine(project, "Models", "tiny.obj");
    File.WriteAllText(obj, "mtllib tiny.mtl\no Quad\ng Front\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nvn 0 0 1\nusemtl Demo\nf -4/-4/-1 -3/-3/-1 -2/-2/-1 -1/-1/-1\n");

    string spacedModelDirectory = Path.Combine(project, "Models With Spaces");
    Directory.CreateDirectory(spacedModelDirectory);
    string spacedTexturePath = Path.Combine(spacedModelDirectory, "albedo map.ppm");
    File.WriteAllText(spacedTexturePath, "P3\n1 1\n255\n255 255 255\n");
    string spacedMtlPath = Path.Combine(spacedModelDirectory, "materials library.mtl");
    File.WriteAllText(spacedMtlPath,
        "newmtl \"Spaced Material\"\nKd 1 1 1\nmap_Kd -clamp on -o -1 0 0 \"albedo map.ppm\"\n");
    string spacedObjPath = Path.Combine(spacedModelDirectory, "quoted model.obj");
    File.WriteAllText(spacedObjPath,
        "mtllib \"materials library.mtl\"\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl \"Spaced Material\"\nf 1 2 3\n");
    ObjMeshData spacedMaterialMesh = new ObjMeshLoader().Load(spacedObjPath);
    Check("OBJ preview resolves quoted material-library and texture paths with spaces and map options",
        spacedMaterialMesh.Materials.TryGetValue("Spaced Material", out ObjMaterialDefinition? spacedMaterial) &&
        string.Equals(spacedMaterial?.DiffuseTexturePath, spacedTexturePath, StringComparison.OrdinalIgnoreCase));
    string malformedMapLibrary = Path.Combine(spacedModelDirectory, "malformed-map.mtl");
    File.WriteAllText(malformedMapLibrary,
        "newmtl Broken Map\nmap_Kd \"unterminated texture name\nnewmtl Valid After Error\nKd 0.25 0.5 0.75\n");
    Dictionary<string, ObjMaterialDefinition> recoveredMaterials =
        new ObjMaterialLoader().Load(new[] { malformedMapLibrary });
    Check("OBJ material loader skips malformed quoted texture map and continues later materials",
        recoveredMaterials.ContainsKey("Broken Map") &&
        recoveredMaterials.TryGetValue("Valid After Error", out ObjMaterialDefinition? recoveredMaterial) &&
        recoveredMaterial?.DiffuseColor == Color.FromRgb(64, 128, 191));
    File.WriteAllText(Path.Combine(project, "empty.bin"), "");
    File.WriteAllText(Path.Combine(project, "copy.txt"), "same"); Directory.CreateDirectory(Path.Combine(project, "other")); File.WriteAllText(Path.Combine(project, "other", "copy.txt"), "same");
    File.WriteAllText(Path.Combine(project, "opaque.fbx"), "synthetic unsupported model fixture");

    var scanner = new DirectoryAnalyzer();
    ScanReport scan = await scanner.AnalyzeAsync(project);
    Check("Directory scanning includes nested and spaced asset paths",
        scan.Files.Any(f => f.RelativePath == "Models With Spaces/quoted model.obj") &&
        scan.Files.Any(f => f.RelativePath == "Models With Spaces/albedo map.ppm") &&
        scan.Files.Any(f => f.RelativePath == "other/copy.txt") &&
        scan.Files.Any(f => f.RelativePath == "opaque.fbx"));

    using (var cancelledScan = new CancellationTokenSource())
    {
        cancelledScan.Cancel();
        bool cancellationObserved = false;
        try { await scanner.AnalyzeAsync(project, cancelledScan.Token); }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Directory scan honors cancellation before traversal", cancellationObserved);
    }

    if (!OperatingSystem.IsWindows())
    {
        string caseSensitiveRoot = Path.Combine(temp, "case-sensitive-scan");
        Directory.CreateDirectory(Path.Combine(caseSensitiveRoot, "Folder"));
        Directory.CreateDirectory(Path.Combine(caseSensitiveRoot, "folder"));
        File.WriteAllText(Path.Combine(caseSensitiveRoot, "Folder", "upper.txt"), "upper");
        File.WriteAllText(Path.Combine(caseSensitiveRoot, "folder", "lower.txt"), "lower");
        ScanReport caseSensitiveScan = await scanner.AnalyzeAsync(caseSensitiveRoot);
        int upperCasePathIndex = caseSensitiveScan.Files.FindIndex(f => f.RelativePath == "Folder/upper.txt");
        int lowerCasePathIndex = caseSensitiveScan.Files.FindIndex(f => f.RelativePath == "folder/lower.txt");
        Check("Directory scan preserves and deterministically orders case-sensitive paths on Unix",
            caseSensitiveScan.DirectoryCount == 3 && upperCasePathIndex >= 0 &&
            lowerCasePathIndex >= 0 && upperCasePathIndex < lowerCasePathIndex);
    }

    string sfoPath = Path.Combine(project, "PARAM.SFO");
    byte[] sfoFixture = new byte[47];
    sfoFixture[1] = (byte)'P'; sfoFixture[2] = (byte)'S'; sfoFixture[3] = (byte)'F';
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(8, 4), 36);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(12, 4), 42);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(16, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(sfoFixture.AsSpan(20, 2), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(sfoFixture.AsSpan(22, 2), 0x0204);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(24, 4), 5);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(28, 4), 5);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(sfoFixture.AsSpan(32, 4), 0);
    "TITLE\0"u8.CopyTo(sfoFixture.AsSpan(36));
    "Game\0"u8.CopyTo(sfoFixture.AsSpan(42));
    File.WriteAllBytes(sfoPath, sfoFixture);
    string invalidUtf8SfoPath = Path.Combine(project, "invalid-utf8.sfo");
    byte[] invalidUtf8Sfo = (byte[])sfoFixture.Clone();
    invalidUtf8Sfo[42] = 0xFF;
    File.WriteAllBytes(invalidUtf8SfoPath, invalidUtf8Sfo);
    string unterminatedSfoPath = Path.Combine(project, "unterminated-string.sfo");
    byte[] unterminatedSfo = (byte[])sfoFixture.Clone();
    unterminatedSfo[46] = (byte)'!';
    File.WriteAllBytes(unterminatedSfoPath, unterminatedSfo);
    string embeddedNullSfoPath = Path.Combine(project, "embedded-null-string.sfo");
    byte[] embeddedNullSfo = (byte[])sfoFixture.Clone();
    embeddedNullSfo[43] = 0;
    File.WriteAllBytes(embeddedNullSfoPath, embeddedNullSfo);
    string elfPath = Path.Combine(project, "game.elf");
    byte[] elfFixture = new byte[64];
    elfFixture[0] = 0x7F; elfFixture[1] = (byte)'E'; elfFixture[2] = (byte)'L'; elfFixture[3] = (byte)'F';
    elfFixture[4] = 2; elfFixture[5] = 1; elfFixture[6] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfFixture.AsSpan(16, 2), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfFixture.AsSpan(18, 2), 62);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(elfFixture.AsSpan(20, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfFixture.AsSpan(52, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfFixture.AsSpan(54, 2), 56);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfFixture.AsSpan(58, 2), 64);
    File.WriteAllBytes(elfPath, elfFixture);
    File.WriteAllBytes(Path.Combine(project, "raw-elf.bin"), elfFixture);
    string elf32BigEndianPath = Path.Combine(project, "game32-big-endian.elf");
    byte[] elf32BigEndian = new byte[52];
    elf32BigEndian[0] = 0x7F; elf32BigEndian[1] = (byte)'E'; elf32BigEndian[2] = (byte)'L'; elf32BigEndian[3] = (byte)'F';
    elf32BigEndian[4] = 1; elf32BigEndian[5] = 2; elf32BigEndian[6] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(elf32BigEndian.AsSpan(16, 2), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(elf32BigEndian.AsSpan(18, 2), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(elf32BigEndian.AsSpan(20, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(elf32BigEndian.AsSpan(40, 2), 52);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(elf32BigEndian.AsSpan(42, 2), 32);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(elf32BigEndian.AsSpan(46, 2), 40);
    File.WriteAllBytes(elf32BigEndianPath, elf32BigEndian);
    byte[] invalidElfSectionIndex = (byte[])elfFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionIndex.AsSpan(40, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionIndex.AsSpan(58, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionIndex.AsSpan(60, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionIndex.AsSpan(62, 2), 1);
    File.WriteAllBytes(Path.Combine(project, "bad-section-index.elf"), invalidElfSectionIndex);
    byte[] invalidElfSectionType = new byte[192];
    elfFixture.CopyTo(invalidElfSectionType, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionType.AsSpan(40, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionType.AsSpan(58, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionType.AsSpan(60, 2), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionType.AsSpan(62, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidElfSectionType.AsSpan(132, 4), 1);
    File.WriteAllBytes(Path.Combine(project, "bad-section-type.elf"), invalidElfSectionType);
    byte[] invalidElfSectionRange = new byte[192];
    elfFixture.CopyTo(invalidElfSectionRange, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionRange.AsSpan(40, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionRange.AsSpan(58, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionRange.AsSpan(60, 2), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfSectionRange.AsSpan(62, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidElfSectionRange.AsSpan(68, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionRange.AsSpan(88, 8), 188);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionRange.AsSpan(96, 8), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidElfSectionRange.AsSpan(132, 4), 3);
    File.WriteAllBytes(Path.Combine(project, "bad-section-payload-range.elf"), invalidElfSectionRange);
    byte[] invalidElfSectionAlignment = (byte[])invalidElfSectionRange.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionAlignment.AsSpan(88, 8), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionAlignment.AsSpan(96, 8), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSectionAlignment.AsSpan(112, 8), 3);
    File.WriteAllBytes(Path.Combine(project, "bad-section-alignment.elf"), invalidElfSectionAlignment);

    byte[] elfWithSectionNames = new byte[195];
    elfFixture.CopyTo(elfWithSectionNames, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSectionNames.AsSpan(40, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfWithSectionNames.AsSpan(58, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfWithSectionNames.AsSpan(60, 2), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfWithSectionNames.AsSpan(62, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(elfWithSectionNames.AsSpan(128, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(elfWithSectionNames.AsSpan(132, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSectionNames.AsSpan(152, 8), 192);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSectionNames.AsSpan(160, 8), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSectionNames.AsSpan(176, 8), 1);
    elfWithSectionNames[193] = (byte)'x';
    File.WriteAllBytes(Path.Combine(project, "elf-with-section-names.elf"), elfWithSectionNames);
    byte[] invalidElfSectionNameOffset = (byte[])elfWithSectionNames.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidElfSectionNameOffset.AsSpan(128, 4), 3);
    File.WriteAllBytes(Path.Combine(project, "bad-section-name-offset.elf"), invalidElfSectionNameOffset);
    byte[] unterminatedElfSectionName = (byte[])elfWithSectionNames.Clone();
    unterminatedElfSectionName[194] = (byte)'y';
    File.WriteAllBytes(Path.Combine(project, "unterminated-section-name.elf"), unterminatedElfSectionName);
    string invalidElfPath = Path.Combine(project, "bad-program-table.elf");
    byte[] invalidElfFixture = (byte[])elfFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfFixture.AsSpan(32, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidElfFixture.AsSpan(56, 2), 1);
    File.WriteAllBytes(invalidElfPath, invalidElfFixture);
    string elfWithSegmentPath = Path.Combine(project, "elf-with-segment.elf");
    byte[] elfWithSegment = new byte[120];
    elfFixture.CopyTo(elfWithSegment, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(32, 8), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(elfWithSegment.AsSpan(56, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(elfWithSegment.AsSpan(64, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(elfWithSegment.AsSpan(68, 4), 5);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(72, 8), 120);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(80, 8), 0x1000);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(96, 8), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(104, 8), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(elfWithSegment.AsSpan(112, 8), 1);
    File.WriteAllBytes(elfWithSegmentPath, elfWithSegment);
    byte[] validElfEntryPoint = (byte[])elfWithSegment.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(validElfEntryPoint.AsSpan(24, 8), 0x1000);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(validElfEntryPoint.AsSpan(104, 8), 0x100);
    File.WriteAllBytes(Path.Combine(project, "valid-entrypoint.elf"), validElfEntryPoint);
    byte[] invalidElfEntryPoint = (byte[])validElfEntryPoint.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfEntryPoint.AsSpan(24, 8), 0x2000);
    File.WriteAllBytes(Path.Combine(project, "invalid-entrypoint.elf"), invalidElfEntryPoint);
    byte[] validSceExecEntryPoint = (byte[])validElfEntryPoint.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(validSceExecEntryPoint.AsSpan(16, 2), 0xFE00);
    File.WriteAllBytes(Path.Combine(project, "valid-sce-exec-entrypoint.elf"), validSceExecEntryPoint);
    byte[] invalidSceDynExecEntryPoint = (byte[])validElfEntryPoint.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidSceDynExecEntryPoint.AsSpan(16, 2), 0xFE10);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidSceDynExecEntryPoint.AsSpan(24, 8), 0x2000);
    File.WriteAllBytes(Path.Combine(project, "invalid-sce-dynexec-entrypoint.elf"), invalidSceDynExecEntryPoint);
    byte[] invalidElfSegment = (byte[])elfWithSegment.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSegment.AsSpan(96, 8), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfSegment.AsSpan(104, 8), 4);
    File.WriteAllBytes(Path.Combine(project, "bad-segment-range.elf"), invalidElfSegment);
    byte[] invalidElfVirtualRange = (byte[])elfWithSegment.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfVirtualRange.AsSpan(80, 8), ulong.MaxValue - 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfVirtualRange.AsSpan(104, 8), 8);
    File.WriteAllBytes(Path.Combine(project, "bad-virtual-range.elf"), invalidElfVirtualRange);
    byte[] invalidElfAlignment = (byte[])elfWithSegment.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidElfAlignment.AsSpan(112, 8), 3);
    File.WriteAllBytes(Path.Combine(project, "bad-segment-alignment.elf"), invalidElfAlignment);
    byte[] incongruentElfAlignment = (byte[])elfWithSegment.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(incongruentElfAlignment.AsSpan(80, 8), 0x1001);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(incongruentElfAlignment.AsSpan(112, 8), 16);
    File.WriteAllBytes(Path.Combine(project, "incongruent-segment-alignment.elf"), incongruentElfAlignment);

    string selfPath = Path.Combine(project, "eboot.self");
    byte[] selfFixture = new byte[160];
    selfFixture[0] = 0x4F; selfFixture[1] = 0x15; selfFixture[2] = 0x3D; selfFixture[3] = 0x1D;
    selfFixture[4] = 0x00; selfFixture[5] = 0x01; selfFixture[6] = 0x01; selfFixture[7] = 0x12;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(12, 2), 128);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(14, 2), 32);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(selfFixture.AsSpan(16, 8), 160);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(24, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(26, 2), 0x22);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(selfFixture.AsSpan(40, 8), 160);
    int embeddedElfOffset = 64;
    selfFixture[embeddedElfOffset] = 0x7F;
    selfFixture[embeddedElfOffset + 1] = (byte)'E';
    selfFixture[embeddedElfOffset + 2] = (byte)'L';
    selfFixture[embeddedElfOffset + 3] = (byte)'F';
    selfFixture[embeddedElfOffset + 4] = 2;
    selfFixture[embeddedElfOffset + 5] = 1;
    selfFixture[embeddedElfOffset + 6] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(selfFixture.AsSpan(embeddedElfOffset + 20, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(embeddedElfOffset + 52, 2), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(embeddedElfOffset + 54, 2), 56);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfFixture.AsSpan(embeddedElfOffset + 58, 2), 64);
    File.WriteAllBytes(selfPath, selfFixture);
    byte[] overlappingSelfFixture = new byte[204];
    selfFixture.AsSpan(0, 32).CopyTo(overlappingSelfFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(overlappingSelfFixture.AsSpan(12, 2), 160);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(16, 8), 204);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(overlappingSelfFixture.AsSpan(24, 2), 2);
    selfFixture.AsSpan(64, 64).CopyTo(overlappingSelfFixture.AsSpan(96, 64));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(40, 8), 192);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(48, 8), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(56, 8), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(72, 8), 196);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(80, 8), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(overlappingSelfFixture.AsSpan(88, 8), 8);
    File.WriteAllBytes(Path.Combine(project, "overlapping-segments.self"), overlappingSelfFixture);
    File.WriteAllBytes(Path.Combine(project, "eboot.bin"), selfFixture);
    string invalidSelfPath = Path.Combine(project, "invalid-segment.sprx");
    byte[] invalidSelfFixture = (byte[])selfFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(invalidSelfFixture.AsSpan(48, 8), 8);
    File.WriteAllBytes(invalidSelfPath, invalidSelfFixture);

    File.WriteAllText(Path.Combine(project, "legacy.hlsl"),
        "// RWTexture2D is only a comment and must not trigger a feature warning\n" +
        "float4 PSMain() : COLOR0 { return float4(1, 0, 0, 1); }\n");
    File.WriteAllText(Path.Combine(project, "compute.hlsl"),
        "#pragma target 5.0\nTexture2D<float4> Input;\nSamplerState LinearSampler;\n" +
        "Texture2DArray<float4> ArrayInput;\nRWTexture2D<float4> Output;\n" +
        "[numthreads(8,8,1)] void CSMain(uint3 id : SV_DispatchThreadID) { }\n");
    File.WriteAllText(Path.Combine(project, "broken-shader.hlsl"),
        "float4 main() { return float4(1, 0, 0, 1);\n");

    string pfsPath = Path.Combine(project, "game.pfs");
    byte[] pfsFixture = new byte[4096];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0, 8), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(8, 8), 20130315);
    pfsFixture[0x1A] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pfsFixture.AsSpan(0x1C, 2), 0x0008);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pfsFixture.AsSpan(0x20, 4), 4096);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0x28, 8), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0x30, 8), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0x38, 8), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0x40, 8), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(pfsFixture.AsSpan(0x48, 8), 0);
    File.WriteAllBytes(pfsPath, pfsFixture);
    byte[] invalidPfsFixture = (byte[])pfsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidPfsFixture.AsSpan(0x20, 4), 3000);
    File.WriteAllBytes(Path.Combine(project, "invalid-block-size.pfs"), invalidPfsFixture);

    byte[] excessivePfsDataBlocks = (byte[])pfsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(excessivePfsDataBlocks.AsSpan(0x38, 8), 2);
    File.WriteAllBytes(Path.Combine(project, "excessive-data-blocks.pfs"), excessivePfsDataBlocks);
    byte[] excessivePfsInodeBlocks = (byte[])pfsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(excessivePfsInodeBlocks.AsSpan(0x40, 8), 2);
    File.WriteAllBytes(Path.Combine(project, "excessive-inode-blocks.pfs"), excessivePfsInodeBlocks);
    File.WriteAllBytes(Path.Combine(project, "truncated-filesystem.pfs"), pfsFixture[..2048]);

    string pkgPath = Path.Combine(project, "game.pkg");
    byte[] pkgFixture = new byte[0x1060];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(0, 4), 0x7F434E54);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(4, 4), 0x81000001);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(12, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(16, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(pkgFixture.AsSpan(22, 2), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(24, 4), 0x1000);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pkgFixture.AsSpan(32, 8), 0x1020);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pkgFixture.AsSpan(40, 8), 0x40);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pkgFixture.AsSpan(48, 8), 0x1020);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pkgFixture.AsSpan(56, 8), 0x40);
    System.Text.Encoding.ASCII.GetBytes("CUSA00001").CopyTo(pkgFixture.AsSpan(64));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(0x1000, 4), 0x1000);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(0x1010, 4), 0x1020);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkgFixture.AsSpan(0x1014, 4), 0x2F);
    int embeddedSfoOffset = 0x1020;
    pkgFixture[embeddedSfoOffset] = 0;
    pkgFixture[embeddedSfoOffset + 1] = (byte)'P';
    pkgFixture[embeddedSfoOffset + 2] = (byte)'S';
    pkgFixture[embeddedSfoOffset + 3] = (byte)'F';
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 8, 4), 36);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 12, 4), 42);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 16, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 22, 2), 0x0204);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 24, 4), 5);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pkgFixture.AsSpan(embeddedSfoOffset + 28, 4), 5);
    "TITLE\0"u8.CopyTo(pkgFixture.AsSpan(embeddedSfoOffset + 36));
    "Game\0"u8.CopyTo(pkgFixture.AsSpan(embeddedSfoOffset + 42));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pkgFixture.AsSpan(0x430, 8), (ulong)pkgFixture.Length);
    File.WriteAllBytes(pkgPath, pkgFixture);
    byte[] encryptedParamSfoPkg = (byte[])pkgFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(encryptedParamSfoPkg.AsSpan(0x1008, 4), 0x80000000);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(encryptedParamSfoPkg.AsSpan(0x100C, 4), 0x00003000);
    File.WriteAllBytes(Path.Combine(project, "encrypted-param.pkg"), encryptedParamSfoPkg);
    byte[] invalidPkgEntryFixture = (byte[])pkgFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(invalidPkgEntryFixture.AsSpan(0x1010, 4), 0xFFFFFFF0);
    File.WriteAllBytes(Path.Combine(project, "invalid-entry-range.pkg"), invalidPkgEntryFixture);
    byte[] outsideBodyPkgFixture = (byte[])pkgFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(outsideBodyPkgFixture.AsSpan(40, 8), 0x10);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outsideBodyPkgFixture.AsSpan(0x1000, 4), 0x1001);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outsideBodyPkgFixture.AsSpan(0x1010, 4), 0x1050);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outsideBodyPkgFixture.AsSpan(0x1014, 4), 0x10);
    File.WriteAllBytes(Path.Combine(project, "outside-body.pkg"), outsideBodyPkgFixture);
    string invalidPkgPath = Path.Combine(project, "invalid-table.pkg");
    byte[] invalidPkgFixture = (byte[])pkgFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(invalidPkgFixture.AsSpan(24, 4), 0xFFFFFFF0);
    File.WriteAllBytes(invalidPkgPath, invalidPkgFixture);
    byte[] psarcFixture = new byte[68];
    "PSAR"u8.CopyTo(psarcFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(4, 4), 0x00010004);
    "zlib"u8.CopyTo(psarcFixture.AsSpan(8, 4));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(12, 4), 64);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(16, 4), 30);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(20, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(24, 4), 65536);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(psarcFixture.AsSpan(28, 4), 0);
    psarcFixture[56] = 4; // 40-bit uncompressed size
    psarcFixture[61] = 64; // 40-bit data offset
    psarcFixture[63] = 4; // one 16-bit stored block size
    psarcFixture[64] = 1; psarcFixture[65] = 2; psarcFixture[66] = 3; psarcFixture[67] = 4;
    File.WriteAllBytes(Path.Combine(project, "game.psarc"), psarcFixture);
    byte[] rawBlockPsarcFixture = (byte[])psarcFixture.Clone();
    rawBlockPsarcFixture[63] = 0; // zero marker means one raw, uncompressed block
    File.WriteAllBytes(Path.Combine(project, "raw-block.psarc"), rawBlockPsarcFixture);
    byte[] oneByteBlockPsarc = new byte[67];
    psarcFixture.AsSpan(0, 62).CopyTo(oneByteBlockPsarc);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(oneByteBlockPsarc.AsSpan(12, 4), 63);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(oneByteBlockPsarc.AsSpan(24, 4), 256);
    oneByteBlockPsarc[61] = 63; oneByteBlockPsarc[62] = 4;
    oneByteBlockPsarc[63] = 1; oneByteBlockPsarc[64] = 2; oneByteBlockPsarc[65] = 3; oneByteBlockPsarc[66] = 4;
    File.WriteAllBytes(Path.Combine(project, "one-byte-block-table.psarc"), oneByteBlockPsarc);
    byte[] fourByteBlockPsarc = new byte[70];
    psarcFixture.AsSpan(0, 62).CopyTo(fourByteBlockPsarc);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(fourByteBlockPsarc.AsSpan(12, 4), 66);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(fourByteBlockPsarc.AsSpan(24, 4), 131072);
    fourByteBlockPsarc[61] = 66;
    fourByteBlockPsarc[65] = 4;
    fourByteBlockPsarc[66] = 1; fourByteBlockPsarc[67] = 2; fourByteBlockPsarc[68] = 3; fourByteBlockPsarc[69] = 4;
    File.WriteAllBytes(Path.Combine(project, "four-byte-block-table.psarc"), fourByteBlockPsarc);
    byte[] invalidPsarcFixture = (byte[])psarcFixture.Clone();
    invalidPsarcFixture[61] = 0xFF;
    File.WriteAllBytes(Path.Combine(project, "invalid-block-range.psarc"), invalidPsarcFixture);

    // Two valid TOC entries with distinct block-table slices but deliberately
    // aliased payload offsets exercise archive-level stored-range validation.
    byte[] overlappingPayloadPsarc = new byte[104];
    psarcFixture.AsSpan(0, 32).CopyTo(overlappingPayloadPsarc);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(overlappingPayloadPsarc.AsSpan(12, 4), 96);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(overlappingPayloadPsarc.AsSpan(20, 4), 2);
    overlappingPayloadPsarc[56] = 4;
    overlappingPayloadPsarc[61] = 96;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(overlappingPayloadPsarc.AsSpan(78, 4), 1);
    overlappingPayloadPsarc[86] = 4;
    overlappingPayloadPsarc[91] = 96;
    overlappingPayloadPsarc[93] = 4;
    overlappingPayloadPsarc[95] = 4;
    for (int i = 96; i < overlappingPayloadPsarc.Length; i++)
        overlappingPayloadPsarc[i] = (byte)(i - 95);
    File.WriteAllBytes(Path.Combine(project, "overlapping-payload.psarc"), overlappingPayloadPsarc);

    byte[] adjacentPayloadPsarc = (byte[])overlappingPayloadPsarc.Clone();
    adjacentPayloadPsarc[91] = 100;
    File.WriteAllBytes(Path.Combine(project, "adjacent-payload.psarc"), adjacentPayloadPsarc);
    File.WriteAllText(Path.Combine(project, "game.sdat"), "container candidate");
        string invalidSfoPath = Path.Combine(project, "broken.sfo");
    File.WriteAllText(invalidSfoPath, "not SFO");
    string invalidOffsetsSfoPath = Path.Combine(project, "bad-offsets.sfo");
    byte[] invalidOffsetsSfo = new byte[20];
    invalidOffsetsSfo[1] = (byte)'P'; invalidOffsetsSfo[2] = (byte)'S'; invalidOffsetsSfo[3] = (byte)'F';
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidOffsetsSfo.AsSpan(8, 4), 20);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidOffsetsSfo.AsSpan(12, 4), 20);
    File.WriteAllBytes(invalidOffsetsSfoPath, invalidOffsetsSfo);
    string invalidDataSfoPath = Path.Combine(project, "bad-data-length.sfo");
    byte[] invalidDataSfo = new byte[46];
    invalidDataSfo[1] = (byte)'P'; invalidDataSfo[2] = (byte)'S'; invalidDataSfo[3] = (byte)'F';
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidDataSfo.AsSpan(8, 4), 36);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidDataSfo.AsSpan(12, 4), 42);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidDataSfo.AsSpan(16, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidDataSfo.AsSpan(22, 2), 0x0204);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidDataSfo.AsSpan(24, 4), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidDataSfo.AsSpan(28, 4), 4);
    "TITLE\0"u8.CopyTo(invalidDataSfo.AsSpan(36, 6));
    File.WriteAllBytes(invalidDataSfoPath, invalidDataSfo);
    string unsupportedFormatSfoPath = Path.Combine(project, "unsupported-format.sfo");
    byte[] unsupportedFormatSfo = (byte[])invalidDataSfo.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(unsupportedFormatSfo.AsSpan(24, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(unsupportedFormatSfo.AsSpan(28, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(unsupportedFormatSfo.AsSpan(22, 2), 0x7777);
    File.WriteAllBytes(unsupportedFormatSfoPath, unsupportedFormatSfo);
    string invalidIntegerSfoPath = Path.Combine(project, "invalid-integer.sfo");
    byte[] invalidIntegerSfo = (byte[])unsupportedFormatSfo.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(invalidIntegerSfo.AsSpan(22, 2), 0x0404);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidIntegerSfo.AsSpan(24, 4), 2);
    File.WriteAllBytes(invalidIntegerSfoPath, invalidIntegerSfo);
    string duplicateKeySfoPath = Path.Combine(project, "duplicate-key.sfo");
    byte[] duplicateKeySfo = new byte[68];
    duplicateKeySfo[1] = (byte)'P'; duplicateKeySfo[2] = (byte)'S'; duplicateKeySfo[3] = (byte)'F';
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(8, 4), 52);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(12, 4), 58);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(16, 4), 2);
    for (int entryIndex = 0; entryIndex < 2; entryIndex++)
    {
        int entryOffset = 20 + entryIndex * 16;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(duplicateKeySfo.AsSpan(entryOffset, 2), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(duplicateKeySfo.AsSpan(entryOffset + 2, 2), 0x0204);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(entryOffset + 4, 4), 5);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(entryOffset + 8, 4), 5);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(duplicateKeySfo.AsSpan(entryOffset + 12, 4), (uint)(entryIndex * 5));
    }
    "TITLE\0"u8.CopyTo(duplicateKeySfo.AsSpan(52));
    "Game\0Test\0"u8.CopyTo(duplicateKeySfo.AsSpan(58));
    File.WriteAllBytes(duplicateKeySfoPath, duplicateKeySfo);

    using (var cancelledPpmToken = new CancellationTokenSource())
    {
        cancelledPpmToken.Cancel();
        bool ppmCancellationHonored = false;
        try { new PpmTextureInspector().Inspect(ppm, cancelledPpmToken.Token); }
        catch (OperationCanceledException) { ppmCancellationHonored = true; }
        Check("PPM inspection honors cancellation before reading the source",
            ppmCancellationHonored);
    }

    var converter = new TextureConversionService();
    string cancelledTextureOutput = Path.Combine(temp, "CancelledTextureBatch");
    bool cancelledTextureBatch = false;
    using (var cancelledTextureToken = new CancellationTokenSource())
    {
        cancelledTextureToken.Cancel();
        try
        {
            await converter.ConvertBatchAsync(
                [obj], cancelledTextureOutput, project, "PNG",
                cancellationToken: cancelledTextureToken.Token);
        }
        catch (OperationCanceledException) { cancelledTextureBatch = true; }
    }
    Check("Texture conversion honors cancellation before creating its output folder",
        cancelledTextureBatch && !Directory.Exists(cancelledTextureOutput));
    string excessiveTextureOutput = Path.Combine(temp, "ExcessiveTextureBatch");
    bool excessiveTextureBatchRejected = false;
    try
    {
        await converter.ConvertBatchAsync(
            Enumerable.Repeat(string.Empty, 10_001),
            excessiveTextureOutput, project, "PNG");
    }
    catch (InvalidDataException) { excessiveTextureBatchRejected = true; }
    Check("Texture conversion bounds the number of batch source paths",
        excessiveTextureBatchRejected && !Directory.Exists(excessiveTextureOutput));
    string ddsPath = Path.Combine(project, "Textures", "valid-dxt1.dds");
    byte[] ddsFixture = new byte[136];
    "DDS "u8.CopyTo(ddsFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(4, 4), 124);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(8, 4), 0x1007);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(12, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(16, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(28, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(76, 4), 32);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(80, 4), 4);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(84, 4), 0x31545844);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ddsFixture.AsSpan(108, 4), 0x1000);
    File.WriteAllBytes(ddsPath, ddsFixture);

    byte[] dx10Bc1Fixture = new byte[156];
    ddsFixture.AsSpan(0, 128).CopyTo(dx10Bc1Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc1Fixture.AsSpan(84, 4), 0x30315844);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc1Fixture.AsSpan(128, 4), 71);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc1Fixture.AsSpan(132, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc1Fixture.AsSpan(140, 4), 1);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc1.dds"), dx10Bc1Fixture);

    byte[] dx10Bc2Fixture = new byte[164];
    dx10Bc1Fixture.AsSpan(0, 148).CopyTo(dx10Bc2Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc2Fixture.AsSpan(128, 4), 74);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc2.dds"), dx10Bc2Fixture);

    byte[] dx10Bc3Fixture = (byte[])dx10Bc2Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc3Fixture.AsSpan(128, 4), 77);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc3.dds"), dx10Bc3Fixture);

    byte[] dx10Bc5Fixture = new byte[164];
    dx10Bc1Fixture.AsSpan(0, 148).CopyTo(dx10Bc5Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc5Fixture.AsSpan(128, 4), 83);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc5.dds"), dx10Bc5Fixture);

    byte[] dx10Bc4Fixture = new byte[156];
    dx10Bc1Fixture.AsSpan(0, 148).CopyTo(dx10Bc4Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc4Fixture.AsSpan(128, 4), 80);
    dx10Bc4Fixture[148] = 255;
    dx10Bc4Fixture[149] = 0;
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc4.dds"), dx10Bc4Fixture);

    byte[] dx10Bc4TwoMipFixture = new byte[164];
    dx10Bc4Fixture.AsSpan(0, 156).CopyTo(dx10Bc4TwoMipFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc4TwoMipFixture.AsSpan(8, 4), 0x21007);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc4TwoMipFixture.AsSpan(28, 4), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc4TwoMipFixture.AsSpan(108, 4), 0x401008);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc4-two-mips.dds"), dx10Bc4TwoMipFixture);

    byte[] dx10Bc4SignedFixture = (byte[])dx10Bc4Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc4SignedFixture.AsSpan(128, 4), 81);
    dx10Bc4SignedFixture[148] = 127;
    dx10Bc4SignedFixture[149] = 0x81;
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc4-signed.dds"), dx10Bc4SignedFixture);

    byte[] dx10ArrayFixture = (byte[])dx10Bc1Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10ArrayFixture.AsSpan(140, 4), 2);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-array.dds"), dx10ArrayFixture);

    byte[] dx10CubeFixture = (byte[])dx10Bc1Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10CubeFixture.AsSpan(136, 4), 4);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-cube.dds"), dx10CubeFixture);

    byte[] dx10ReservedMiscFlagFixture = (byte[])dx10Bc1Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10ReservedMiscFlagFixture.AsSpan(136, 4), 1);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-reserved-misc-flag.dds"), dx10ReservedMiscFlagFixture);

    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-truncated.dds"), dx10Bc1Fixture[..140]);
    var dxt1Conversion = await converter.ConvertBatchAsync([ddsPath],
        Path.Combine(temp, "DdsDxt1Decoded"), project, "PNG");
    byte[] dxt1Pixel = new byte[64];
    if (dxt1Conversion[0].Success)
    {
        using var dxt1Stream = File.OpenRead(dxt1Conversion[0].Output);
        BitmapDecoder dxt1Decoder = BitmapDecoder.Create(dxt1Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dxt1Frame = new FormatConvertedBitmap(dxt1Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dxt1Frame.CopyPixels(dxt1Pixel, 16, 0);
    }
    Check("Texture conversion decodes DXT1 DDS blocks",
        dxt1Conversion[0].Success && dxt1Pixel[3] == 255);

    byte[] dxt3Fixture = new byte[144];
    ddsFixture.AsSpan(0, 128).CopyTo(dxt3Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dxt3Fixture.AsSpan(84, 4), 0x33545844);
    Array.Fill(dxt3Fixture, (byte)0xFF, 128, 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt3Fixture.AsSpan(136, 2), 0xF800);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt3Fixture.AsSpan(138, 2), 0x07E0);
    string dxt3Path = Path.Combine(project, "Textures", "dxt3.dds");
    File.WriteAllBytes(dxt3Path, dxt3Fixture);
    var dxt3Conversion = await converter.ConvertBatchAsync([dxt3Path],
        Path.Combine(temp, "DdsDxt3Decoded"), project, "PNG");
    byte[] dxt3Pixel = new byte[64];
    if (dxt3Conversion[0].Success)
    {
        using var dxt3Stream = File.OpenRead(dxt3Conversion[0].Output);
        BitmapDecoder dxt3Decoder = BitmapDecoder.Create(dxt3Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dxt3Frame = new FormatConvertedBitmap(dxt3Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dxt3Frame.CopyPixels(dxt3Pixel, 16, 0);
    }
    Check("Texture conversion decodes DXT3 color and explicit alpha blocks",
        dxt3Conversion[0].Success && dxt3Pixel[2] == 255 && dxt3Pixel[3] == 255);

    byte[] dxt5Fixture = new byte[144];
    ddsFixture.AsSpan(0, 128).CopyTo(dxt5Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dxt5Fixture.AsSpan(84, 4), 0x35545844);
    dxt5Fixture[128] = 255; dxt5Fixture[129] = 0;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt5Fixture.AsSpan(136, 2), 0xF800);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt5Fixture.AsSpan(138, 2), 0x07E0);
    string dxt5Path = Path.Combine(project, "Textures", "dxt5.dds");
    File.WriteAllBytes(dxt5Path, dxt5Fixture);
    var dxt5Conversion = await converter.ConvertBatchAsync([dxt5Path],
        Path.Combine(temp, "DdsDxt5Decoded"), project, "PNG");
    byte[] dxt5Pixel = new byte[64];
    if (dxt5Conversion[0].Success)
    {
        using var dxt5Stream = File.OpenRead(dxt5Conversion[0].Output);
        BitmapDecoder dxt5Decoder = BitmapDecoder.Create(dxt5Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dxt5Frame = new FormatConvertedBitmap(dxt5Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dxt5Frame.CopyPixels(dxt5Pixel, 16, 0);
    }
    Check("Texture conversion decodes DXT5 interpolated alpha blocks",
        dxt5Conversion[0].Success && dxt5Pixel[2] == 255 && dxt5Pixel[3] == 255);
    byte[] dxt2Fixture = (byte[])dxt3Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dxt2Fixture.AsSpan(84, 4), 0x32545844);
    Array.Fill(dxt2Fixture, (byte)0x88, 128, 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt2Fixture.AsSpan(136, 2), 0x8000);
    string dxt2Path = Path.Combine(project, "Textures", "dxt2.dds");
    File.WriteAllBytes(dxt2Path, dxt2Fixture);
    var dxt2Conversion = await converter.ConvertBatchAsync([dxt2Path],
        Path.Combine(temp, "DdsDxt2Decoded"), project, "PNG");
    byte[] dxt2Pixel = new byte[64];
    if (dxt2Conversion[0].Success)
    {
        using var dxt2Stream = File.OpenRead(dxt2Conversion[0].Output);
        BitmapDecoder dxt2Decoder = BitmapDecoder.Create(dxt2Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dxt2Frame = new FormatConvertedBitmap(dxt2Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dxt2Frame.CopyPixels(dxt2Pixel, 16, 0);
    }
    Check("Texture conversion decodes premultiplied-alpha DXT2 DDS blocks",
        dxt2Conversion[0].Success && dxt2Pixel[2] >= 240 && dxt2Pixel[3] == 136);

    byte[] dxt4Fixture = (byte[])dxt5Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dxt4Fixture.AsSpan(84, 4), 0x34545844);
    dxt4Fixture[128] = 128; dxt4Fixture[129] = 0;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dxt4Fixture.AsSpan(136, 2), 0x8000);
    string dxt4Path = Path.Combine(project, "Textures", "dxt4.dds");
    File.WriteAllBytes(dxt4Path, dxt4Fixture);
    var dxt4Conversion = await converter.ConvertBatchAsync([dxt4Path],
        Path.Combine(temp, "DdsDxt4Decoded"), project, "PNG");
    byte[] dxt4Pixel = new byte[64];
    if (dxt4Conversion[0].Success)
    {
        using var dxt4Stream = File.OpenRead(dxt4Conversion[0].Output);
        BitmapDecoder dxt4Decoder = BitmapDecoder.Create(dxt4Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dxt4Frame = new FormatConvertedBitmap(dxt4Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dxt4Frame.CopyPixels(dxt4Pixel, 16, 0);
    }
    Check("Texture conversion decodes premultiplied-alpha DXT4 DDS blocks",
        dxt4Conversion[0].Success && dxt4Pixel[2] >= 240 && dxt4Pixel[3] == 128);
    byte[] bc5Fixture = new byte[144];
    ddsFixture.AsSpan(0, 128).CopyTo(bc5Fixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bc5Fixture.AsSpan(84, 4), 0x32495441);
    bc5Fixture[128] = 255; bc5Fixture[129] = 0;
    bc5Fixture[136] = 128; bc5Fixture[137] = 0;
    File.WriteAllBytes(Path.Combine(project, "Textures", "bc5-ati2.dds"), bc5Fixture);
    byte[] bc5SignedFixture = (byte[])bc5Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bc5SignedFixture.AsSpan(84, 4), 0x53354342);
    bc5SignedFixture[128] = 127; bc5SignedFixture[129] = 0x81;
    bc5SignedFixture[136] = 0; bc5SignedFixture[137] = 0x81;
    File.WriteAllBytes(Path.Combine(project, "Textures", "bc5-signed.dds"), bc5SignedFixture);

    var bc5Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "bc5-ati2.dds")],
        Path.Combine(temp, "DdsBc5Decoded"), project, "PNG");
    byte[] bc5Pixel = new byte[64];
    if (bc5Conversion[0].Success)
    {
        using var bc5Stream = File.OpenRead(bc5Conversion[0].Output);
        BitmapDecoder bc5Decoder = BitmapDecoder.Create(bc5Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bc5Frame = new FormatConvertedBitmap(bc5Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        bc5Frame.CopyPixels(bc5Pixel, 16, 0);
    }
    Check("Texture conversion decodes unsigned BC5/ATI2 two-channel blocks",
        bc5Conversion[0].Success && bc5Pixel[2] == 255 && bc5Pixel[1] == 128 && bc5Pixel[3] == 255);

    var bc5SignedConversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "bc5-signed.dds")],
        Path.Combine(temp, "DdsBc5SignedDecoded"), project, "PNG");
    byte[] bc5SignedPixel = new byte[64];
    if (bc5SignedConversion[0].Success)
    {
        using var bc5SignedStream = File.OpenRead(bc5SignedConversion[0].Output);
        BitmapDecoder bc5SignedDecoder = BitmapDecoder.Create(bc5SignedStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bc5SignedFrame = new FormatConvertedBitmap(bc5SignedDecoder.Frames[0], PixelFormats.Bgra32, null, 0);
        bc5SignedFrame.CopyPixels(bc5SignedPixel, 16, 0);
    }
    Check("Texture conversion decodes signed BC5S channel endpoints",
        bc5SignedConversion[0].Success && bc5SignedPixel[2] == 255 &&
        bc5SignedPixel[1] is >= 127 and <= 128 && bc5SignedPixel[3] == 255);

    var dx10Bc1Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc1.dds")],
        Path.Combine(temp, "DdsDx10Bc1Decoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC1 using the extended-header payload offset",
        dx10Bc1Conversion.Count == 1 && dx10Bc1Conversion[0].Success &&
        File.Exists(dx10Bc1Conversion[0].Output));

    var dx10ReservedMiscFlagConversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-reserved-misc-flag.dds")],
        Path.Combine(temp, "DdsDx10ReservedMiscFlag"), project, "PNG");
    Check("Texture conversion rejects reserved DX10 miscFlag bits",
        dx10ReservedMiscFlagConversion.Count == 1 &&
        !dx10ReservedMiscFlagConversion[0].Success &&
        dx10ReservedMiscFlagConversion[0].Message.Contains("reserved", StringComparison.OrdinalIgnoreCase));

    var dx10Bc2Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc2.dds")],
        Path.Combine(temp, "DdsDx10Bc2Decoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC2 explicit-alpha blocks",
        dx10Bc2Conversion.Count == 1 && dx10Bc2Conversion[0].Success &&
        File.Exists(dx10Bc2Conversion[0].Output));

    var dx10Bc3Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc3.dds")],
        Path.Combine(temp, "DdsDx10Bc3Decoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC3 interpolated-alpha blocks",
        dx10Bc3Conversion.Count == 1 && dx10Bc3Conversion[0].Success &&
        File.Exists(dx10Bc3Conversion[0].Output));

    var dx10Bc5Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc5.dds")],
        Path.Combine(temp, "DdsDx10Bc5Decoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC5 unsigned blocks",
        dx10Bc5Conversion.Count == 1 && dx10Bc5Conversion[0].Success &&
        File.Exists(dx10Bc5Conversion[0].Output));

    byte[] dx10Bc5SignedFixture = (byte[])dx10Bc5Fixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dx10Bc5SignedFixture.AsSpan(128, 4), 84);
    File.WriteAllBytes(Path.Combine(project, "Textures", "dx10-bc5-signed.dds"), dx10Bc5SignedFixture);
    var dx10Bc5SignedConversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc5-signed.dds")],
        Path.Combine(temp, "DdsDx10Bc5SignedDecoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC5 signed blocks",
        dx10Bc5SignedConversion.Count == 1 && dx10Bc5SignedConversion[0].Success &&
        File.Exists(dx10Bc5SignedConversion[0].Output));

    var dx10Bc4Conversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc4.dds")],
        Path.Combine(temp, "DdsDx10Bc4Decoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC4 unsigned single-channel blocks",
        dx10Bc4Conversion.Count == 1 && dx10Bc4Conversion[0].Success &&
        File.Exists(dx10Bc4Conversion[0].Output));

    byte[] dx10Bc4Pixel = new byte[64];
    if (dx10Bc4Conversion[0].Success)
    {
        using var dx10Bc4Stream = File.OpenRead(dx10Bc4Conversion[0].Output);
        BitmapDecoder dx10Bc4Decoder = BitmapDecoder.Create(dx10Bc4Stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var dx10Bc4Frame = new FormatConvertedBitmap(dx10Bc4Decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        dx10Bc4Frame.CopyPixels(dx10Bc4Pixel, 16, 0);
    }
    Check("DX10 BC4 preview expands its single channel to opaque grayscale",
        dx10Bc4Conversion[0].Success && dx10Bc4Pixel[0] == 255 &&
        dx10Bc4Pixel[1] == 255 && dx10Bc4Pixel[2] == 255 && dx10Bc4Pixel[3] == 255);

    var dx10Bc4SignedConversion = await converter.ConvertBatchAsync(
        [Path.Combine(project, "Textures", "dx10-bc4-signed.dds")],
        Path.Combine(temp, "DdsDx10Bc4SignedDecoded"), project, "PNG");
    Check("Texture conversion decodes DX10 BC4 signed single-channel blocks",
        dx10Bc4SignedConversion.Count == 1 && dx10Bc4SignedConversion[0].Success &&
        File.Exists(dx10Bc4SignedConversion[0].Output));

    byte[] xboxTiledFixture = new byte[164];
    ddsFixture.AsSpan(0, 128).CopyTo(xboxTiledFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(84, 4), 0x584F4258);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(128, 4), 71);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(132, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(140, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(148, 4), 0x00000002);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(152, 4), 4096);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(156, 4), 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
        xboxTiledFixture.AsSpan(160, 4), 0x12345678);
    string xboxTiledPath = Path.Combine(project, "Textures", "xbox-tiled.dds");
    File.WriteAllBytes(xboxTiledPath, xboxTiledFixture);
    var xboxTiledConversion = await converter.ConvertBatchAsync(
        [xboxTiledPath], Path.Combine(temp, "XboxDdsShouldNotDecode"), project, "PNG");
    Check("Texture conversion refuses Xbox-specific tiled DDS instead of treating it as linear DXT",
        !xboxTiledConversion[0].Success &&
        xboxTiledConversion[0].Message.Contains("Xbox-specific DDS header", StringComparison.Ordinal) &&
        xboxTiledConversion[0].Message.Contains("tile mode", StringComparison.Ordinal));

    string truncatedXboxDdsPath = Path.Combine(project, "Textures", "truncated-xbox-header.dds");
    File.WriteAllBytes(truncatedXboxDdsPath, xboxTiledFixture[..140]);
    var truncatedXboxDdsConversion = await converter.ConvertBatchAsync(
        [truncatedXboxDdsPath], Path.Combine(temp, "TruncatedXboxDdsShouldNotDecode"), project, "PNG");
    Check("Texture conversion rejects truncated Xbox DDS extension metadata",
        !truncatedXboxDdsConversion[0].Success &&
        truncatedXboxDdsConversion[0].Message.Contains("Xbox DDS extension header is truncated", StringComparison.Ordinal));
    byte[] cubemapDdsFixture = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cubemapDdsFixture.AsSpan(112, 4), 0x00000200);
    File.WriteAllBytes(Path.Combine(project, "Textures", "cubemap.dds"), cubemapDdsFixture);
    byte[] volumeDdsFixture = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(volumeDdsFixture.AsSpan(8, 4), 0x00801007);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(volumeDdsFixture.AsSpan(24, 4), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(volumeDdsFixture.AsSpan(112, 4), 0x00200000);
    File.WriteAllBytes(Path.Combine(project, "Textures", "volume.dds"), volumeDdsFixture);
    string multiFrameTiffPath = Path.Combine(project, "Textures", "multi-frame.tif");
    var multiFrameTiff = new TiffBitmapEncoder();
    byte[] tiffPixelA = [255, 0, 0, 255];
    byte[] tiffPixelB = [0, 255, 0, 255];
    multiFrameTiff.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, tiffPixelA, 4)));
    multiFrameTiff.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, tiffPixelB, 4)));
    using (var tiffStream = File.Create(multiFrameTiffPath))
        multiFrameTiff.Save(tiffStream);

    string truncatedDdsPath = Path.Combine(project, "Textures", "truncated.dds");
    File.WriteAllBytes(truncatedDdsPath, ddsFixture[..130]);
    byte[] mipDdsFixture = new byte[152];
    ddsFixture.AsSpan(0, 128).CopyTo(mipDdsFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(mipDdsFixture.AsSpan(8, 4), 0x21007);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(mipDdsFixture.AsSpan(28, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(mipDdsFixture.AsSpan(108, 4), 0x401008);
    string mipDdsPath = Path.Combine(project, "Textures", "valid-mip-chain.dds");
    File.WriteAllBytes(mipDdsPath, mipDdsFixture);
    byte[] missingMipCaps = (byte[])mipDdsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(missingMipCaps.AsSpan(108, 4), 0x1000);
    string missingMipCapsPath = Path.Combine(project, "Textures", "missing-mip-caps.dds");
    File.WriteAllBytes(missingMipCapsPath, missingMipCaps);
    byte[] invalidMipCount = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidMipCount.AsSpan(8, 4), 0x21007);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(invalidMipCount.AsSpan(28, 4), 4);
    string invalidMipCountPath = Path.Combine(project, "Textures", "invalid-mip-count.dds");
    File.WriteAllBytes(invalidMipCountPath, invalidMipCount);
    byte[] conflictingMipCount = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(conflictingMipCount.AsSpan(28, 4), 2);
    string conflictingMipCountPath = Path.Combine(project, "Textures", "conflicting-mip-count.dds");
    File.WriteAllBytes(conflictingMipCountPath, conflictingMipCount);
    byte[] missingTextureCap = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(missingTextureCap.AsSpan(108, 4), 0);
    string missingTextureCapPath = Path.Combine(project, "Textures", "missing-texture-cap.dds");
    File.WriteAllBytes(missingTextureCapPath, missingTextureCap);


    string topologyNonPlanarPolygonObj = Path.Combine(project, "Models", "topology-nonplanar-polygon.obj");
    File.WriteAllText(topologyNonPlanarPolygonObj,
        "v 0 0 0\nv 2 0 0\nv 2 2 1\nv 0 2 0\nf 1 2 3 4\n");

    ScanReport consoleScan = await scanner.AnalyzeAsync(project);
    Check("Directory analyzer classifies PS4 package containers and PARAM.SFO metadata",
        consoleScan.Files.Any(f => f.Extension == ".pkg" && f.Category == "Archive / Container") &&
        consoleScan.Files.Any(f => f.Extension == ".sfo" && f.Category == "Console Metadata") &&
        consoleScan.Files.Any(f => f.Extension == ".psarc" && f.Category == "Archive / Container") &&
        consoleScan.Files.Any(f => f.Extension == ".pfs" && f.Category == "Archive / Container") &&
        consoleScan.Files.Any(f => f.Extension == ".sdat" && f.Category == "Archive / Container"));
    CompatibilityReport consoleReport = new CompatibilityAnalyzer().Analyze(consoleScan, CompatibilityProfile.BuiltIns[0]);
    AssetValidationResult? nonPlanarAsset = consoleReport.Assets.FirstOrDefault(
        a => a.Asset == "Models/topology-nonplanar-polygon.obj");
    CompatibilityIssue? nonPlanarIssue = consoleReport.Issues.FirstOrDefault(
        issue => issue.Asset == "Models/topology-nonplanar-polygon.obj" &&
                 issue.Category == "Untriangulable OBJ polygons");
    Console.WriteLine($"DIAG non-planar compatibility asset: status={nonPlanarAsset?.StructuralStatus ?? "<missing>"}, fanPossible={nonPlanarAsset?.FanTriangulationStructurallyPossible?.ToString() ?? "<null>"}, notes={string.Join(" | ", nonPlanarAsset?.Notes ?? [])}; issue={nonPlanarIssue?.Category ?? "<missing>"}");
    Check("Compatibility analysis marks non-planar polygons structurally invalid",
        nonPlanarAsset?.StructuralStatus == "Invalid" &&
        nonPlanarAsset.FanTriangulationStructurallyPossible == false);
    Check("Compatibility analysis reports untriangulable OBJ polygons",
        nonPlanarAsset?.Notes.Any(note => note.Contains("Untriangulable polygons", StringComparison.OrdinalIgnoreCase)) == true &&
        nonPlanarIssue is not null);
    Check("Compatibility analyzer inspects DXT1 DDS dimensions and compressed mip payload",
        consoleReport.Assets.Any(a => a.Asset == "Textures/valid-dxt1.dds" &&
            a.StructuralStatus == "Header inspected" && a.Width == 4 && a.Height == 4 &&
            a.BitsPerPixel == 4 && a.Notes.Any(n => n.Contains("DXT1") && n.Contains("payload bytes: 8"))));

    Check("Compatibility analyzer structurally inspects DX10 BC1 DDS payloads",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-bc1.dds" &&
            a.StructuralStatus == "Header inspected" && a.Width == 4 && a.Height == 4 &&
            a.BitsPerPixel == 4 && a.Notes.Any(n => n.Contains("DXGI BC1_UNORM") && n.Contains("payload bytes: 8"))));
    Check("Compatibility analyzer exposes DX10 BC4 single-channel mip estimates",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-bc4.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.EstimatedBc4MipChainBytes == 8));
    Check("Compatibility analyzer uses the DDS-declared BC4 mip count",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-bc4-two-mips.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.EstimatedBc4MipChainBytes == 16));
    Check("Compatibility analyzer structurally inspects DX10 BC5 DDS payloads",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-bc5.dds" &&
            a.StructuralStatus == "Header inspected" && a.BitsPerPixel == 8 &&
            a.Notes.Any(n => n.Contains("DXGI BC5_UNORM") && n.Contains("payload bytes: 16"))));
    Check("Compatibility analyzer rejects DX10 DDS arrays without array-aware payload accounting",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-array.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("texture arrays require array-aware", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects DX10 DDS cubemaps without face-aware payload accounting",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-cube.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("cubemaps require face-aware", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects reserved DX10 miscFlag bits",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-reserved-misc-flag.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("reserved", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects truncated DX10 DDS extended headers",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dx10-truncated.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("DX10 extended header is truncated", StringComparison.OrdinalIgnoreCase))));

    Check("Compatibility analyzer identifies Xbox DDS extension metadata without claiming to untile it",
        consoleReport.Assets.Any(a => a.Asset == "Textures/xbox-tiled.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("Xbox-specific DDS extension detected") &&
                n.Contains("tile mode") && n.Contains("XDK/GDK generation"))));
    Check("Compatibility analyzer reports truncated Xbox DDS extension headers",
        consoleReport.Assets.Any(a => a.Asset == "Textures/truncated-xbox-header.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("Xbox DDS extension header is truncated"))));
    Check("Compatibility analyzer recognizes DXT2 and DXT4 premultiplied-alpha formats",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dxt2.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("DXT2"))) &&
        consoleReport.Assets.Any(a => a.Asset == "Textures/dxt4.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("DXT4"))));
    Check("Raster and PPM assets expose BC5 planning estimates",
        consoleReport.Assets.Any(a => a.Asset == "Textures/tiny.ppm" &&
            a.EstimatedBc5MipChainBytes == 32) &&
        consoleReport.Assets.Any(a => a.Asset == "Textures/alpha.png" &&
            a.EstimatedBc5MipChainBytes == 16));
    Check("DDS alternative compressed estimates respect the declared mip count",
        consoleReport.Assets.Any(a => a.Asset == "Textures/valid-mip-chain.dds" &&
            a.EstimatedBc1MipChainBytes == 24 &&
            a.EstimatedBc2MipChainBytes == 48 &&
            a.EstimatedBc3MipChainBytes == 48 &&
            a.EstimatedBc5MipChainBytes == 48));
    Check("Compatibility analyzer exposes BC2/DXT3 alternative mip-chain estimates",
        consoleReport.Assets.Any(a => a.Asset == "Textures/dxt3.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.EstimatedBc2MipChainBytes == 16));
    Check("Compatibility analyzer recognizes unsigned and signed BC5 DDS formats and exposes BC5 memory estimates",
        consoleReport.Assets.Any(a => a.Asset == "Textures/bc5-ati2.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("ATI2/BC5")) &&
            a.EstimatedBc5MipChainBytes == 16) &&
        consoleReport.Assets.Any(a => a.Asset == "Textures/bc5-signed.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("BC5S")) &&
            a.EstimatedBc5MipChainBytes == 16));
    string compressedTextureHtml = Path.Combine(temp, "compressed-texture-report.html");
    string compressedTextureJson = Path.Combine(temp, "compressed-texture-report.json");
    CompatibilityReportExporter.ExportHtml(consoleReport, compressedTextureHtml);
    CompatibilityReportExporter.ExportJson(consoleReport, compressedTextureJson);
    Check("HTML and JSON reports expose aggregate compressed texture estimates",
        File.ReadAllText(compressedTextureHtml).Contains("Alternative block-compressed planning totals") &&
        File.ReadAllText(compressedTextureHtml).Contains("BC2/DXT3") &&
        File.ReadAllText(compressedTextureHtml).Contains("BC4:") &&
        File.ReadAllText(compressedTextureJson).Contains("EstimatedTextureBc2MipChainBytes") &&
        File.ReadAllText(compressedTextureJson).Contains("EstimatedTextureBc4MipChainBytes"));
    Check("Compatibility report aggregates BC1/BC2/BC3/BC4/BC5 texture planning totals",
        consoleReport.EstimatedTextureBc1MipChainBytes ==
            consoleReport.Assets.Sum(a => a.EstimatedBc1MipChainBytes ?? 0) &&
        consoleReport.EstimatedTextureBc2MipChainBytes ==
            consoleReport.Assets.Sum(a => a.EstimatedBc2MipChainBytes ?? 0) &&
        consoleReport.EstimatedTextureBc3MipChainBytes ==
            consoleReport.Assets.Sum(a => a.EstimatedBc3MipChainBytes ?? 0) &&
        consoleReport.EstimatedTextureBc4MipChainBytes ==
            consoleReport.Assets.Sum(a => a.EstimatedBc4MipChainBytes ?? 0) &&
        consoleReport.EstimatedTextureBc5MipChainBytes ==
            consoleReport.Assets.Sum(a => a.EstimatedBc5MipChainBytes ?? 0) &&
        consoleReport.EstimatedTextureBc2MipChainBytes >= 48);
    Check("Compatibility analyzer rejects truncated DDS compressed payload",
        consoleReport.Assets.Any(a => a.Asset == "Textures/truncated.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("payload is truncated", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer explicitly rejects unsupported DDS cubemaps and volume textures",
        consoleReport.Assets.Any(a => a.Asset == "Textures/cubemap.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("cubemaps and volume textures", StringComparison.OrdinalIgnoreCase))) &&
        consoleReport.Assets.Any(a => a.Asset == "Textures/volume.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("cubemaps and volume textures", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer validates DDS mip-chain payload and capability flags",
        consoleReport.Assets.Any(a => a.Asset == "Textures/valid-mip-chain.dds" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("mip levels: 3") && n.Contains("payload bytes: 24"))));
    Check("Compatibility analyzer rejects DDS mip counts exceeding the possible dimension chain",
        consoleReport.Assets.Any(a => a.Asset == "Textures/invalid-mip-count.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("possible mip chain", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects DDS mip counts that conflict with header flags",
        consoleReport.Assets.Any(a => a.Asset == "Textures/conflicting-mip-count.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("conflicts with its header flags", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects DDS mip chains without matching capability flags",
        consoleReport.Assets.Any(a => a.Asset == "Textures/missing-mip-caps.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("COMPLEX and MIPMAP", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects DDS without texture capability flag",
        consoleReport.Assets.Any(a => a.Asset == "Textures/missing-texture-cap.dds" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("texture capability", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer validates PARAM.SFO header and bounded index tables",
        consoleReport.Assets.Any(a => a.Asset == "PARAM.SFO" && a.StructuralStatus == "Valid" &&
            a.AssetType == "PARAM.SFO metadata" && a.Notes.Any(n => n == "TITLE: Game")));
    Check("Compatibility analyzer marks malformed SFO metadata invalid",
        consoleReport.Assets.Any(a => a.Asset == "broken.sfo" && a.StructuralStatus == "Invalid"));
    Check("Compatibility analyzer rejects malformed UTF-8 in PARAM.SFO string fields",
        consoleReport.Assets.Any(a => a.Asset == "invalid-utf8.sfo" &&
            a.StructuralStatus == "Invalid"));
    Check("Compatibility analyzer rejects SFO strings without a terminal NUL",
        consoleReport.Assets.Any(a => a.Asset == "unterminated-string.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("terminal NUL", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects embedded NUL bytes in SFO strings",
        consoleReport.Assets.Any(a => a.Asset == "embedded-null-string.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("embedded NUL", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects SFO index-table offsets outside the file",
        consoleReport.Assets.Any(a => a.Asset == "bad-offsets.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("offsets are invalid", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PARAM.SFO data length larger than its allocation",
        consoleReport.Assets.Any(a => a.Asset == "bad-data-length.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("invalid data length", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects unsupported PARAM.SFO data formats",
        consoleReport.Assets.Any(a => a.Asset == "unsupported-format.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("unsupported data format", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects non-four-byte PARAM.SFO integer values",
        consoleReport.Assets.Any(a => a.Asset == "invalid-integer.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("32-bit integer data length", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects duplicate PARAM.SFO keys",
        consoleReport.Assets.Any(a => a.Asset == "duplicate-key.sfo" &&
            a.StructuralStatus == "Invalid" &&
            a.Notes.Any(n => n.Contains("duplicate key name", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer reports encrypted PKG PARAM.SFO without decoding ciphertext",
        consoleReport.Assets.Any(a => a.Asset == "encrypted-param.pkg" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("0 plaintext, 1 encrypted", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("3:1", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("PARAM.SFO entry is encrypted", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer inspects PS4 PKG header ranges without claiming extraction",
        consoleReport.Assets.Any(a => a.Asset == "game.pkg" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("PS4 PKG header magic verified", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("Embedded PARAM.SFO: TITLE: Game", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("1 plaintext, 0 encrypted", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("decryption", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer inspects PS4 PFS superblock and block metadata",
        consoleReport.Assets.Any(a => a.Asset == "game.pfs" &&
            a.StructuralStatus == "Superblock inspected" &&
            a.Notes.Any(n => n.Contains("PFS version 1; block size 4096", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects invalid PS4 PFS block sizes",
        consoleReport.Assets.Any(a => a.Asset == "invalid-block-size.pfs" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("power of two between 4 KiB and 32 MiB", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PFS data-block counts beyond the filesystem block count",
        consoleReport.Assets.Any(a => a.Asset == "excessive-data-blocks.pfs" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("data-block or inode-block count exceeds", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PFS inode-block counts beyond the filesystem block count",
        consoleReport.Assets.Any(a => a.Asset == "excessive-inode-blocks.pfs" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("data-block or inode-block count exceeds", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PFS images shorter than their declared block span",
        consoleReport.Assets.Any(a => a.Asset == "truncated-filesystem.pfs" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("declares 4,096 filesystem bytes", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer inspects PSARC TOC and block-size table bounds",
        consoleReport.Assets.Any(a => a.Asset == "game.psarc" &&
            a.StructuralStatus == "Header and table inspected" &&
            a.Notes.Any(n => n.Contains("PSARC version 0x00010004", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("summed stored block bytes: 4", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer accounts for PSARC zero-sized raw block markers",
        consoleReport.Assets.Any(a => a.Asset == "raw-block.psarc" &&
            a.StructuralStatus == "Header and table inspected" &&
            a.Notes.Any(n => n.Contains("summed stored block bytes: 4", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects non-standard PSARC block-table widths and unused entries",
        consoleReport.Assets.Any(a => a.Asset == "one-byte-block-table.psarc" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("not aligned to its entry width", StringComparison.OrdinalIgnoreCase))) &&
        consoleReport.Assets.Any(a => a.Asset == "four-byte-block-table.psarc" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("unreferenced block entries", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PSARC block payload ranges outside the archive",
        consoleReport.Assets.Any(a => a.Asset == "invalid-block-range.psarc" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("stored data range outside the archive", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects overlapping PSARC stored payload ranges but accepts adjacent ranges",
        consoleReport.Assets.Any(a => a.Asset == "overlapping-payload.psarc" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("overlapping stored data ranges", StringComparison.OrdinalIgnoreCase))) &&
        consoleReport.Assets.Any(a => a.Asset == "adjacent-payload.psarc" &&
            a.StructuralStatus == "Header and table inspected"));
    Check("Compatibility analyzer rejects PS4 PKG entry tables outside the file",
        consoleReport.Assets.Any(a => a.Asset == "invalid-table.pkg" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("entry table extends beyond the file", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PS4 PKG file-table payload ranges outside the package",
        consoleReport.Assets.Any(a => a.Asset == "invalid-entry-range.pkg" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("file-table entry 0", StringComparison.OrdinalIgnoreCase) &&
                n.Contains("payload range outside", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects PS4 PKG payloads outside the declared body but inside the file",
        consoleReport.Assets.Any(a => a.Asset == "outside-body.pkg" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("outside the declared package body range", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer inspects ELF class, byte order and bounded headers",
        consoleReport.Assets.Any(a => a.Asset == "game.elf" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("ELF64 little-endian", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF program-header tables extending beyond the file",
        consoleReport.Assets.Any(a => a.Asset == "bad-program-table.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("program-header table extends beyond the file", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer supports ELF32 big-endian header layouts",
        consoleReport.Assets.Any(a => a.Asset == "game32-big-endian.elf" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("ELF32 big-endian", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer detects ELF content in generic BIN files by magic",
        consoleReport.Assets.Any(a => a.Asset == "raw-elf.bin" &&
            a.AssetType == "ELF executable/object" &&
            a.StructuralStatus == "Header inspected"));
    Check("Compatibility analyzer inspects ELF PT_LOAD program headers",
        consoleReport.Assets.Any(a => a.Asset == "elf-with-segment.elf" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("1 PT_LOAD", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer accepts an ELF entry point inside an executable PT_LOAD segment",
        consoleReport.Assets.Any(a => a.Asset == "valid-entrypoint.elf" &&
            a.StructuralStatus == "Header inspected"));
    Check("Compatibility analyzer rejects an ELF entry point outside executable PT_LOAD memory",
        consoleReport.Assets.Any(a => a.Asset == "invalid-entrypoint.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("entry point is not contained in an executable PT_LOAD", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer validates entry points in PS4 ET_SCE_EXEC files",
        consoleReport.Assets.Any(a => a.Asset == "valid-sce-exec-entrypoint.elf" &&
            a.StructuralStatus == "Header inspected"));
    Check("Compatibility analyzer rejects invalid entry points in PS4 ET_SCE_DYNEXEC files",
        consoleReport.Assets.Any(a => a.Asset == "invalid-sce-dynexec-entrypoint.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("entry point is not contained in an executable PT_LOAD", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer validates ELF section-name offsets against the string table",
        consoleReport.Assets.Any(a => a.Asset == "elf-with-section-names.elf" &&
            a.StructuralStatus == "Header inspected") &&
        consoleReport.Assets.Any(a => a.Asset == "bad-section-name-offset.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("name offset is outside the section-name string table", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF section names without an in-table NUL terminator",
        consoleReport.Assets.Any(a => a.Asset == "unterminated-section-name.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("NUL-terminated", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF section-name indices outside the section table",
        consoleReport.Assets.Any(a => a.Asset == "bad-section-index.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("section-name string-table index is outside", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer requires ELF section-name indices to reference SHT_STRTAB",
        consoleReport.Assets.Any(a => a.Asset == "bad-section-type.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("does not reference an SHT_STRTAB section", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF file-backed section payloads extending beyond the file",
        consoleReport.Assets.Any(a => a.Asset == "bad-section-payload-range.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("section header 0 file-backed range extends beyond the file", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects non-power-of-two ELF section alignment",
        consoleReport.Assets.Any(a => a.Asset == "bad-section-alignment.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("non-power-of-two sh_addralign", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF program segments extending beyond the file",
        consoleReport.Assets.Any(a => a.Asset == "bad-segment-range.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("file-backed segment extends beyond the file", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects ELF PT_LOAD virtual memory ranges beyond the address space",
        consoleReport.Assets.Any(a => a.Asset == "bad-virtual-range.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("virtual memory range exceeds the ELF address space", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects non-power-of-two ELF segment alignment",
        consoleReport.Assets.Any(a => a.Asset == "bad-segment-alignment.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("invalid p_align", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects incongruent ELF segment file and virtual addresses",
        consoleReport.Assets.Any(a => a.Asset == "incongruent-segment-alignment.elf" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("incongruent file and virtual addresses", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer statically inspects shader source while ignoring comments",
        consoleReport.Assets.Any(a => a.Asset == "legacy.hlsl" &&
            a.StructuralStatus == "Source inspected" &&
            !a.Notes.Any(n => n.Contains("Potentially unsupported", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer flags modern shader profiles and compute features",
        consoleReport.Assets.Any(a => a.Asset == "compute.hlsl" &&
            a.StructuralStatus == "Needs preparation" &&
            a.Notes.Any(n => n.Contains("pragma target 5.0 exceeds shader model 3", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("Texture2D", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("SamplerState", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("RWTexture", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects unbalanced shader source delimiters",
        consoleReport.Assets.Any(a => a.Asset == "broken-shader.hlsl" &&
            a.StructuralStatus == "Invalid or unreadable"));
    Check("Compatibility analyzer structurally inspects PS4 SELF segment tables without claiming decryption",
        consoleReport.Assets.Any(a => a.Asset == "eboot.self" &&
            a.StructuralStatus == "Header inspected" &&
            a.Notes.Any(n => n.Contains("Segments: 1", StringComparison.OrdinalIgnoreCase)) &&
            a.Notes.Any(n => n.Contains("Embedded ELF64", StringComparison.OrdinalIgnoreCase))) &&
        consoleReport.Assets.Any(a => a.Asset == "invalid-segment.sprx" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("stored payload range", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer rejects overlapping PS4 SELF segment payloads",
        consoleReport.Assets.Any(a => a.Asset == "overlapping-segments.self" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("overlapping stored payload ranges", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer detects SELF content in an eboot.bin file by magic",
        consoleReport.Assets.Any(a => a.Asset == "eboot.bin" &&
            a.AssetType == "PS4 SELF/SPRX executable container" &&
            a.StructuralStatus == "Header inspected"));

    string topologyInvalidFaceObj = Path.Combine(project, "Models", "topology-invalid-faces.obj");
    File.WriteAllText(topologyInvalidFaceObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 99\nf 1 2\nf 1 2 3\n");
    bool topologyCancellationObserved = false;
    using (var topologyCancellation = new CancellationTokenSource())
    {
        topologyCancellation.Cancel();
        try
        {
            new MeshTopologyAnalyzer().Analyze(topologyInvalidFaceObj, topologyCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            topologyCancellationObserved = true;
        }
    }
    Check("Topology analysis honors cancellation before processing OBJ input", topologyCancellationObserved);

    string oversizedTopologyObj = Path.Combine(temp, "topology-oversized.obj");
    using (var oversizedStream = new FileStream(oversizedTopologyObj, FileMode.Create, FileAccess.Write, FileShare.None))
        oversizedStream.SetLength(256L * 1024 * 1024 + 1);
    bool oversizedTopologyRejected = false;
    try { new MeshTopologyAnalyzer().Analyze(oversizedTopologyObj); }
    catch (InvalidDataException) { oversizedTopologyRejected = true; }
    Check("Topology analysis rejects OBJ files above its 256 MB input limit", oversizedTopologyRejected);

    MeshTopologyResult topologyInvalidFaces = new MeshTopologyAnalyzer().Analyze(topologyInvalidFaceObj);
    Check("Topology analysis counts malformed and out-of-range face references",
        topologyInvalidFaces.InvalidFaceCount == 2 &&
        topologyInvalidFaces.Issues.Any(issue => issue.Name == "Invalid face references" && issue.Count == 2));
    string topologyRejectedPolygonObj = Path.Combine(project, "Models", "topology-rejected-polygon-isolated.obj");
    File.WriteAllText(topologyRejectedPolygonObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 1\nf 1 2 3 4\n");
    MeshTopologyResult rejectedPolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyRejectedPolygonObj);
    Check("Topology does not count vertices from rejected polygons as referenced geometry",
        rejectedPolygonTopology.InvalidPolygonCount == 1 &&
        rejectedPolygonTopology.TriangleCount == 0 &&
        rejectedPolygonTopology.IsolatedVertexCount == 4);


    var inspector = new ObjModelInspector();
    ObjInspectionReport geometry = inspector.Inspect(obj);
    Check("OBJ parsing and negative indices", geometry.VertexCount == 4 && geometry.FaceCount == 1 && geometry.TriangleCount == 2 && geometry.InvalidFaceCount == 0);
    Check("UV and normal references", geometry.MissingUvReferenceCount == 0 && geometry.MissingNormalReferenceCount == 0);
    Check("Object/group/material declarations", geometry.ObjectDeclarationCount == 1 && geometry.GroupDeclarationCount == 1 && geometry.MaterialAssignmentCount == 1);

    string degeneratePreviewObj = Path.Combine(project, "Models", "degenerate-preview.obj");
    File.WriteAllText(degeneratePreviewObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 1 1 2\n");
    ObjMeshData degeneratePreview = new ObjMeshLoader().Load(degeneratePreviewObj);
    Check("OBJ preview reports skipped zero-area triangles without discarding valid geometry",
        degeneratePreview.Parts.Sum(part => part.Mesh.TriangleIndices.Count / 3) == 1 &&
        degeneratePreview.Warnings.Any(warning => warning.Contains("Skipped 1 zero-area triangle", StringComparison.OrdinalIgnoreCase)));

    string vertexColorObj = Path.Combine(project, "Models", "vertex-colors.obj");
    File.WriteAllText(vertexColorObj,
        "v 0 0 0 1 0 0\nv 1 0 0 0 1 0\nv 0 1 0 0 0 1\nf 1 2 3\n");
    ObjMeshData vertexColorPreview = new ObjMeshLoader().Load(vertexColorObj);
    Check("OBJ preview warns when vertex RGB extensions would otherwise be silently discarded",
        vertexColorPreview.Parts.Sum(part => part.Mesh.TriangleIndices.Count / 3) == 1 &&
        vertexColorPreview.Warnings.Any(warning => warning.Contains("vertex/vertices", StringComparison.OrdinalIgnoreCase) &&
            warning.Contains("not yet preserved", StringComparison.OrdinalIgnoreCase)));

    string concavePreviewObj = Path.Combine(project, "Models", "concave-preview.obj");
    File.WriteAllText(concavePreviewObj,
        "v 0 0 0\nv 2 0 0\nv 2 1 0\nv 1 1 0\nv 1 2 0\nv 0 2 0\nf 1 2 3 4 5 6\n");
    ObjMeshData concavePreview = new ObjMeshLoader().Load(concavePreviewObj);
    bool concavePreviewAvoidsNotch = concavePreview.Parts
        .SelectMany(part => Enumerable.Range(0, part.Mesh.TriangleIndices.Count / 3)
            .Select(index =>
            {
                int offset = index * 3;
                var a = part.Mesh.Positions[part.Mesh.TriangleIndices[offset]];
                var b = part.Mesh.Positions[part.Mesh.TriangleIndices[offset + 1]];
                var d = part.Mesh.Positions[part.Mesh.TriangleIndices[offset + 2]];
                return (X: (a.X + b.X + d.X) / 3, Y: (a.Y + b.Y + d.Y) / 3);
            }))
        .All(center => !(center.X > 1.000001 && center.Y > 1.000001));
    Check("OBJ preview ear-clips concave polygons without filling the concave notch",
        concavePreview.Parts.Sum(part => part.Mesh.TriangleIndices.Count / 3) == 4 &&
        concavePreviewAvoidsNotch);

    string oversizedPreviewObj = Path.Combine(project, "Models", "oversized-preview.obj");
    File.WriteAllText(oversizedPreviewObj,
        "v 0 0 0\n" + new string('x', 1_000_001) + "\nf 1 1 1\n");
    bool oversizedPreviewRejected = false;
    try { new ObjMeshLoader().Load(oversizedPreviewObj); }
    catch (InvalidDataException ex)
    {
        oversizedPreviewRejected =
            ex.Message.Contains("preview limit", StringComparison.OrdinalIgnoreCase);
    }
    Check("OBJ preview rejects oversized lines before tokenization",
        oversizedPreviewRejected);

    string collinearConcaveQualityObj = Path.Combine(project, "Models", "quality-concave-collinear.obj");
File.WriteAllText(collinearConcaveQualityObj,
    "v 0 0 0\nv 1 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\nf 1 2 3 4 5 6\n");
MeshQualityResult collinearConcaveQuality = new MeshQualityAnalyzer().Analyze(collinearConcaveQualityObj);
Check("Mesh quality uses ear clipping for concave polygons with collinear corners",
    collinearConcaveQuality.ValidFaceCount == 1 &&
    collinearConcaveQuality.TriangleCount == 3 &&
    collinearConcaveQuality.DegenerateTriangleCount == 0 &&
    collinearConcaveQuality.InvalidFaceCount == 0);

string qualityTopologyLimitObj = Path.Combine(project, "Models", "quality-topology-limit.obj");
    string topologyFace = "f " + string.Join(" ", Enumerable.Range(1, 256));
    string[] topologyLimitLines = Enumerable.Range(1, 256)
        .Select(index => $"v {index} 0 0")
        .Concat(Enumerable.Repeat(topologyFace, 15_626))
        .ToArray();
    File.WriteAllLines(qualityTopologyLimitObj, topologyLimitLines);
    bool qualityTopologyLimitRejected = false;
    try { new MeshQualityAnalyzer().Analyze(qualityTopologyLimitObj); }
    catch (InvalidDataException ex)
    {
        qualityTopologyLimitRejected =
            ex.Message.Contains("edge mesh topology-analysis safety limit", StringComparison.OrdinalIgnoreCase);
    }
    Check("Mesh quality rejects excessive face-edge workloads while parsing", qualityTopologyLimitRejected);

    string qualityObj = Path.Combine(project, "Models", "quality.obj");
    File.WriteAllText(qualityObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 0\nf 1 2 3\nf 1 1 4\n");
    MeshQualityResult quality = new MeshQualityAnalyzer().Analyze(qualityObj);
    Check("Mesh quality detects duplicate positions", quality.DuplicatePositionCount == 1 && quality.UniquePositionCount == 3);

    string repeatedPositionsObj = Path.Combine(project, "Models", "quality-repeated-positions.obj");
    File.WriteAllLines(repeatedPositionsObj, Enumerable.Repeat("v 1 2 3", 15_000));
    MeshQualityResult repeatedPositionsQuality =
        new MeshQualityAnalyzer().Analyze(repeatedPositionsObj);
    Check("Mesh quality handles large repeated-position clusters without quadratic rescanning",
        repeatedPositionsQuality.DuplicatePositionCount == 14_999 &&
        repeatedPositionsQuality.UniquePositionCount == 1);

    string excessivePolygonQualityObj = Path.Combine(project, "Models", "quality-excessive-polygon.obj");
    string[] excessivePolygonLines = Enumerable.Range(1, 257)
        .Select(index => $"v {index} 0 0")
        .Append("f " + string.Join(" ", Enumerable.Range(1, 257)))
        .ToArray();
    File.WriteAllLines(excessivePolygonQualityObj, excessivePolygonLines);
    MeshQualityResult excessivePolygonQuality =
        new MeshQualityAnalyzer().Analyze(excessivePolygonQualityObj);
    Check("Mesh quality rejects polygons above the shared 256-corner triangulation limit",
        excessivePolygonQuality.InvalidFaceCount == 1 &&
        excessivePolygonQuality.TriangleCount == 0);
    Check("Mesh quality detects degenerate triangles", quality.DegenerateTriangleCount == 1 && quality.TriangleCount == 2);

    string largeCoordinateQualityObj = Path.Combine(project, "Models", "quality-large-coordinates.obj");
    File.WriteAllText(largeCoordinateQualityObj,
        "v 0 0 0\nv 100000000000000000000 0 0\nv 0 100000000000000000000 0\nf 1 2 3\n");
    MeshQualityResult largeCoordinateQuality = new MeshQualityAnalyzer().Analyze(largeCoordinateQualityObj);
    Check("Mesh quality uses double-precision area math for large finite coordinates",
        largeCoordinateQuality.ValidFaceCount == 1 &&
        largeCoordinateQuality.TriangleCount == 1 &&
        largeCoordinateQuality.DegenerateTriangleCount == 0 &&
        largeCoordinateQuality.InvalidFaceCount == 0);

    string translatedPrecisionQualityObj = Path.Combine(project, "Models", "quality-translated-precision.obj");
    File.WriteAllText(translatedPrecisionQualityObj,
        "v 100000000 0 0\nv 100000000.0000005 0 0\nv 100000001 0 0\nv 100000000 1 0\nf 1 3 4\n");
    MeshQualityResult translatedPrecisionQuality =
        new MeshQualityAnalyzer().Analyze(translatedPrecisionQualityObj);
    Check("Mesh quality preserves double-precision vertex distinctions at large world offsets",
        translatedPrecisionQuality.DuplicatePositionCount == 1 &&
        translatedPrecisionQuality.UniquePositionCount == 3 &&
        translatedPrecisionQuality.TriangleCount == 1 &&
        translatedPrecisionQuality.DegenerateTriangleCount == 0);

    string tinyScaleQualityObj = Path.Combine(project, "Models", "quality-tiny-scale.obj");
    File.WriteAllText(tinyScaleQualityObj,
        "v 0 0 0\nv 0.000000000001 0 0\nv 0 0.000000000001 0\nf 1 2 3\n");
    MeshQualityResult tinyScaleQuality = new MeshQualityAnalyzer().Analyze(tinyScaleQualityObj);
    Check("Mesh quality evaluates degeneracy relative to local edge scale",
        tinyScaleQuality.TriangleCount == 1 &&
        tinyScaleQuality.DegenerateTriangleCount == 0);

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

string malformedQualityObj = Path.Combine(project, "Models", "quality-malformed.obj");
File.WriteAllText(malformedQualityObj,
    "v 0 0 0\nv NaN 1 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\nf 0 2 3\n");
MeshQualityResult malformedQuality = new MeshQualityAnalyzer().Analyze(malformedQualityObj);
Check("Mesh quality tolerates malformed vertex declarations and counts invalid faces",
    malformedQuality.VertexCount == 3 && malformedQuality.InvalidFaceCount == 2 && malformedQuality.TriangleCount == 1);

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

using (var cancelledObjRead = new CancellationTokenSource())
{
    cancelledObjRead.Cancel();
    bool qualityReadCancelled = false, inspectionReadCancelled = false, previewReadCancelled = false;
    try { new MeshQualityAnalyzer().Analyze(largerQualityObj, cancelledObjRead.Token); }
    catch (OperationCanceledException) { qualityReadCancelled = true; }
    try { new ObjModelInspector().Inspect(largerQualityObj, cancelledObjRead.Token); }
    catch (OperationCanceledException) { inspectionReadCancelled = true; }
    try { new ObjMeshLoader().Load(largerQualityObj, cancelledObjRead.Token); }
    catch (OperationCanceledException) { previewReadCancelled = true; }
    Check("Mesh quality analysis honors cancellation before file processing", qualityReadCancelled);
    Check("OBJ structural inspection honors cancellation before file processing", inspectionReadCancelled);
    Check("OBJ preview loading honors cancellation before file processing", previewReadCancelled);
}

string oversizedQualityLineObj = Path.Combine(project, "Models", "quality-oversized-line.obj");
File.WriteAllText(oversizedQualityLineObj,
    "v 0 0 0\n" + new string('x', 1_000_001) + "\nv 1 0 0\n");
bool oversizedQualityLineRejected = false;
try { new MeshQualityAnalyzer().Analyze(oversizedQualityLineObj); }
catch (InvalidDataException ex)
{
    oversizedQualityLineRejected =
        ex.Message.Contains("line longer than", StringComparison.OrdinalIgnoreCase);
}
Check("Mesh quality rejects oversized OBJ lines with a clear diagnostic",
    oversizedQualityLineRejected);

string oversizedQualityFile = Path.Combine(project, "Models", "quality-oversized-file.obj");
using (var oversizedQualityStream = new FileStream(
    oversizedQualityFile, FileMode.Create, FileAccess.Write, FileShare.None))
    oversizedQualityStream.SetLength(256L * 1024 * 1024 + 1);
bool oversizedQualityFileRejected = false;
try { new MeshQualityAnalyzer().Analyze(oversizedQualityFile); }
catch (InvalidDataException ex)
{
    oversizedQualityFileRejected =
        ex.Message.Contains("256 MB", StringComparison.OrdinalIgnoreCase);
}
Check("Mesh quality rejects OBJ files above its 256 MB input limit",
    oversizedQualityFileRejected);

var issueFloodScan = new ScanReport
{
    RootPath = project,
    Files = Enumerable.Range(0, 10_050)
        .Select(index => new FileRecord(
            $"MissingDiagnostics/asset-{index:D5}.unknown",
            ".unknown", 0, "Unknown"))
        .ToList()
};
CompatibilityReport issueFloodReport = new CompatibilityAnalyzer().Analyze(
    issueFloodScan, CompatibilityProfile.BuiltIns[0]);
Check("Compatibility analyzer bounds retained diagnostics and reports suppressed findings",
    issueFloodReport.Issues.Count == 10_000 &&
    issueFloodReport.Issues[^1].Category == "Diagnostic output limit" &&
    issueFloodReport.Issues[^1].Message.Contains("additional diagnostic entries were suppressed") &&
    issueFloodReport.WarningCount >= 9_999 &&
    issueFloodReport.TotalIssueCount > 10_050);
Check("Compatibility analyzer includes suppressed warning severity in readiness scoring",
    issueFloodReport.ReadinessScore == 0);

ScanReport windingScan = await new DirectoryAnalyzer().AnalyzeAsync(project);
CompatibilityReport windingReport = new CompatibilityAnalyzer().Analyze(windingScan, CompatibilityProfile.BuiltIns[0]);
Check("Compatibility report exposes per-asset winding findings",
    windingReport.Assets.Any(a => a.Asset.EndsWith("quality-inconsistent-winding.obj", StringComparison.OrdinalIgnoreCase) && a.InconsistentWindingEdgeCount == 1));
Check("Compatibility analyzer emits actionable winding warning",
    windingReport.Issues.Any(i => i.Category == "Inconsistent face winding" && i.Severity == "Warning" && i.Recommendation.Contains("recalculate", StringComparison.OrdinalIgnoreCase)));
Check("Compatibility report aggregates winding findings",
    windingReport.TotalInconsistentWindingEdges >= 1);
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
    Check("Topology accepts consistently wound adjacent faces",
        !boundaryTopology.Issues.Any(i => i.Name == "Inconsistent face winding"));

    string topologyWindingObj = Path.Combine(project, "Models", "topology-inconsistent-winding.obj");
    File.WriteAllText(topologyWindingObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 -1 0\nf 1 2 3\nf 1 4 3\n");
    MeshTopologyResult windingTopology = new MeshTopologyAnalyzer().Analyze(topologyWindingObj);
    Check("Topology detects same-direction traversal on a shared manifold edge",
        windingTopology.Issues.Any(i =>
            i.Name == "Inconsistent face winding" && i.Count == 1 && i.Severity == "Warning"));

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

    string topologyNegativePolygonObj = Path.Combine(project, "Models", "topology-negative-polygon.obj");
    File.WriteAllText(topologyNegativePolygonObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf -4 -3 -2 -1\n");
    MeshTopologyResult negativePolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyNegativePolygonObj);
    Check("Topology handles negative OBJ indices in polygon faces",
        negativePolygonTopology.VertexCount == 4 &&
        negativePolygonTopology.TriangleCount == 2 &&
        negativePolygonTopology.BoundaryEdgeCount == 4 &&
        negativePolygonTopology.ZeroLengthEdgeCount == 0);

    string topologyPositivePolygonObj = Path.Combine(project, "Models", "topology-positive-polygon.obj");
    File.WriteAllText(topologyPositivePolygonObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3 4\n");
    MeshTopologyResult positivePolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyPositivePolygonObj);
    Check("Topology triangulates a four-sided polygon into two triangles",
        positivePolygonTopology.TriangleCount == 2 &&
        positivePolygonTopology.BoundaryEdgeCount == 4);

    string topologyConcavePolygonObj = Path.Combine(project, "Models", "topology-concave-polygon.obj");
    File.WriteAllText(topologyConcavePolygonObj,
        "v 0 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\nf 1 2 3 4 5\n");
    MeshTopologyResult concavePolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyConcavePolygonObj);
    Check("Topology ear-clips concave polygons without degenerate fan triangles",
        concavePolygonTopology.TriangleCount == 3 &&
        concavePolygonTopology.BoundaryEdgeCount == 5 &&
        concavePolygonTopology.DegenerateTriangleCount == 0 &&
        concavePolygonTopology.InvalidPolygonCount == 0);

    string topologyOffsetIndicesObj = Path.Combine(project, "Models", "topology-offset-face-indices.obj");
    File.WriteAllText(topologyOffsetIndicesObj,
        "v -10 -10 0\nv -9 -10 0\nv -9 -9 0\nv -10 -9 0\nv -11 -9 0\n" +
        "v 0 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\n" +
        "f 6 7 8 9 10\n");
    MeshTopologyResult offsetIndicesTopology =
        new MeshTopologyAnalyzer().Analyze(topologyOffsetIndicesObj);
    Check("Topology maps ear-clipped face corners to non-sequential OBJ vertex indices",
        offsetIndicesTopology.VertexCount == 10 &&
        offsetIndicesTopology.TriangleCount == 3 &&
        offsetIndicesTopology.BoundaryEdgeCount == 5 &&
        offsetIndicesTopology.IsolatedVertexCount == 5 &&
        offsetIndicesTopology.InvalidPolygonCount == 0);

    string topologyClockwiseConcaveObj = Path.Combine(project, "Models", "topology-clockwise-concave-polygon.obj");
    File.WriteAllText(topologyClockwiseConcaveObj,
        "v 0 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\nf 5 4 3 2 1\n");
    MeshTopologyResult clockwiseConcaveTopology =
        new MeshTopologyAnalyzer().Analyze(topologyClockwiseConcaveObj);
    Check("Topology ear-clips clockwise concave polygons without changing their winding",
        clockwiseConcaveTopology.TriangleCount == 3 &&
        clockwiseConcaveTopology.BoundaryEdgeCount == 5 &&
        clockwiseConcaveTopology.DegenerateTriangleCount == 0 &&
        clockwiseConcaveTopology.InvalidPolygonCount == 0);

    string topologyTranslatedPolygonObj = Path.Combine(project, "Models", "topology-translated-polygon.obj");
    File.WriteAllText(topologyTranslatedPolygonObj,
        "v 1000000000000 1000000000000 1000000000000\n" +
        "v 1000000000002 1000000000000 1000000000000\n" +
        "v 1000000000002 1000000000002 1000000000000\n" +
        "v 1000000000001 1000000000001 1000000000000\n" +
        "v 1000000000000 1000000000002 1000000000000\n" +
        "f 1 2 3 4 5\n");
    MeshTopologyResult translatedPolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyTranslatedPolygonObj);
    Check("Topology triangulates concave polygons at large translated world coordinates",
        translatedPolygonTopology.TriangleCount == 3 &&
        translatedPolygonTopology.InvalidPolygonCount == 0 &&
        translatedPolygonTopology.DegenerateTriangleCount == 0);

    string topologyTinyPolygonObj = Path.Combine(project, "Models", "topology-tiny-scale.obj");
    File.WriteAllText(topologyTinyPolygonObj,
        "v 0 0 0\nv 0.000000000001 0 0\nv 0 0.000000000001 0\nf 1 2 3\n");
    MeshTopologyResult tinyPolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyTinyPolygonObj);
    Check("Topology preserves valid triangles at very small model scales",
        tinyPolygonTopology.TriangleCount == 1 &&
        tinyPolygonTopology.ZeroLengthEdgeCount == 0 &&
        tinyPolygonTopology.DegenerateTriangleCount == 0);

    string topologyInvalidAttributeObj = Path.Combine(project, "Models", "topology-invalid-attribute-index.obj");
    File.WriteAllText(topologyInvalidAttributeObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
        "vt 0 0\n" +
        "vn 0 0 1\n" +
        "f 1/1/1 2/2/1 3/1/1\n" +
        "f 1/1/2 2/2/1 3/1/1\n");
    MeshTopologyResult invalidAttributeTopology =
        new MeshTopologyAnalyzer().Analyze(topologyInvalidAttributeObj);
    Check("Topology rejects face corners with out-of-range OBJ texture-coordinate indices",
        invalidAttributeTopology.TriangleCount == 0 &&
        invalidAttributeTopology.InvalidFaceCount == 2);

    string topologyNegativeAttributeObj = Path.Combine(project, "Models", "topology-negative-attribute-index.obj");
    File.WriteAllText(topologyNegativeAttributeObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
        "vt 0 0\nvt 1 0\nvt 0 1\n" +
        "vn 0 0 1\n" +
        "f -3/-3/-1 -2/-2/-1 -1/-1/-1\n");
    MeshTopologyResult negativeAttributeTopology =
        new MeshTopologyAnalyzer().Analyze(topologyNegativeAttributeObj);
    Check("Topology resolves negative OBJ vertex, texture-coordinate and normal indices",
        negativeAttributeTopology.TriangleCount == 1 &&
        negativeAttributeTopology.InvalidFaceCount == 0);

    string topologyCollinearPolygonObj = Path.Combine(project, "Models", "topology-collinear-polygon.obj");
    File.WriteAllText(topologyCollinearPolygonObj,
        "v 0 0 0\nv 1 0 0\nv 2 0 0\nv 2 2 0\nv 0 2 0\nf 1 2 3 4 5\n");
    MeshTopologyResult collinearPolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyCollinearPolygonObj);
    Check("Topology triangulates polygons with intermediate collinear corners without degenerate triangles",
        collinearPolygonTopology.TriangleCount == 2 &&
        collinearPolygonTopology.DegenerateTriangleCount == 0 &&
        collinearPolygonTopology.InvalidPolygonCount == 0 &&
        collinearPolygonTopology.IsolatedVertexCount == 0);

    MeshTopologyResult nonPlanarPolygonTopology =
        new MeshTopologyAnalyzer().Analyze(topologyNonPlanarPolygonObj);
    ObjPreparationResult nonPlanarPreparation = await new ObjPreparationService().PrepareAsync(
        topologyNonPlanarPolygonObj, project, Path.Combine(temp, "PreparedNonPlanar"));
    Check("OBJ preparation skips non-planar polygons instead of emitting unsafe fan triangles",
        nonPlanarPreparation.TrianglesWritten == 0 &&
        nonPlanarPreparation.InvalidFaces == 1 &&
        !nonPlanarPreparation.Warnings.Any(w => w.Contains("fan triangulation", StringComparison.OrdinalIgnoreCase)));
    Check("Topology excludes non-planar polygons from misleading fan diagnostics",
        nonPlanarPolygonTopology.TriangleCount == 0 &&
        nonPlanarPolygonTopology.InvalidPolygonCount == 1 &&
        nonPlanarPolygonTopology.Issues.Any(i => i.Name == "Untriangulable polygons" && i.Severity == "Error"));

    string topologyMalformedVertexObj = Path.Combine(project, "Models", "topology-malformed-vertex.obj");
    File.WriteAllText(topologyMalformedVertexObj,
        "v 0 0 0\nv invalid 1 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\n");
    MeshTopologyResult malformedVertexTopology =
        new MeshTopologyAnalyzer().Analyze(topologyMalformedVertexObj);
    Check("Topology preserves OBJ index slots after malformed vertex declarations",
        malformedVertexTopology.VertexCount == 4 &&
        malformedVertexTopology.TriangleCount == 1 &&
        malformedVertexTopology.Issues.Any(i =>
            i.Name == "Invalid vertex declarations" && i.Count == 1 && i.Severity == "Error"));
    Check("Topology excludes faces that reference malformed vertex slots",
        malformedVertexTopology.IsolatedVertexCount == 0 &&
        malformedVertexTopology.BoundaryEdgeCount == 3);
    string uv1dObj = Path.Combine(project, "Models", "uv-one-dimensional.obj");
    File.WriteAllText(uv1dObj,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.5\nf 1/1 2/1 3/1\nf 1/1/ 2/1/ 3/1/\n");
    string uv1dOutput = Path.Combine(temp, "UvOneDimensionalPrepared");
    ObjPreparationResult uv1dResult = await new ObjPreparationService()
        .PrepareAsync(uv1dObj, project, uv1dOutput);
    ObjInspectionReport uv1dInspection = new ObjModelInspector().Inspect(uv1dObj);
    Check("OBJ preparation and inspection accept one-dimensional UVs and reject empty normal indices",
        uv1dResult.Success && uv1dResult.TrianglesWritten == 1 &&
        uv1dResult.InvalidFaces == 1 &&
        uv1dInspection.TriangleCount == 1 &&
        uv1dInspection.InvalidFaceCount == 1);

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

    // Game manifest validation regression tests.
    CompatibilityReport validManifest = await AnalyzeManifestFixture(
        temp, "ManifestValid",
        "{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"hero.obj\",\"albedo.ppm\"]}",
        "Models/hero.obj", "Textures/albedo.ppm");

    Check("Manifest valid filename-only references",
        !validManifest.Issues.Any(i => string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase)));

    CompatibilityReport bomManifest = await AnalyzeManifestFixture(
        temp, "ManifestBom",
        "\uFEFF{\"gameName\":\"Manifest Test\",\"platform\":\"Test\",\"assets\":[\"hero.obj\"]}",
        "Models/hero.obj");
    Check("Manifest parser accepts a UTF-8 BOM",
        !bomManifest.Issues.Any(i => string.Equals(i.Asset, "game.json", StringComparison.OrdinalIgnoreCase)));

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

    string csv = Path.Combine(temp, "report-issues.csv");
    CompatibilityReport csvSecurityReport = new()
    {
        Issues =
        [
            new CompatibilityIssue
            {
                Severity = "Warning",
                Category = "CSV, quoting",
                Asset = "Models/hero.obj",
                Message = "=HYPERLINK(\"https://example.invalid\",\"open\")",
                Recommendation = "First line, with comma\nsecond line",
                CheckStatus = "Checked"
            },
            new CompatibilityIssue
            {
                Severity = "Info",
                Category = "Negative-looking text",
                Asset = "Textures/-diffuse.dds",
                Message = "-1 is text, not a formula",
                Recommendation = "Keep quoted",
                CheckStatus = "Unknown"
            }
        ]
    };
    CompatibilityReportExporter.ExportIssuesCsv(csvSecurityReport, csv);
    string csvText = File.ReadAllText(csv);
    Check("Issue CSV export quotes fields, preserves multiline text and neutralizes formulas",
        csvText.StartsWith("Severity,Category,Asset,Finding,Recommendation,CheckStatus\r\n", StringComparison.Ordinal) &&
        csvText.Contains("\"CSV, quoting\"", StringComparison.Ordinal) &&
        csvText.Contains("\"'=HYPERLINK(", StringComparison.Ordinal) &&
        csvText.Contains("\"First line, with comma\nsecond line\"", StringComparison.Ordinal) &&
        csvText.Contains("\"'-1 is text, not a formula\"", StringComparison.Ordinal));

    string converted = Path.Combine(temp, "Converted");
    var invalidMipConversion = await converter.ConvertBatchAsync([invalidMipCountPath],
        Path.Combine(temp, "InvalidMipCount"), project, "PNG");
    var conflictingMipConversion = await converter.ConvertBatchAsync([conflictingMipCountPath],
        Path.Combine(temp, "ConflictingMipCount"), project, "PNG");
    Check("Texture conversion rejects impossible DDS mip-chain lengths",
        invalidMipConversion.Count == 1 && !invalidMipConversion[0].Success &&
        invalidMipConversion[0].Message.Contains("possible mip chain", StringComparison.OrdinalIgnoreCase));
    Check("Texture conversion rejects DDS mip-count/header-flag conflicts",
        conflictingMipConversion.Count == 1 && !conflictingMipConversion[0].Success &&
        conflictingMipConversion[0].Message.Contains("conflicts with its header flags", StringComparison.OrdinalIgnoreCase));

    bool textureSafetyBlocked = false;
    try { await converter.ConvertBatchAsync([ppm], project, project, "PNG"); } catch (InvalidOperationException) { textureSafetyBlocked = true; }
    Check("Texture conversion blocks using source root as output", textureSafetyBlocked && File.Exists(ppm));
    foreach (string format in new[] { "PNG", "BMP", "JPEG", "TIFF" })
    {
        string output = Path.Combine(converted, format);
        var results = await converter.ConvertBatchAsync([ppm], output, project, format, maximumDimension: 1);
        Check($"Texture conversion {format}", results.Count == 1 && results[0].Success && File.Exists(results[0].Output) && results[0].Width == 1 && results[0].Height == 1);
    }

    string pngSource = Path.Combine(converted, "PNG", "tiny.png");
    string pngRoundTripOutput = Path.Combine(temp, "RasterRoundTrip");
    var pngRoundTrip = await converter.ConvertBatchAsync([pngSource], pngRoundTripOutput, converted, "TIFF");
    Check("Texture conversion accepts and decodes PNG source textures", pngRoundTrip.Count == 1 && pngRoundTrip[0].Success && pngRoundTrip[0].Width == 1 && pngRoundTrip[0].Height == 1 && File.Exists(pngRoundTrip[0].Output));


    var alphaResult = await converter.ConvertBatchAsync([alphaPng], Path.Combine(temp, "AlphaPreserved"), project, "PNG");
    byte[] alphaPixels = new byte[4];
    using (var alphaStream = File.OpenRead(alphaResult[0].Output))
    {
        BitmapDecoder alphaDecoder = BitmapDecoder.Create(alphaStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var alphaFrame = new FormatConvertedBitmap(alphaDecoder.Frames[0], PixelFormats.Bgra32, null, 0);
        alphaFrame.CopyPixels(alphaPixels, 4, 0);
    }
    Check("Texture conversion preserves transparent PNG alpha", alphaResult.Count == 1 && alphaResult[0].Success && alphaPixels[3] == 0);

    string tgaSource = Path.Combine(project, "Textures", "alpha-origin.tga");
    byte[] tgaBytes = new byte[26];
    tgaBytes[2] = 2;
    tgaBytes[12] = 2;
    tgaBytes[14] = 1;
    tgaBytes[16] = 32;
    tgaBytes[17] = 0x28;
    tgaBytes[18] = 0; tgaBytes[19] = 0; tgaBytes[20] = 255; tgaBytes[21] = 0;
    tgaBytes[22] = 0; tgaBytes[23] = 255; tgaBytes[24] = 0; tgaBytes[25] = 255;
    File.WriteAllBytes(tgaSource, tgaBytes);
    var tgaResult = await converter.ConvertBatchAsync([tgaSource],
        Path.Combine(temp, "TgaDecoded"), project, "PNG");
    byte[] tgaPixels = new byte[8];
    using (var tgaStream = File.OpenRead(tgaResult[0].Output))
    {
        BitmapDecoder tgaDecoder = BitmapDecoder.Create(tgaStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var tgaFrame = new FormatConvertedBitmap(tgaDecoder.Frames[0], PixelFormats.Bgra32, null, 0);
        tgaFrame.CopyPixels(tgaPixels, 8, 0);
    }
    Check("Texture conversion decodes uncompressed TGA and preserves 32-bit alpha",
        tgaResult.Count == 1 && tgaResult[0].Success && tgaResult[0].Width == 2 &&
        tgaPixels[2] == 255 && tgaPixels[3] == 0 && tgaPixels[1 + 4] == 255 && tgaPixels[7] == 255);

    string grayTga = Path.Combine(project, "Textures", "gray.tga");
    byte[] grayTgaBytes = new byte[19];
    grayTgaBytes[2] = 3; grayTgaBytes[12] = 1; grayTgaBytes[14] = 1;
    grayTgaBytes[16] = 8; grayTgaBytes[17] = 0x20; grayTgaBytes[18] = 128;
    File.WriteAllBytes(grayTga, grayTgaBytes);
    var grayTgaResult = await converter.ConvertBatchAsync([grayTga],
        Path.Combine(temp, "GrayTgaDecoded"), project, "PNG");
    byte[] grayPixels = new byte[4];
    using (var grayStream = File.OpenRead(grayTgaResult[0].Output))
    {
        BitmapDecoder grayDecoder = BitmapDecoder.Create(grayStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var grayFrame = new FormatConvertedBitmap(grayDecoder.Frames[0], PixelFormats.Bgra32, null, 0);
        grayFrame.CopyPixels(grayPixels, 4, 0);
    }
    Check("Texture conversion decodes 8-bit grayscale TGA",
        grayTgaResult[0].Success && grayPixels[0] == 128 && grayPixels[1] == 128 &&
        grayPixels[2] == 128 && grayPixels[3] == 255);

    string sixteenBitTga = Path.Combine(project, "Textures", "sixteen-bit-1555.tga");
    byte[] sixteenBitTgaBytes = new byte[20];
    sixteenBitTgaBytes[2] = 2;
    sixteenBitTgaBytes[12] = 1;
    sixteenBitTgaBytes[14] = 1;
    sixteenBitTgaBytes[16] = 16;
    sixteenBitTgaBytes[17] = 0x21; // top origin and one alpha bit
    sixteenBitTgaBytes[18] = 0x00;
    sixteenBitTgaBytes[19] = 0xFC; // opaque full red in 1:5:5:5
    File.WriteAllBytes(sixteenBitTga, sixteenBitTgaBytes);
    var sixteenBitResult = await converter.ConvertBatchAsync([sixteenBitTga],
        Path.Combine(temp, "SixteenBitTga"), project, "PNG");
    byte[] sixteenBitPixels = new byte[4];
    if (sixteenBitResult[0].Success)
    {
        using var sixteenBitStream = File.OpenRead(sixteenBitResult[0].Output);
        BitmapDecoder sixteenBitDecoder = BitmapDecoder.Create(sixteenBitStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var sixteenBitFrame = new FormatConvertedBitmap(sixteenBitDecoder.Frames[0],
            PixelFormats.Bgra32, null, 0);
        sixteenBitFrame.CopyPixels(sixteenBitPixels, 4, 0);
    }
    Check("Texture conversion decodes 16-bit 5:5:5:1 TGA true-color pixels",
        sixteenBitResult[0].Success && sixteenBitPixels[0] == 0 &&
        sixteenBitPixels[1] == 0 && sixteenBitPixels[2] == 255 &&
        sixteenBitPixels[3] == 255);

    string rleTga = Path.Combine(project, "Textures", "rle.tga");
    byte[] rleTgaBytes = new byte[22];
    rleTgaBytes[2] = 10; rleTgaBytes[12] = 2; rleTgaBytes[14] = 1;
    rleTgaBytes[16] = 24; rleTgaBytes[17] = 0x20;
    rleTgaBytes[18] = 0x81; // one run packet containing two pixels
    rleTgaBytes[19] = 0; rleTgaBytes[20] = 0; rleTgaBytes[21] = 255;
    File.WriteAllBytes(rleTga, rleTgaBytes);
    var rleTgaResult = await converter.ConvertBatchAsync([rleTga],
        Path.Combine(temp, "RleTgaDecoded"), project, "PNG");
    byte[] rleTgaPixels = new byte[8];
    if (rleTgaResult[0].Success)
    {
        using var rleTgaStream = File.OpenRead(rleTgaResult[0].Output);
        BitmapDecoder rleTgaDecoder = BitmapDecoder.Create(rleTgaStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var rleTgaFrame = new FormatConvertedBitmap(rleTgaDecoder.Frames[0],
            PixelFormats.Bgra32, null, 0);
        rleTgaFrame.CopyPixels(rleTgaPixels, 8, 0);
    }
    Check("Texture conversion decodes TGA RLE run packets across image pixels",
        rleTgaResult[0].Success &&
        rleTgaPixels[2] == 255 && rleTgaPixels[3] == 255 &&
        rleTgaPixels[6] == 255 && rleTgaPixels[7] == 255);

    string rleGrayTga = Path.Combine(project, "Textures", "rle-gray.tga");
    byte[] rleGrayBytes = new byte[21];
    rleGrayBytes[2] = 11; rleGrayBytes[12] = 2; rleGrayBytes[14] = 1;
    rleGrayBytes[16] = 8; rleGrayBytes[17] = 0x20;
    rleGrayBytes[18] = 1; rleGrayBytes[19] = 32; rleGrayBytes[20] = 192; // raw packet, two grayscale pixels
    File.WriteAllBytes(rleGrayTga, rleGrayBytes);
    var rleGrayResult = await converter.ConvertBatchAsync([rleGrayTga],
        Path.Combine(temp, "RleGrayTgaDecoded"), project, "PNG");
    byte[] rleGrayPixels = new byte[8];
    if (rleGrayResult[0].Success)
    {
        using var rleGrayStream = File.OpenRead(rleGrayResult[0].Output);
        BitmapDecoder rleGrayDecoder = BitmapDecoder.Create(rleGrayStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var rleGrayFrame = new FormatConvertedBitmap(rleGrayDecoder.Frames[0], PixelFormats.Bgra32, null, 0);
        rleGrayFrame.CopyPixels(rleGrayPixels, 8, 0);
    }
    Check("Texture conversion decodes TGA grayscale RLE raw packets",
        rleGrayResult[0].Success &&
        rleGrayPixels[0] == 32 && rleGrayPixels[1] == 32 && rleGrayPixels[2] == 32 &&
        rleGrayPixels[4] == 192 && rleGrayPixels[5] == 192 && rleGrayPixels[6] == 192);

    string truncatedRleTga = Path.Combine(project, "Textures", "truncated-rle.tga");
    byte[] truncatedRleBytes = new byte[21];
    truncatedRleBytes[2] = 10; truncatedRleBytes[12] = 2; truncatedRleBytes[14] = 1;
    truncatedRleBytes[16] = 24; truncatedRleBytes[17] = 0x20;
    truncatedRleBytes[18] = 0x81; truncatedRleBytes[19] = 0; truncatedRleBytes[20] = 0;
    File.WriteAllBytes(truncatedRleTga, truncatedRleBytes);
    var truncatedRleResult = await converter.ConvertBatchAsync([truncatedRleTga],
        Path.Combine(temp, "TruncatedRleTga"), project, "PNG");
    Check("Texture conversion rejects truncated TGA RLE packet payloads",
        !truncatedRleResult[0].Success &&
        truncatedRleResult[0].Message.Contains("RLE run-packet pixel is truncated", StringComparison.OrdinalIgnoreCase));

    string invalidDescriptorTga = Path.Combine(project, "Textures", "invalid-descriptor.tga");
    byte[] invalidDescriptorBytes = new byte[22];
    invalidDescriptorBytes[2] = 2; invalidDescriptorBytes[12] = 1; invalidDescriptorBytes[14] = 1;
    invalidDescriptorBytes[16] = 24; invalidDescriptorBytes[17] = 0x28;
    File.WriteAllBytes(invalidDescriptorTga, invalidDescriptorBytes);
    var invalidDescriptorResult = await converter.ConvertBatchAsync([invalidDescriptorTga],
        Path.Combine(temp, "InvalidTgaDescriptor"), project, "PNG");
    Check("Texture conversion rejects inconsistent TGA alpha descriptor metadata",
        !invalidDescriptorResult[0].Success &&
        invalidDescriptorResult[0].Message.Contains("alpha-bit metadata", StringComparison.OrdinalIgnoreCase));

    string bottomRightTga = Path.Combine(project, "Textures", "bottom-right-24bit.tga");
    byte[] bottomRightTgaBytes = new byte[30];
    bottomRightTgaBytes[2] = 2; bottomRightTgaBytes[12] = 2; bottomRightTgaBytes[14] = 2;
    bottomRightTgaBytes[16] = 24; bottomRightTgaBytes[17] = 0x10;
    // TGA bottom-right origin: bottom-right white, bottom-left blue, top-right green, top-left red.
    byte[] bottomRightPixels = [255,255,255, 255,0,0, 0,255,0, 0,0,255];
    Array.Copy(bottomRightPixels, 0, bottomRightTgaBytes, 18, bottomRightPixels.Length);
    File.WriteAllBytes(bottomRightTga, bottomRightTgaBytes);
    var bottomRightResult = await converter.ConvertBatchAsync([bottomRightTga],
        Path.Combine(temp, "BottomRightTga"), project, "PNG");
    byte[] bottomRightDecoded = new byte[16];
    using (var bottomRightStream = File.OpenRead(bottomRightResult[0].Output))
    {
        BitmapDecoder bottomRightDecoder = BitmapDecoder.Create(bottomRightStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bottomRightFrame = new FormatConvertedBitmap(bottomRightDecoder.Frames[0],
            PixelFormats.Bgra32, null, 0);
        bottomRightFrame.CopyPixels(bottomRightDecoded, 8, 0);
    }
    Check("Texture conversion handles 24-bit TGA bottom-right origin",
        bottomRightResult[0].Success &&
        bottomRightDecoded[2] == 255 && bottomRightDecoded[3] == 255 &&
        bottomRightDecoded[5] == 255 && bottomRightDecoded[7] == 255 &&
        bottomRightDecoded[8] == 255 && bottomRightDecoded[11] == 255 &&
        bottomRightDecoded[12] == 255 && bottomRightDecoded[13] == 255 &&
        bottomRightDecoded[14] == 255 && bottomRightDecoded[15] == 255);

    string grayscaleAlphaTga = Path.Combine(project, "Textures", "grayscale-alpha.tga");
    byte[] grayscaleAlphaBytes = new byte[22];
    grayscaleAlphaBytes[2] = 3;
    grayscaleAlphaBytes[12] = 2;
    grayscaleAlphaBytes[14] = 1;
    grayscaleAlphaBytes[16] = 16;
    grayscaleAlphaBytes[17] = 8;
    grayscaleAlphaBytes[18] = 80; grayscaleAlphaBytes[19] = 128;
    grayscaleAlphaBytes[20] = 200; grayscaleAlphaBytes[21] = 0;
    File.WriteAllBytes(grayscaleAlphaTga, grayscaleAlphaBytes);
    var grayscaleAlphaResult = await converter.ConvertBatchAsync([grayscaleAlphaTga],
        Path.Combine(temp, "GrayscaleAlphaTga"), project, "PNG");
    byte[] grayscaleAlphaPixels = new byte[8];
    using (var grayscaleAlphaStream = File.OpenRead(grayscaleAlphaResult[0].Output))
    {
        BitmapDecoder decoder = BitmapDecoder.Create(grayscaleAlphaStream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        frame.CopyPixels(grayscaleAlphaPixels, 8, 0);
    }
    Check("Texture conversion preserves 16-bit grayscale TGA alpha",
        grayscaleAlphaResult[0].Success &&
        grayscaleAlphaPixels[0] == 80 && grayscaleAlphaPixels[1] == 80 &&
        grayscaleAlphaPixels[2] == 80 && grayscaleAlphaPixels[3] == 128 &&
        grayscaleAlphaPixels[4] == 200 && grayscaleAlphaPixels[5] == 200 &&
        grayscaleAlphaPixels[6] == 200 && grayscaleAlphaPixels[7] == 0);

    ScanReport tgaScan = await scanner.AnalyzeAsync(project);
    CompatibilityReport tgaReport = new CompatibilityAnalyzer().Analyze(tgaScan, CompatibilityProfile.BuiltIns[0]);
    Check("Compatibility analyzer explicitly flags multi-frame TIFF instead of selecting frame zero",
        consoleReport.Assets.Any(a => a.Asset == "Textures/multi-frame.tif" &&
            a.StructuralStatus == "Invalid or unsupported" &&
            a.Notes.Any(n => n.Contains("Multi-frame raster images", StringComparison.OrdinalIgnoreCase))));
    Check("Compatibility analyzer inspects supported TGA dimensions and payload bounds",
        tgaReport.Assets.Any(a => a.Asset == "Textures/alpha-origin.tga" &&
            a.StructuralStatus == "Dimensions inspected" && a.Width == 2 && a.Height == 1 &&
            a.EstimatedBc5MipChainBytes == 32));
    Check("Compatibility analyzer recognizes 16-bit true-color TGA metadata",
        tgaReport.Assets.Any(a => a.Asset == "Textures/sixteen-bit-1555.tga" &&
            a.StructuralStatus == "Dimensions inspected" && a.BitsPerPixel == 16));
    Check("Compatibility analyzer recognizes 16-bit grayscale-alpha TGA metadata",
        tgaReport.Assets.Any(a => a.Asset == "Textures/grayscale-alpha.tga" &&
            a.StructuralStatus == "Dimensions inspected" && a.BitsPerPixel == 16));
    Check("Compatibility analyzer inspects RLE TGA packet bounds",
        tgaReport.Assets.Any(a => a.Asset == "Textures/rle.tga" &&
            a.StructuralStatus == "Dimensions inspected" && a.Width == 2 && a.Height == 1) &&
        tgaReport.Assets.Any(a => a.Asset == "Textures/truncated-rle.tga" &&
            a.StructuralStatus == "Invalid or unsupported"));
    Check("Compatibility analyzer flags unsupported or malformed TGA variants",
        tgaReport.Assets.Any(a => a.Asset == "Textures/truncated-rle.tga" &&
            a.StructuralStatus == "Invalid or unsupported") &&
        tgaReport.Assets.Any(a => a.Asset == "Textures/invalid-descriptor.tga" &&
            a.StructuralStatus == "Invalid or unsupported"));

    var multiFrameTiffConversion = await converter.ConvertBatchAsync([multiFrameTiffPath],
        Path.Combine(temp, "MultiFrameTiff"), project, "PNG");
    Check("Texture conversion rejects multi-frame TIFF rather than silently discarding frames",
        multiFrameTiffConversion.Count == 1 && !multiFrameTiffConversion[0].Success &&
        multiFrameTiffConversion[0].Message.Contains("Multi-frame raster", StringComparison.OrdinalIgnoreCase));

    string xboxDdsPath = Path.Combine(project, "Textures", "xbox-xenos.dds");
    byte[] xboxDdsFixture = new byte[164];
    ddsFixture.AsSpan(0, 128).CopyTo(xboxDdsFixture);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xboxDdsFixture.AsSpan(84, 4), 0x584F4258);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xboxDdsFixture.AsSpan(148, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xboxDdsFixture.AsSpan(152, 4), 4096);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xboxDdsFixture.AsSpan(156, 4), 36);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xboxDdsFixture.AsSpan(160, 4), 0x12345678);
    File.WriteAllBytes(xboxDdsPath, xboxDdsFixture);
    var xboxDdsResult = await converter.ConvertBatchAsync([xboxDdsPath],
        Path.Combine(temp, "XboxDds"), project, "PNG");
    Check("Texture conversion rejects Xbox-specific DDS until its tile metadata is validated",
        xboxDdsResult.Count == 1 && !xboxDdsResult[0].Success &&
        xboxDdsResult[0].Message.Contains("XDK/GDK generation", StringComparison.OrdinalIgnoreCase) &&
        xboxDdsResult[0].Message.Contains("tile mode=0x00000003", StringComparison.OrdinalIgnoreCase) &&
        xboxDdsResult[0].Message.Contains("base alignment=4096", StringComparison.OrdinalIgnoreCase) &&
        xboxDdsResult[0].Message.Contains("XDK version=0x12345678", StringComparison.OrdinalIgnoreCase));

    string unsupportedDds = Path.Combine(project, "unsupported.dds");
    byte[] unsupportedDdsFixture = (byte[])ddsFixture.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(unsupportedDdsFixture.AsSpan(84, 4), 0x31585858);
    File.WriteAllBytes(unsupportedDds, unsupportedDdsFixture);
    var unsupportedDdsResult = await converter.ConvertBatchAsync([unsupportedDds], Path.Combine(temp, "UnsupportedDds"), project, "PNG");
    Check("Texture conversion rejects unsupported legacy DDS FourCC values", unsupportedDdsResult.Count == 1 && !unsupportedDdsResult[0].Success && unsupportedDdsResult[0].Message.Contains("not supported", StringComparison.OrdinalIgnoreCase));

    string prepared = Path.Combine(temp, "Prepared");
    ObjPreparationResult prep = await new ObjPreparationService().PrepareAsync(obj, project, prepared);
    Check("OBJ triangulation and dependency copying", prep.Success && prep.TrianglesWritten == 2 && prep.InvalidFaces == 0 && prep.DependenciesCopied >= 2 && File.Exists(prep.Output));

    string vertexColorPrepObj = Path.Combine(project, "Models", "vertex-colors-prep.obj");
    File.WriteAllText(vertexColorPrepObj,
        "v 0 0 0 1 0 0\nv 1 0 0 0 1 0\nv 0 1 0 0 0 1\nf 1 2 3\n");
    ObjPreparationResult vertexColorPrep = await new ObjPreparationService().PrepareAsync(
        vertexColorPrepObj, project, Path.Combine(temp, "PreparedVertexColors"));
    Check("OBJ preparation warns that vertex RGB extensions are not converted to target vertex colors",
        vertexColorPrep.Success && vertexColorPrep.TrianglesWritten == 1 &&
        vertexColorPrep.Warnings.Any(w => w.Contains("not converted into target vertex-color data", StringComparison.OrdinalIgnoreCase)));
    string preparedText = File.ReadAllText(prep.Output);
    Check("OBJ metadata and material assignment preserved", preparedText.Contains("o Quad") && preparedText.Contains("g Front") && preparedText.Contains("usemtl Demo") && preparedText.Contains("f "));

    string concaveObj = Path.Combine(project, "Models", "concave.obj");
    File.WriteAllText(concaveObj,
        "o Concave\nv 0 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0.5 0.5\nvt 0 1\nvn 0 0 1\nf 1/1/1 2/2/1 3/3/1 4/4/1 5/5/1\n");
    ObjPreparationResult concavePrep = await new ObjPreparationService().PrepareAsync(
        concaveObj, project, Path.Combine(temp, "PreparedConcave"));
    string concaveText = File.ReadAllText(concavePrep.Output);
    Check("OBJ concave polygon uses ear clipping without fan fallback",
        concavePrep.Success && concavePrep.TrianglesWritten == 3 &&
        !concavePrep.Warnings.Any(w => w.Contains("fan triangulation", StringComparison.OrdinalIgnoreCase)) &&
        concaveText.Split('\n').Count(line => line.StartsWith("f ", StringComparison.Ordinal)) == 3);
    Check("OBJ ear clipping preserves per-corner UV and normal references",
        concaveText.Split('\n').Where(line => line.StartsWith("f ", StringComparison.Ordinal))
            .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            .All(corner => corner.Count(ch => ch == '/') == 2) &&
        concaveText.Contains("vt 0.5 0.5") && concaveText.Contains("vn 0 0 1"));

    string reversedConcaveObj = Path.Combine(project, "Models", "concave-reversed.obj");
    File.WriteAllText(reversedConcaveObj,
        "o ConcaveReversed\nv 0 0 0\nv 2 0 0\nv 2 2 0\nv 1 1 0\nv 0 2 0\n" +
        "vt 0 0\nvt 1 0\nvt 1 1\nvt 0.5 0.5\nvt 0 1\nvn 0 0 1\n" +
        "f 5/5/1 4/4/1 3/3/1 2/2/1 1/1/1\n");
    ObjPreparationResult reversedConcavePrep = await new ObjPreparationService().PrepareAsync(
        reversedConcaveObj, project, Path.Combine(temp, "PreparedConcaveReversed"));
    var reversedPositions = new Dictionary<int, (double X, double Y)>
    {
        [1] = (0, 0), [2] = (2, 0), [3] = (2, 2), [4] = (1, 1), [5] = (0, 2)
    };
    double[] reversedTriangleSigns = File.ReadLines(reversedConcavePrep.Output)
        .Where(line => line.StartsWith("f ", StringComparison.Ordinal))
        .Select(line =>
        {
            int[] indices = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                .Select(corner => int.Parse(corner.Split('/')[0])).ToArray();
            var a = reversedPositions[indices[0]];
            var b = reversedPositions[indices[1]];
            var d = reversedPositions[indices[2]];
            return (b.X - a.X) * (d.Y - a.Y) - (b.Y - a.Y) * (d.X - a.X);
        }).ToArray();
    Check("OBJ ear clipping preserves reversed polygon winding",
        reversedConcavePrep.Success && reversedConcavePrep.TrianglesWritten == 3 &&
        reversedTriangleSigns.Length == 3 && reversedTriangleSigns.All(sign => sign < 0));

    string crossedObj = Path.Combine(project, "Models", "crossed.obj");
    File.WriteAllText(crossedObj,
        "o Crossed\nv 0 0 0\nv 2 2 0\nv 0 2 0\nv 2 0 0\nf 1 2 3 4\n");
    ObjPreparationResult crossedPrep = await new ObjPreparationService().PrepareAsync(
        crossedObj, project, Path.Combine(temp, "PreparedCrossed"));
    Check("OBJ self-intersecting polygon is skipped instead of emitted as triangles",
        crossedPrep.Success && crossedPrep.InvalidFaces == 1 &&
        crossedPrep.TrianglesWritten == 0 &&
        crossedPrep.Warnings.Any(w => w.Contains("polygon was skipped", StringComparison.OrdinalIgnoreCase)) &&
        File.ReadAllText(crossedPrep.Output).Contains("skipped unsafe polygon"));

    if (!OperatingSystem.IsWindows())
    {
        string caseDistinctRepairOutput = Path.Combine(
            Path.GetDirectoryName(obj)!, Path.GetFileName(obj).ToUpperInvariant());
        bool caseDistinctRepairSucceeded = false;
        try
        {
            MeshRepairResult caseDistinctRepair = new MeshRepairOptimizationService().Repair(
                obj, caseDistinctRepairOutput, new MeshRepairOptions());
            caseDistinctRepairSucceeded = File.Exists(caseDistinctRepairOutput) &&
                caseDistinctRepair.OutputPath == Path.GetFullPath(caseDistinctRepairOutput) &&
                File.Exists(obj);
        }
        catch (IOException) { }
        Check("OBJ repair respects case-sensitive source/output path identity",
            caseDistinctRepairSucceeded);
    }

    string degeneratePolygonObj = Path.Combine(project, "Models", "degenerate-polygon.obj");
    File.WriteAllText(degeneratePolygonObj,
        "o Degenerate\nv 0 0 0\nv 1 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3 4\n");
    ObjPreparationResult degeneratePolygonPrep = await new ObjPreparationService().PrepareAsync(
        degeneratePolygonObj, project, Path.Combine(temp, "PreparedDegeneratePolygon"));
    Check("OBJ polygon with a zero-length edge is skipped safely",
        degeneratePolygonPrep.Success && degeneratePolygonPrep.InvalidFaces == 1 &&
        degeneratePolygonPrep.TrianglesWritten == 0 &&
        File.ReadAllText(degeneratePolygonPrep.Output).Contains("skipped unsafe polygon"));

    bool cancelledPackageBuild = false;
    using (var cancelledPackageToken = new CancellationTokenSource())
    {
        cancelledPackageToken.Cancel();
        try
        {
            await new PreparedAssetPackageBuilder().BuildAsync(
                [obj], project, Path.Combine(temp, "CancelledPackageBuild"),
                cancelledPackageToken.Token);
        }
        catch (OperationCanceledException) { cancelledPackageBuild = true; }
    }
    Check("Prepared package builder honors cancellation before creating output",
        cancelledPackageBuild && !Directory.Exists(Path.Combine(temp, "CancelledPackageBuild")));
    bool excessivePackageSelectionRejected = false;
    try
    {
        await new PreparedAssetPackageBuilder().BuildAsync(
            Enumerable.Repeat(obj, 10_001), project, Path.Combine(temp, "ExcessivePackageSelection"));
    }
    catch (InvalidDataException) { excessivePackageSelectionRejected = true; }
    Check("Prepared package builder bounds the number of selected model paths",
        excessivePackageSelectionRejected && !Directory.Exists(Path.Combine(temp, "ExcessivePackageSelection")));

    string packageBuildOutput = Path.Combine(temp, "DependencyClosedPackage");
    var packageProgressEvents = new List<(int Completed, int Total, string Current)>();
    var packageProgress = new InlineProgress<(int Completed, int Total, string Current)>(
        value => packageProgressEvents.Add(value));
    PreparedAssetPackageResult builtPackage = await new PreparedAssetPackageBuilder().BuildAsync(
        [obj], project, packageBuildOutput, progress: packageProgress);
    Check("Prepared package builder reports model, dependency and completion progress",
        packageProgressEvents.Count >= 4 &&
        packageProgressEvents.Any(value => value.Current.StartsWith("Preparing ", StringComparison.Ordinal)) &&
        packageProgressEvents.Any(value => value.Current.StartsWith("Collecting ", StringComparison.Ordinal)) &&
        packageProgressEvents[^1].Completed == 1 &&
        packageProgressEvents[^1].Total == 1 &&
        packageProgressEvents[^1].Current == "Package complete");
    Check("Prepared package builder triangulates selected OBJ", builtPackage.ModelsPrepared == 1 && builtPackage.TrianglesWritten == 2 && File.Exists(Path.Combine(packageBuildOutput, "Models", "tiny.obj")));
    Check("Prepared package builder closes MTL and texture dependencies", File.Exists(Path.Combine(packageBuildOutput, "Models", "tiny.mtl")) && File.Exists(Path.Combine(packageBuildOutput, "Textures", "tiny.ppm")) && builtPackage.FilesWritten >= 3);
    Check("Prepared package builder does not modify source assets", File.ReadAllText(obj).Contains("f -4/-4/-1") && File.Exists(ppm));
    bool nonEmptyPackageBlocked = false;
    string nonEmptyPackage = Path.Combine(temp, "NonEmptyPackage");
    Directory.CreateDirectory(nonEmptyPackage);
    File.WriteAllText(Path.Combine(nonEmptyPackage, "keep.txt"), "keep");
    try { await new PreparedAssetPackageBuilder().BuildAsync([obj], project, nonEmptyPackage); } catch (IOException) { nonEmptyPackageBlocked = true; }
    Check("Prepared package builder refuses non-empty output folders", nonEmptyPackageBlocked && File.Exists(Path.Combine(nonEmptyPackage, "keep.txt")));
    bool outsideModelBlocked = false;
    try { await new PreparedAssetPackageBuilder().BuildAsync([Path.Combine(temp, "outside.obj")], project, Path.Combine(temp, "OutsidePackage")); } catch (InvalidOperationException) { outsideModelBlocked = true; }
    Check("Prepared package builder rejects models outside source project", outsideModelBlocked);
    if (!OperatingSystem.IsWindows())
    {
        string caseVariantProject = Path.Combine(
            Path.GetDirectoryName(project)!,
            Path.GetFileName(project).ToUpperInvariant());
        Directory.CreateDirectory(caseVariantProject);
        string caseVariantObj = Path.Combine(caseVariantProject, "case-variant.obj");
        File.WriteAllText(caseVariantObj, "v 0 0 0\\nv 1 0 0\\nv 0 1 0\\nf 1 2 3\\n");
        string caseVariantOutput = Path.Combine(temp, "CaseSensitiveBoundaryPackage");
        bool caseSensitiveBoundaryEnforced = false;
        try
        {
            await new PreparedAssetPackageBuilder().BuildAsync(
                [caseVariantObj], project, caseVariantOutput);
        }
        catch (InvalidOperationException) { caseSensitiveBoundaryEnforced = true; }
        Check("Prepared package builder respects case-sensitive source-root boundaries",
            caseSensitiveBoundaryEnforced && !Directory.Exists(caseVariantOutput));

        string upperCaseModel = Path.Combine(project, "Models", "case-distinct.obj");
        string lowerCaseModel = Path.Combine(project, "models", "case-distinct.obj");
        Directory.CreateDirectory(Path.GetDirectoryName(lowerCaseModel)!);
        File.WriteAllText(upperCaseModel, "v 0 0 0\\nv 1 0 0\\nv 0 1 0\\nf 1 2 3\\n");
        File.WriteAllText(lowerCaseModel, "v 0 0 0\\nv 2 0 0\\nv 0 2 0\\nf 1 2 3\\n");
        string caseDistinctOutput = Path.Combine(temp, "CaseDistinctPackagePaths");
        PreparedAssetPackageResult caseDistinctPackage =
            await new PreparedAssetPackageBuilder().BuildAsync(
                [upperCaseModel, lowerCaseModel], project, caseDistinctOutput);
        Check("Prepared package preserves case-distinct source paths on case-sensitive filesystems",
            caseDistinctPackage.ModelsPrepared == 2 &&
            File.Exists(Path.Combine(caseDistinctOutput, "Models", "case-distinct.obj")) &&
            File.Exists(Path.Combine(caseDistinctOutput, "models", "case-distinct.obj")));
    }
    string secondObj = Path.Combine(project, "Models", "second.obj");
    File.WriteAllText(secondObj, "mtllib tiny.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    string sharedPackageOutput = Path.Combine(temp, "SharedDependencyPackage");
    PreparedAssetPackageResult sharedPackage = await new PreparedAssetPackageBuilder().BuildAsync([obj, secondObj], project, sharedPackageOutput);
    Check("Prepared package builder deduplicates identical shared dependencies", sharedPackage.ModelsPrepared == 2 && sharedPackage.SharedDependenciesDeduplicated == 2 && sharedPackage.FilesWritten == 4);
    Check("Prepared package contains both prepared models and one shared MTL/texture", File.Exists(Path.Combine(sharedPackageOutput, "Models", "tiny.obj")) && File.Exists(Path.Combine(sharedPackageOutput, "Models", "second.obj")) && File.Exists(Path.Combine(sharedPackageOutput, "Models", "tiny.mtl")) && File.Exists(Path.Combine(sharedPackageOutput, "Textures", "tiny.ppm")));

    bool safetyBlocked = false;
    try { await new ObjPreparationService().PrepareAsync(obj, project, project); } catch (InvalidOperationException) { safetyBlocked = true; }
    Check("Output folder safety blocks source overwrite", safetyBlocked && File.Exists(obj));
    // Dedicated MTL parser regression fixture.
    string mtlParserProject = Path.Combine(temp, "MtlParserFixture");
    string mtlParserModels = Path.Combine(mtlParserProject, "Models");
    string mtlParserTextures = Path.Combine(mtlParserProject, "Textures");
    Directory.CreateDirectory(mtlParserModels);
    Directory.CreateDirectory(mtlParserTextures);

    string quotedTexture = Path.Combine(mtlParserTextures, "quoted # texture.ppm");
    string unquotedTexture = Path.Combine(mtlParserTextures, "unquoted texture.ppm");
    File.WriteAllText(quotedTexture, "quoted hash texture fixture");
    File.WriteAllText(unquotedTexture, "unquoted texture fixture");

    string parserMtl = Path.Combine(mtlParserModels, "parser material #1.mtl");
    File.WriteAllText(parserMtl,
        "newmtl ParserTest\n" +
        "map_Kd -clamp on -bm 0.2 \"../Textures/quoted # texture.ppm\" # trailing comment\n" +
        "map_Ks -clamp on ../Textures/unquoted texture.ppm\n");

    string parserObj = Path.Combine(mtlParserModels, "parser.obj");
    File.WriteAllText(parserObj,
        "mtllib \"parser material #1.mtl\" # quoted material library with hash\n" +
        "v 0 0 0\n" +
        "v 1 0 0\n" +
        "v 0 1 0\n" +
        "usemtl ParserTest\n" +
        "f 1 2 3\n" +
        "usemtl MissingMaterial\n" +
        "f 1 2 3\n");

    string parserOutput = Path.Combine(temp, "MtlParserPrepared");
    ObjPreparationResult parserPrep = await new ObjPreparationService()
        .PrepareAsync(parserObj, mtlParserProject, parserOutput);

    string copiedQuotedTexture = Path.Combine(parserOutput, "Textures", "quoted # texture.ppm");
    string copiedUnquotedTexture = Path.Combine(parserOutput, "Textures", "unquoted texture.ppm");
    string copiedParserMtl = Path.Combine(parserOutput, "Models", "parser material #1.mtl");

    Check("OBJ and MTL quoted dependency paths preserve spaces and hash characters",
        parserPrep.Success &&
        parserPrep.DependenciesCopied == 3 &&
        File.Exists(copiedParserMtl) &&
        File.Exists(copiedQuotedTexture) &&
        File.Exists(copiedUnquotedTexture));
    Check("OBJ preparation warns when usemtl names are missing from copied MTL libraries",
        parserPrep.Warnings.Any(w => w.Contains("MissingMaterial", StringComparison.OrdinalIgnoreCase) &&
            w.Contains("no copied MTL library defines", StringComparison.OrdinalIgnoreCase)));

    Check("OBJ dependency parser strips only comments outside quoted paths",
        File.Exists(copiedQuotedTexture) &&
        File.ReadAllText(copiedQuotedTexture) == "quoted hash texture fixture" &&
        File.Exists(copiedUnquotedTexture) &&
        File.ReadAllText(copiedUnquotedTexture) == "unquoted texture fixture");
    string invalidPrepared = Path.Combine(temp, "PreparedInvalid");
    ObjPreparationResult invalidPrep = await new ObjPreparationService().PrepareAsync(invalidObj, project, invalidPrepared);
    Check("Invalid OBJ face reported without aborting preparation", invalidPrep.Success && invalidPrep.InvalidFaces == 1 && File.ReadAllText(invalidPrep.Output).Contains("skipped invalid face"));

    string warningFloodObj = Path.Combine(project, "Models", "warning-flood.obj");
    File.WriteAllLines(warningFloodObj, Enumerable.Repeat("v invalid", 10_050));
    ObjPreparationResult warningFloodPrep = await new ObjPreparationService().PrepareAsync(
        warningFloodObj, project, Path.Combine(temp, "PreparedWarningFlood"));
    Check("OBJ preparation caps warning storage and reports suppressed warning totals",
        warningFloodPrep.Success &&
        warningFloodPrep.Warnings.Count == 10_000 &&
        warningFloodPrep.Warnings[^1].StartsWith("Additional warnings omitted:", StringComparison.Ordinal));

    string broken = Path.Combine(project, "Textures", "broken.ppm"); File.WriteAllText(broken, "P3\n2 2\n255\n1 2");
    bool invalidHandled = false; try { new PpmTextureInspector().Inspect(broken); } catch (InvalidDataException) { invalidHandled = true; }
    Check("Invalid PPM handling", invalidHandled);


    // Mesh repair/optimization regression coverage.
    string oversizedRepairSource = Path.Combine(temp, "oversized-repair-line.obj");
    File.WriteAllText(oversizedRepairSource, "v " + new string('1', 1_000_001) + Environment.NewLine);
    bool oversizedRepairLineRejected = false;
    try
    {
        await new MeshRepairOptimizationService().RepairAsync(
            oversizedRepairSource, Path.Combine(temp, "oversized-repair-output.obj"));
    }
    catch (InvalidDataException)
    {
        oversizedRepairLineRejected = true;
    }
    Check("Mesh repair rejects oversized OBJ lines before processing geometry", oversizedRepairLineRejected);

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
    bool overwriteBlocked = false;
    try { await new MeshRepairOptimizationService().RepairAsync(repairObj, repairObj); } catch (IOException) { overwriteBlocked = true; }
    Check("Mesh repair refuses to overwrite source", overwriteBlocked);

    string existingRepairOutput = Path.Combine(temp, "MeshRepair", "existing-output.obj");
    File.WriteAllText(existingRepairOutput, "keep this file");
    bool existingOutputBlocked = false;
    try
    {
        await new MeshRepairOptimizationService().RepairAsync(
            repairObj, existingRepairOutput);
    }
    catch (IOException) { existingOutputBlocked = true; }
    Check("Mesh repair refuses to replace an existing destination file",
        existingOutputBlocked &&
        File.ReadAllText(existingRepairOutput) == "keep this file");
    string negativeRepairSource = Path.Combine(project, "Models", "repair-negative.obj");
    File.WriteAllText(negativeRepairSource, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1\nv 50 50 50\n");
    string negativeRepairOutput = Path.Combine(temp, "MeshRepair", "repair-negative-output.obj");
    MeshRepairResult negativeRepair = await new MeshRepairOptimizationService().RepairAsync(negativeRepairSource, negativeRepairOutput);
    ObjInspectionReport negativeRepairInspection = new ObjModelInspector().Inspect(negativeRepairOutput);
    Check("Mesh repair resolves negative OBJ indices at the face declaration", negativeRepair.OutputTriangles == 1 && negativeRepairInspection.TriangleCount == 1 && negativeRepairInspection.InvalidFaceCount == 0);
    string concaveRepairObj = Path.Combine(project, "Models", "concave-repair.obj");
    File.WriteAllText(concaveRepairObj,
        "o ConcaveRepair\nv 0 0 0\nv 2 0 0\nv 2 1 0\nv 1 1 0\nv 1 2 0\nv 0 2 0\nf 1 2 3 4 5 6\n");
    string concaveRepairOutput = Path.Combine(temp, "ConcaveRepair", "concave-repair.obj");
    MeshRepairResult concaveRepair = new MeshRepairOptimizationService().Repair(
        concaveRepairObj, concaveRepairOutput, new MeshRepairOptions());
    MeshQualityResult concaveRepairQuality = new MeshQualityAnalyzer().Analyze(concaveRepairOutput);
    Check("Mesh repair ear-clips concave polygons without fan-generated degenerate triangles",
        concaveRepair.OutputTriangles == 4 &&
        concaveRepairQuality.TriangleCount == 4 &&
        concaveRepairQuality.DegenerateTriangleCount == 0 &&
        concaveRepair.InvalidFacesPreservedAsComments == 0);

    string windingDiagnosticObj = Path.Combine(temp, "MeshRepair", "winding-diagnostic.obj");
    File.WriteAllText(windingDiagnosticObj,
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3\nf 1 4 3\n");
    string windingDiagnosticOutput = Path.Combine(temp, "MeshRepair", "winding-diagnostic-fixed.obj");
    MeshRepairResult windingDiagnostic = new MeshRepairOptimizationService().Repair(
        windingDiagnosticObj, windingDiagnosticOutput, new MeshRepairOptions());
    Check("Mesh repair reports consistent manifold winding without contradiction warnings",
        windingDiagnostic.FacesReoriented == 1 &&
        !windingDiagnostic.Warnings.Any(w => w.Contains("contradictory winding constraints", StringComparison.OrdinalIgnoreCase)));


    Check("Mesh repair reports open boundary edges in the prepared result",
        windingDiagnostic.BoundaryEdgeCount == 4 &&
        windingDiagnostic.NonManifoldEdgeCount == 0 &&
        windingDiagnostic.Warnings.Any(w => w.Contains("boundary edges", StringComparison.OrdinalIgnoreCase)));

    string nonManifoldRepairSource = Path.Combine(temp, "MeshRepair", "non-manifold.obj");
    File.WriteAllText(nonManifoldRepairSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 -1 0\nv 0 0 1\n" +
        "f 1 2 3\nf 1 2 4\nf 1 2 5\n");
    string nonManifoldRepairOutput = Path.Combine(temp, "MeshRepair", "non-manifold-fixed.obj");
    MeshRepairResult nonManifoldRepair = new MeshRepairOptimizationService().Repair(
        nonManifoldRepairSource, nonManifoldRepairOutput, new MeshRepairOptions());
    Check("Mesh repair identifies non-manifold edges without pretending to fix them",
        nonManifoldRepair.NonManifoldEdgeCount == 1 &&
        nonManifoldRepair.Warnings.Any(w => w.Contains("non-manifold edges", StringComparison.OrdinalIgnoreCase)));

    string duplicateFaceSource = Path.Combine(temp, "MeshRepair", "duplicate-faces.obj");
    File.WriteAllText(duplicateFaceSource,
        "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\nf 1 2 3\n");
    string duplicateFaceOutput = Path.Combine(temp, "MeshRepair", "duplicate-faces-fixed.obj");
    MeshRepairResult duplicateFaceRepair = new MeshRepairOptimizationService().Repair(
        duplicateFaceSource, duplicateFaceOutput, new MeshRepairOptions());
    Check("Mesh repair reports duplicate overlapping triangles",
        duplicateFaceRepair.DuplicateFaceCount == 1 &&
        duplicateFaceRepair.Warnings.Any(w => w.Contains("duplicate triangles", StringComparison.OrdinalIgnoreCase)));

    string simplifiedObj = Path.Combine(temp, "MeshRepair", "simplified.obj");
    MeshRepairResult simplified = await new MeshRepairOptimizationService().RepairAsync(repairObj, simplifiedObj, new MeshRepairOptions(QualityPercent: 90));
    Check("Configurable vertex-cluster simplification runs and reports reduction", simplified.OutputVertices <= repairResult.OutputVertices && simplified.Warnings.Any(w => w.Contains("approximate", StringComparison.OrdinalIgnoreCase)));


    // MTL intermediate material conversion regression coverage.
    string materialManifest = Path.Combine(temp, "MaterialExport", "tiny.material.json");
    MaterialConversionResult materialConversion = new MtlMaterialConversionService().Convert(mtl, materialManifest, project);
    string materialJson = File.ReadAllText(materialManifest);
    Check("MTL conversion exports engine-neutral material manifest", materialConversion.Materials == 1 && File.Exists(materialManifest) && materialJson.Contains("Demo") && materialJson.Contains("Diffuse"));
    Check("MTL conversion preserves optical density (Ni)", materialJson.Contains("OpticalDensity") && materialJson.Contains("1.45"));
    Check("MTL conversion preserves texture dependency references", materialConversion.TextureReferences == 1 && materialJson.Contains("../Textures/tiny.ppm"));
    using JsonDocument resolvedMaterialDocument = JsonDocument.Parse(materialJson);
    JsonElement resolvedTexture = resolvedMaterialDocument.RootElement
        .GetProperty("Materials")[0].GetProperty("Textures")[0];
    Check("MTL conversion resolves sibling texture paths inside the selected project root",
        resolvedTexture.GetProperty("Exists").GetBoolean() &&
        Path.GetFullPath(resolvedTexture.GetProperty("ResolvedPath").GetString()!) == Path.GetFullPath(ppm));
    string cancelledMaterialOutput = Path.Combine(temp, "MaterialExport", "cancelled.material.json");
    using (var cancelledMaterialConversion = new CancellationTokenSource())
    {
        cancelledMaterialConversion.Cancel();
        bool cancellationObserved = false;
        try
        {
            new MtlMaterialConversionService().Convert(
                mtl, cancelledMaterialOutput, project, cancelledMaterialConversion.Token);
        }
        catch (OperationCanceledException)
        {
            cancellationObserved = true;
        }
        Check("MTL conversion honors cancellation without publishing a partial manifest",
            cancellationObserved && !File.Exists(cancelledMaterialOutput));
    }
    string hashTexture = Path.Combine(project, "Textures", "albedo #1.ppm");
    File.WriteAllText(hashTexture, "hash texture fixture");
    string unquotedMapTexture = Path.Combine(project, "Textures", "unquoted map texture.ppm");
    File.WriteAllText(unquotedMapTexture, "unquoted map texture fixture");
    string mapOptionsMtl = Path.Combine(project, "Models", "map-options.mtl");
    File.WriteAllText(mapOptionsMtl,
        "newmtl MapOptions\nmap_Kd -clamp on -bm 0.2 \"../Textures/albedo #1.ppm\" # trailing comment\n" +
        "map_Ks ../Textures/unquoted map texture.ppm\n" +
        "map_Ke -o 1 2 0 -s 2 2 1 -t 0.1 0.2 0 \"../Textures/albedo #1.ppm\"\n");
    string mapOptionsJson = Path.Combine(temp, "MaterialExport", "map-options.material.json");
    new MtlMaterialConversionService().Convert(mapOptionsMtl, mapOptionsJson, project);
    using JsonDocument mapOptionsDocument = JsonDocument.Parse(File.ReadAllText(mapOptionsJson));
    JsonElement mapOptionsTextures = mapOptionsDocument.RootElement
        .GetProperty("Materials")[0].GetProperty("Textures");
    JsonElement mapOptionsTexture = mapOptionsTextures[0];
    Check("MTL conversion preserves quoted hash filenames, trailing comments and map options",
        mapOptionsTexture.GetProperty("RelativePath").GetString() == "../Textures/albedo #1.ppm" &&
        mapOptionsTexture.GetProperty("Exists").GetBoolean() &&
        mapOptionsTexture.GetProperty("MapOptions").GetString() == "-clamp on -bm 0.2");
    Check("MTL conversion preserves unquoted texture paths containing spaces",
        mapOptionsTextures.GetArrayLength() == 3 &&
        mapOptionsTextures[1].GetProperty("RelativePath").GetString() == "../Textures/unquoted map texture.ppm" &&
        mapOptionsTextures[1].GetProperty("Exists").GetBoolean() &&
        mapOptionsTextures[2].GetProperty("MapOptions").GetString() == "-o 1 2 0 -s 2 2 1 -t 0.1 0.2 0" &&
        mapOptionsTextures[2].GetProperty("Exists").GetBoolean());
    string invalidMapOptionsMtl = Path.Combine(project, "Models", "invalid-map-options.mtl");
    File.WriteAllText(invalidMapOptionsMtl,
        "newmtl InvalidMapOptions\nmap_Kd -clamp maybe texture.png\nmap_Bump -bm NaN bump.png\n");
    string invalidMapOptionsJson = Path.Combine(temp, "MaterialExport", "invalid-map-options.material.json");
    MaterialConversionResult invalidMapOptions = new MtlMaterialConversionService().Convert(
        invalidMapOptionsMtl, invalidMapOptionsJson, project);
    using JsonDocument invalidMapOptionsDocument = JsonDocument.Parse(File.ReadAllText(invalidMapOptionsJson));
    Check("MTL conversion warns and excludes map references with invalid option arguments",
        invalidMapOptions.TextureReferences == 0 &&
        invalidMapOptions.Warnings.Count(w => w.Contains("invalid or unsupported", StringComparison.OrdinalIgnoreCase)) == 2 &&
        invalidMapOptionsDocument.RootElement.GetProperty("Materials")[0].GetProperty("Textures").GetArrayLength() == 0);

    string duplicateNamesMtl = Path.Combine(project, "Models", "duplicate-names.mtl");
    File.WriteAllText(duplicateNamesMtl,
        "newmtl \"Shared Material\"\nKd 1 0 0\nnewmtl Shared Material\nKd 0 1 0\n");
    MaterialConversionResult duplicateNamesResult = new MtlMaterialConversionService().Convert(
        duplicateNamesMtl, Path.Combine(temp, "MaterialExport", "duplicate-names.material.json"));
    Check("MTL conversion warns on duplicate material names without dropping either declaration",
        duplicateNamesResult.Materials == 2 &&
        duplicateNamesResult.Warnings.Any(w => w.Contains("declared more than once", StringComparison.OrdinalIgnoreCase)));

    string unterminatedMtl = Path.Combine(project, "Models", "unterminated-quote.mtl");
    File.WriteAllText(unterminatedMtl, "newmtl Broken\nmap_Kd \"textures/albedo.png\n");
    bool unterminatedQuoteRejected = false;
    try
    {
        new MtlMaterialConversionService().Convert(
            unterminatedMtl, Path.Combine(temp, "MaterialExport", "unterminated.material.json"));
    }
    catch (InvalidDataException)
    {
        unterminatedQuoteRejected = true;
    }
    Check("MTL conversion rejects unterminated quoted values instead of silently truncating paths",
        unterminatedQuoteRejected);
    bool materialOverwriteBlocked = false;
    try { new MtlMaterialConversionService().Convert(mtl, mtl); } catch (IOException) { materialOverwriteBlocked = true; }

    string existingManifestDirectory = Path.Combine(project, "Materials", "existing-manifest.json");
    Directory.CreateDirectory(existingManifestDirectory);
    bool materialDirectoryDestinationBlocked = false;
    try
    {
        new MtlMaterialConversionService().Convert(mtl, existingManifestDirectory, project);
    }
    catch (IOException) { materialDirectoryDestinationBlocked = true; }
    Check("MTL conversion preflights an existing output directory",
        materialDirectoryDestinationBlocked && Directory.Exists(existingManifestDirectory));

    string warningHeavyMtl = Path.Combine(project, "Materials", "warning-heavy.mtl");
    string warningHeavyJson = Path.Combine(temp, "WarningHeavyMaterialManifest.json");
    File.WriteAllLines(warningHeavyMtl, Enumerable.Repeat("newmtl", 10_005));
    MaterialConversionResult warningHeavyResult = new MtlMaterialConversionService().Convert(
        warningHeavyMtl, warningHeavyJson, project);
    Check("MTL conversion bounds retained warnings and reports omitted count",
        warningHeavyResult.Warnings.Count == 10_001 &&
        warningHeavyResult.Warnings[^1].Contains("5", StringComparison.Ordinal) &&
        warningHeavyResult.Warnings[^1].Contains("omitted", StringComparison.OrdinalIgnoreCase));

    if (!OperatingSystem.IsWindows())
    {
        string caseDistinctMaterialOutput = Path.Combine(
            Path.GetDirectoryName(mtl)!, Path.GetFileName(mtl).ToUpperInvariant());
        if (!string.Equals(mtl, caseDistinctMaterialOutput, StringComparison.Ordinal))
        {
            MaterialConversionResult caseDistinctMaterial = new MtlMaterialConversionService().Convert(
                mtl, caseDistinctMaterialOutput, project);
            Check("MTL conversion respects case-sensitive source/output path identity",
                caseDistinctMaterial.OutputPath == Path.GetFullPath(caseDistinctMaterialOutput) &&
                File.Exists(caseDistinctMaterialOutput));
        }
    }
    Check("Material conversion refuses to overwrite source MTL", materialOverwriteBlocked);

    string malformedMtl = Path.Combine(project, "Models", "malformed.mtl");
    File.WriteAllText(malformedMtl, "newmtl Bad\nKa nope 0 0\nNs -2\nTr invalid\n");
    MaterialConversionResult malformedMaterial = new MtlMaterialConversionService().Convert(
        malformedMtl, Path.Combine(temp, "MaterialExport", "malformed.material.json"));
    Check("MTL conversion warns on malformed vectors and scalar properties",
        malformedMaterial.Warnings.Count >= 3 && malformedMaterial.Materials == 1);
    string unknownMaterialDirectiveMtl = Path.Combine(project, "Models", "unknown-directive.mtl");
    File.WriteAllText(unknownMaterialDirectiveMtl,
        "newmtl FutureMaterial\nKd 0.2 0.3 0.4\nPr 0.6\nvendor_extension custom_value 17\n");
    string unknownMaterialDirectiveJson = Path.Combine(temp, "MaterialExport", "unknown-directive.material.json");
    new MtlMaterialConversionService().Convert(
        unknownMaterialDirectiveMtl, unknownMaterialDirectiveJson, project);
    using JsonDocument unknownMaterialDirectiveDocument =
        JsonDocument.Parse(File.ReadAllText(unknownMaterialDirectiveJson));
    JsonElement unknownMaterialDescription =
        unknownMaterialDirectiveDocument.RootElement.GetProperty("Materials")[0];
    Check("MTL conversion preserves raw unknown directives for future material translators",
        unknownMaterialDescription.GetProperty("UnsupportedProperties")[0].GetString() == "vendor_extension" &&
        unknownMaterialDescription.GetProperty("UnsupportedPropertyLines")[0].GetString() ==
            "vendor_extension custom_value 17");

    string duplicatePropertiesMtl = Path.Combine(project, "Models", "duplicate-properties.mtl");
    File.WriteAllText(duplicatePropertiesMtl,
        "newmtl DuplicateProperties\nKd 1 0 0\nKd 0 1 0\nKd 1 0 0 1\nNs 20 30\nKa 0 0 0 1\n");
    string duplicatePropertiesJson = Path.Combine(temp, "MaterialExport", "duplicate-properties.material.json");
    MaterialConversionResult duplicateProperties = new MtlMaterialConversionService().Convert(
        duplicatePropertiesMtl, duplicatePropertiesJson);
    using JsonDocument duplicatePropertiesDocument = JsonDocument.Parse(File.ReadAllText(duplicatePropertiesJson));
    double[] retainedDiffuse = duplicatePropertiesDocument.RootElement.GetProperty("Materials")[0]
        .GetProperty("Diffuse").EnumerateArray().Select(value => value.GetDouble()).ToArray();
    Check("MTL conversion warns on repeated properties and rejects extra vector/scalar components",
        duplicateProperties.Warnings.Any(w => w.Contains("declares 'Kd' more than once", StringComparison.OrdinalIgnoreCase)) &&
        duplicateProperties.Warnings.Any(w => w.Contains("invalid Kd vector", StringComparison.OrdinalIgnoreCase)) &&
        duplicateProperties.Warnings.Any(w => w.Contains("invalid or negative Ns", StringComparison.OrdinalIgnoreCase)) &&
        retainedDiffuse.SequenceEqual(new[] { 0d, 1d, 0d }));

    string rangeMtl = Path.Combine(project, "Models", "range-check.mtl");
    File.WriteAllText(rangeMtl,
        "newmtl RangeCheck\nNi -1\nd 1.5\nTr 1.2\nillum 99\n" +
        "newmtl HaloOpacity\nd -halo 0.25\nTf 0.1 0.2 0.3\nsharpness 25\n");
    string rangeJson = Path.Combine(temp, "MaterialExport", "range-check.material.json");
    MaterialConversionResult rangeMaterial = new MtlMaterialConversionService().Convert(rangeMtl, rangeJson);
    using JsonDocument rangeDocument = JsonDocument.Parse(File.ReadAllText(rangeJson));
    JsonElement rangeMaterialJson = rangeDocument.RootElement.GetProperty("Materials")[0];
    JsonElement haloOpacityMaterial = rangeDocument.RootElement.GetProperty("Materials")[1];
    Check("MTL conversion supports and preserves the d -halo opacity flag",
        Math.Abs(haloOpacityMaterial.GetProperty("Opacity").GetDouble() - 0.25) < 0.0001 &&
        haloOpacityMaterial.GetProperty("HaloOpacity").GetBoolean());
    Check("MTL conversion preserves Tf transmission filter and sharpness",
        haloOpacityMaterial.GetProperty("TransmissionFilter").GetArrayLength() == 3 &&
        Math.Abs(haloOpacityMaterial.GetProperty("TransmissionFilter")[1].GetDouble() - 0.2) < 0.0001 &&
        Math.Abs(haloOpacityMaterial.GetProperty("Sharpness").GetDouble() - 25) < 0.0001);
    Check("MTL conversion clamps opacity and warns on out-of-range values",
        rangeMaterial.Warnings.Count >= 4 && rangeMaterialJson.GetProperty("Opacity").GetDouble() == 0);
    Check("MTL conversion omits invalid optical density and illumination model",
        !rangeMaterialJson.TryGetProperty("OpticalDensity", out _) &&
        !rangeMaterialJson.TryGetProperty("IlluminationModel", out _));

    string roughnessMap = Path.Combine(project, "Models", "roughness.ppm");
    string metallicMap = Path.Combine(project, "Models", "metallic.ppm");
    File.WriteAllText(roughnessMap, "texture fixture");
    File.WriteAllText(metallicMap, "texture fixture");
    string pbrMtl = Path.Combine(project, "Models", "pbr.mtl");
    File.WriteAllText(pbrMtl,
        "newmtl Pbr\nPr 0.35\nPm 0.8\nmap_Pr roughness.ppm\nmap_Pm metallic.ppm\n" +
        "newmtl PbrOutOfRange\nPr 1.2\nPm -0.5\n");
    string pbrJson = Path.Combine(temp, "MaterialExport", "pbr.material.json");
    MaterialConversionResult pbrResult = new MtlMaterialConversionService().Convert(pbrMtl, pbrJson);
    using JsonDocument pbrDocument = JsonDocument.Parse(File.ReadAllText(pbrJson));
    JsonElement pbrMaterials = pbrDocument.RootElement.GetProperty("Materials");
    JsonElement pbrMaterial = pbrMaterials[0];
    JsonElement pbrOutOfRange = pbrMaterials[1];
    Check("MTL conversion preserves PBR roughness and metallic properties",
        pbrResult.Materials == 2 && pbrResult.TextureReferences == 2 &&
        Math.Abs(pbrMaterial.GetProperty("Roughness").GetDouble() - 0.35) < 0.0001 &&
        Math.Abs(pbrMaterial.GetProperty("Metallic").GetDouble() - 0.8) < 0.0001 &&
        pbrMaterial.GetProperty("Textures").GetArrayLength() == 2);
    Check("MTL conversion clamps out-of-range PBR values with warnings",
        pbrResult.Warnings.Count(w => w.Contains("outside [0, 1]", StringComparison.OrdinalIgnoreCase)) == 2 &&
        pbrOutOfRange.GetProperty("Roughness").GetDouble() == 1 &&
        pbrOutOfRange.GetProperty("Metallic").GetDouble() == 0);

    string outsideTexture = Path.Combine(temp, "outside-secret.ppm");
    File.WriteAllText(outsideTexture, "must not be resolved from MTL");
    string unsafeMtl = Path.Combine(project, "Models", "unsafe-paths.mtl");
    File.WriteAllText(unsafeMtl,
        "newmtl Unsafe\nmap_Kd ../../outside-secret.ppm\nmap_Ks " +
        outsideTexture.Replace("\\", "\\\\") + "\n");
    string unsafeManifest = Path.Combine(temp, "MaterialExport", "unsafe-paths.material.json");
    MaterialConversionResult unsafeResult = new MtlMaterialConversionService().Convert(unsafeMtl, unsafeManifest, project);
    using JsonDocument unsafeDocument = JsonDocument.Parse(File.ReadAllText(unsafeManifest));
    JsonElement unsafeTextures = unsafeDocument.RootElement.GetProperty("Materials")[0].GetProperty("Textures");
    Check("MTL conversion refuses parent-directory texture traversal",
        unsafeResult.Warnings.Any(w => w.Contains("outside the project asset root", StringComparison.OrdinalIgnoreCase)) &&
        !unsafeTextures[0].GetProperty("Exists").GetBoolean() &&
        !unsafeTextures[0].TryGetProperty("ResolvedPath", out _));
    Check("MTL conversion refuses absolute external texture paths",
        !unsafeTextures[1].TryGetProperty("ResolvedPath", out _) &&
        unsafeResult.Warnings.Count(w => w.Contains("outside the project asset root", StringComparison.OrdinalIgnoreCase)) == 2);

    string pbrObj = Path.Combine(project, "Models", "pbr.obj");
    File.WriteAllText(pbrObj,
        "mtllib pbr.mtl\nusemtl Pbr\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    CompatibilityReport pbrCompatibility = new CompatibilityAnalyzer().Analyze(
        await scanner.AnalyzeAsync(project), CompatibilityProfile.BuiltIns[0]);
    Check("Compatibility analysis recognizes converted PBR MTL values and texture maps",
        !pbrCompatibility.Issues.Any(issue =>
            issue.Asset == "Models/pbr.obj" &&
            (issue.Category == "Unverified MTL property" ||
             issue.Category == "Unverified MTL texture property")));

    string semanticPackage = Path.Combine(temp, "SemanticPackage");
    string semanticModels = Path.Combine(semanticPackage, "Models");
    string semanticMaterials = Path.Combine(semanticPackage, "Materials");
    string semanticTextures = Path.Combine(semanticMaterials, "textures");
    Directory.CreateDirectory(semanticModels);
    Directory.CreateDirectory(semanticTextures);
    string semanticObj = Path.Combine(semanticModels, "hero.obj");
    string semanticMtl = Path.Combine(semanticMaterials, "shared lib.mtl");
    string semanticTexture = Path.Combine(semanticTextures, "brick color.png");
    File.WriteAllText(semanticObj,
        "mtllib \"../Materials/shared lib.mtl\"\nusemtl \"Brick Wall\"\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
    File.WriteAllText(semanticMtl,
        "newmtl Brick Wall\nmap_Kd -o -1.0 0 0 -mm -1 1 -bm -0.5 \"textures/brick color.png\"\n");
    File.WriteAllBytes(semanticTexture, [137, 80, 78, 71]);
    PreparedPackageSemanticValidator semanticValidator = new();
    PreparedPackageSemanticValidationResult validSemantics =
        semanticValidator.Validate(semanticPackage);
    Check("Prepared-package semantic validation resolves quoted OBJ, MTL and texture paths with map options",
        validSemantics.IsValid && validSemantics.ObjFilesChecked == 1 &&
        validSemantics.MaterialLibrariesChecked == 1 && validSemantics.ReferencesChecked == 2);

    File.WriteAllText(semanticMtl,
        "newmtl Brick Wall\nmap_Kd \"textures/missing texture.png\"\n");
    PreparedPackageSemanticValidationResult missingTextureSemantics =
        semanticValidator.Validate(semanticPackage);
    Check("Prepared-package semantic validation reports missing MTL texture dependencies",
        !missingTextureSemantics.IsValid &&
        missingTextureSemantics.Issues.Any(issue =>
            issue.Contains("missing texture", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(semanticMtl,
        "newmtl Different Material\nmap_Kd \"textures/brick color.png\"\n");
    PreparedPackageSemanticValidationResult undefinedMaterialSemantics =
        semanticValidator.Validate(semanticPackage);
    Check("Prepared-package semantic validation reports OBJ usemtl names absent from referenced libraries",
        !undefinedMaterialSemantics.IsValid &&
        undefinedMaterialSemantics.Issues.Any(issue =>
            issue.Contains("Brick Wall", StringComparison.OrdinalIgnoreCase) &&
            issue.Contains("not defined", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(semanticMtl,
        "newmtl Brick Wall\nmap_Kd \"../../outside.png\"\n");
    PreparedPackageSemanticValidationResult traversalSemantics =
        semanticValidator.Validate(semanticPackage);
    Check("Prepared-package semantic validation rejects MTL texture paths escaping the package root",
        !traversalSemantics.IsValid &&
        traversalSemantics.Issues.Any(issue =>
            issue.Contains("escapes the package root", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllText(semanticObj,
        "mtllib \"../../outside.mtl\"\nusemtl Brick Wall\n");
    PreparedPackageSemanticValidationResult unsafeLibrarySemantics =
        semanticValidator.Validate(semanticPackage);
    Check("Prepared-package semantic validation rejects OBJ material-library paths escaping the package root",
        !unsafeLibrarySemantics.IsValid &&
        unsafeLibrarySemantics.Issues.Any(issue =>
            issue.Contains("unsafe material-library", StringComparison.OrdinalIgnoreCase)));

    using (var cancelledSemanticValidation = new CancellationTokenSource())
    {
        cancelledSemanticValidation.Cancel();
        bool semanticValidationCancelled = false;
        try { semanticValidator.Validate(semanticPackage, cancelledSemanticValidation.Token); }
        catch (OperationCanceledException) { semanticValidationCancelled = true; }
        Check("Prepared-package semantic validation honors pre-cancelled tokens",
            semanticValidationCancelled);
    }

    string packageFolder = Path.Combine(temp, "PreparedPackage");
    Directory.CreateDirectory(packageFolder);
    File.WriteAllText(Path.Combine(packageFolder, "model.obj"), "v 0 0 0\n");
    File.WriteAllText(Path.Combine(packageFolder, "readme.txt"), "prepared fixture");
    string packageManifestPath = Path.Combine(packageFolder, "portingstudio-package-manifest.json");
    PreparedPackageManifestService packageManifestService = new();
    PreparedPackageManifest packageManifest = packageManifestService.Create(packageFolder, packageManifestPath, project, CompatibilityProfile.BuiltIns[0].Name);
    using (var cancelledManifest = new CancellationTokenSource())
    {
        cancelledManifest.Cancel();
        bool createCancelled = false, verifyCancelled = false;
        try { packageManifestService.Create(packageFolder, Path.Combine(packageFolder, "cancelled-manifest.json"), project, CompatibilityProfile.BuiltIns[0].Name, cancelledManifest.Token); }
        catch (OperationCanceledException) { createCancelled = true; }
        try { packageManifestService.Verify(packageFolder, packageManifestPath, cancelledManifest.Token); }
        catch (OperationCanceledException) { verifyCancelled = true; }
        Check("Prepared package manifest creation honors pre-cancelled tokens", createCancelled);
        Check("Prepared package verification honors pre-cancelled tokens", verifyCancelled);
    }
    string packageManifestText = File.ReadAllText(packageManifestPath);
    Check("Prepared package manifest inventories files and SHA-256 hashes", packageManifest.FileCount == 2 && packageManifest.Files.All(f => f.Sha256.Length == 64) && packageManifestText.Contains("SHA-256") == false && packageManifestText.Contains("Sha256"));
    Check("Prepared package manifest explicitly disclaims executable compatibility", packageManifest.PackageStatus.Contains("NOT an Xbox 360 executable", StringComparison.Ordinal));
    PreparedPackageManifestService packageVerifier = new();
    PreparedPackageVerificationResult validPackage = packageVerifier.Verify(packageFolder, packageManifestPath);
    Check("Prepared package verifier accepts unchanged inventory and SHA-256 hashes",
        validPackage.IsValid && validPackage.VerifiedFiles == 2 &&
        validPackage.MissingFiles == 0 && validPackage.UnexpectedFiles == 0 && validPackage.ModifiedFiles == 0);

    PreparedPackageManifest missingTimestampManifest = packageManifest with
    {
        CreatedUtc = default
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(missingTimestampManifest));
    bool missingTimestampRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { missingTimestampRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier rejects a missing/default creation timestamp",
        missingTimestampRejected);

    PreparedPackageManifest missingLimitationsManifest = packageManifest with
    {
        Limitations = []
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(missingLimitationsManifest));
    bool missingLimitationsRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { missingLimitationsRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier rejects a missing package limitations declaration",
        missingLimitationsRejected);

    PreparedPackageManifest oversizedLimitationManifest = packageManifest with
    {
        Limitations = [new string('x', 1025)]
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(oversizedLimitationManifest));
    bool oversizedLimitationRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { oversizedLimitationRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier bounds individual limitation declarations",
        oversizedLimitationRejected);

    string unsafeManifestText = packageManifestText.Replace(
        "\"RelativePath\": \"readme.txt\"",
        "\"RelativePath\": \"../outside.txt\"",
        StringComparison.Ordinal);
    bool unsafeManifestPathRejected = false;
    if (unsafeManifestText != packageManifestText)
    {
        File.WriteAllText(packageManifestPath, unsafeManifestText);
        try { packageVerifier.Verify(packageFolder, packageManifestPath); }
        catch (InvalidDataException) { unsafeManifestPathRejected = true; }
        File.WriteAllText(packageManifestPath, packageManifestText);
    }
    Check("Prepared package verifier rejects manifest paths that escape the package root",
        unsafeManifestPathRejected);

    string alternateStreamManifestText = packageManifestText.Replace(
        "\"RelativePath\": \"readme.txt\"",
        "\"RelativePath\": \"readme.txt:payload\"",
        StringComparison.Ordinal);
    bool alternateStreamPathRejected = false;
    if (alternateStreamManifestText != packageManifestText)
    {
        File.WriteAllText(packageManifestPath, alternateStreamManifestText);
        try { packageVerifier.Verify(packageFolder, packageManifestPath); }
        catch (InvalidDataException) { alternateStreamPathRejected = true; }
        File.WriteAllText(packageManifestPath, packageManifestText);
    }
    Check("Prepared package verifier rejects NTFS alternate-stream path syntax",
        alternateStreamPathRejected);

    foreach (string nonPortablePath in new[] { "readme?.txt", "folder./file.txt", "CON.txt" })
    {
        string nonPortableManifestText = packageManifestText.Replace(
            "\"RelativePath\": \"readme.txt\"",
            "\"RelativePath\": \"" + nonPortablePath + "\"",
            StringComparison.Ordinal);
        bool nonPortablePathRejected = false;
        if (nonPortableManifestText != packageManifestText)
        {
            File.WriteAllText(packageManifestPath, nonPortableManifestText);
            try { packageVerifier.Verify(packageFolder, packageManifestPath); }
            catch (InvalidDataException) { nonPortablePathRejected = true; }
            finally { File.WriteAllText(packageManifestPath, packageManifestText); }
        }
        Check($"Prepared package verifier rejects non-portable path '{nonPortablePath}'",
            nonPortablePathRejected);
    }
    PreparedPackageManifest parsedPackageManifest =
        JsonSerializer.Deserialize<PreparedPackageManifest>(packageManifestText)!;
    PreparedPackageFile readmeEntry = parsedPackageManifest.Files.Single(
        item => item.RelativePath.Equals("readme.txt", StringComparison.OrdinalIgnoreCase));
    string duplicateInventoryPath = OperatingSystem.IsWindows()
        ? "README.TXT"
        : "readme.txt";
    PreparedPackageManifest duplicatePathManifest = parsedPackageManifest with
    {
        FileCount = parsedPackageManifest.FileCount + 1,
        TotalBytes = parsedPackageManifest.TotalBytes + readmeEntry.SizeBytes,
        Files = parsedPackageManifest.Files.Append(
            readmeEntry with { RelativePath = duplicateInventoryPath }).ToArray()
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(duplicatePathManifest));
    bool duplicateManifestPathRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { duplicateManifestPathRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier rejects duplicate inventory paths using filesystem path rules",
        duplicateManifestPathRejected);

    if (!OperatingSystem.IsWindows())
    {
        string caseSensitivePackage = Path.Combine(temp, "CaseSensitivePreparedPackage");
        string upperAssets = Path.Combine(caseSensitivePackage, "Assets");
        string lowerAssets = Path.Combine(caseSensitivePackage, "assets");
        Directory.CreateDirectory(upperAssets);
        Directory.CreateDirectory(lowerAssets);
        File.WriteAllText(Path.Combine(upperAssets, "mesh.obj"), "upper-case directory");
        File.WriteAllText(Path.Combine(lowerAssets, "mesh.obj"), "lower-case directory");
        string caseSensitiveManifestPath = Path.Combine(
            caseSensitivePackage, "portingstudio-package-manifest.json");
        PreparedPackageManifest caseSensitiveManifest = packageManifestService.Create(
            caseSensitivePackage, caseSensitiveManifestPath, project,
            CompatibilityProfile.BuiltIns[0].Name);
        PreparedPackageVerificationResult caseSensitiveVerification =
            packageVerifier.Verify(caseSensitivePackage, caseSensitiveManifestPath);
        Check("Prepared package manifest preserves distinct case-sensitive directory paths",
            caseSensitiveManifest.FileCount == 2 &&
            caseSensitiveManifest.Files.Select(item => item.RelativePath).Distinct(StringComparer.Ordinal).Count() == 2 &&
            caseSensitiveVerification.IsValid && caseSensitiveVerification.VerifiedFiles == 2);
    }

    PreparedPackageManifest mismatchedExtensionManifest = parsedPackageManifest with
    {
        Files = parsedPackageManifest.Files.Select(item =>
            item.RelativePath.Equals("readme.txt", StringComparison.OrdinalIgnoreCase)
                ? item with { Extension = ".png" }
                : item).ToArray()
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(mismatchedExtensionManifest));
    bool mismatchedExtensionRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { mismatchedExtensionRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier rejects file-extension metadata that disagrees with its path",
        mismatchedExtensionRejected);

    PreparedPackageManifest missingMetadataManifest = parsedPackageManifest with
    {
        PackageName = " "
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(missingMetadataManifest));
    bool missingMetadataRejected = false;
    try { packageVerifier.Verify(packageFolder, packageManifestPath); }
    catch (InvalidDataException) { missingMetadataRejected = true; }
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier rejects missing descriptive metadata",
        missingMetadataRejected);

    PreparedPackageManifest incorrectTotalsManifest = parsedPackageManifest with
    {
        TotalBytes = parsedPackageManifest.TotalBytes + 1
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(incorrectTotalsManifest));
    PreparedPackageVerificationResult incorrectTotals = packageVerifier.Verify(
        packageFolder, packageManifestPath);
    File.WriteAllText(packageManifestPath, packageManifestText);
    Check("Prepared package verifier flags inconsistent aggregate byte totals",
        !incorrectTotals.IsValid && incorrectTotals.Issues.Any(
            issue => issue.Contains("total byte count", StringComparison.OrdinalIgnoreCase)));

    string packageReadme = Path.Combine(packageFolder, "readme.txt");
    File.WriteAllText(packageReadme, "tampered fixture");
    PreparedPackageVerificationResult tamperedPackage = packageVerifier.Verify(packageFolder, packageManifestPath);
    Check("Prepared package verifier detects changed file contents",
        !tamperedPackage.IsValid && tamperedPackage.ModifiedFiles == 1 &&
        tamperedPackage.Issues.Any(issue => issue.Contains("SHA-256 mismatch", StringComparison.Ordinal)));
    File.WriteAllText(packageReadme, "prepared fixture");
    string unexpectedPackageFile = Path.Combine(packageFolder, "unexpected.bin");
    File.WriteAllText(unexpectedPackageFile, "not in manifest");
    PreparedPackageVerificationResult extraFilePackage = packageVerifier.Verify(packageFolder, packageManifestPath);
    Check("Prepared package verifier detects files absent from the manifest",
        !extraFilePackage.IsValid && extraFilePackage.UnexpectedFiles == 1);
    File.Delete(unexpectedPackageFile);
    File.Delete(packageReadme);
    PreparedPackageVerificationResult missingPackage = packageVerifier.Verify(packageFolder, packageManifestPath);
    Check("Prepared package verifier detects missing inventory files",
        !missingPackage.IsValid && missingPackage.MissingFiles == 1);

    const int excessiveMissingEntries = 10_050;
    PreparedPackageManifest excessiveIssuesManifest = parsedPackageManifest with
    {
        FileCount = excessiveMissingEntries,
        TotalBytes = 0,
        Files = Enumerable.Range(0, excessiveMissingEntries)
            .Select(index => new PreparedPackageFile(
                $"missing/asset{index:D5}.bin", 0, new string('0', 64), ".bin"))
            .ToArray()
    };
    File.WriteAllText(packageManifestPath, JsonSerializer.Serialize(excessiveIssuesManifest));
    PreparedPackageVerificationResult cappedDiagnostics;
    try
    {
        cappedDiagnostics = packageVerifier.Verify(packageFolder, packageManifestPath);
    }
    finally
    {
        File.WriteAllText(packageManifestPath, packageManifestText);
    }
    Check("Prepared package verifier caps diagnostic output while preserving full missing-file counts",
        cappedDiagnostics.MissingFiles == excessiveMissingEntries &&
        cappedDiagnostics.Issues.Count == 10_000 &&
        cappedDiagnostics.Issues[^1].StartsWith("Additional issues omitted:", StringComparison.Ordinal));
    bool packageOverwriteBlocked = false;
    try { new PreparedPackageManifestService().Create(packageFolder, packageManifestPath, project, CompatibilityProfile.BuiltIns[0].Name); } catch (IOException) { packageOverwriteBlocked = true; }
    Check("Package manifest refuses to overwrite an existing manifest", packageOverwriteBlocked);


    Xbox360ResourcePlanner.TextureEstimate bc1Base = Xbox360ResourcePlanner.EstimateTexture(
        4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, mipLevels: 1);
    const int xenosTilePitchBlocks = 32;
    const int xenosTileHeightBlocks = 32;
    const int bc1BytesPerBlock = 8;
    byte[] syntheticBc1Tiled = new byte[
        xenosTilePitchBlocks * xenosTileHeightBlocks * bc1BytesPerBlock];
    byte[] expectedBc1Linear = new byte[syntheticBc1Tiled.Length];
    bool[] visitedBc1Offsets = new bool[
        xenosTilePitchBlocks * xenosTileHeightBlocks];
    bool bc1AddressMapIsBijective = true;
    for (int y = 0; y < xenosTileHeightBlocks; y++)
    {
        for (int x = 0; x < xenosTilePitchBlocks; x++)
        {
            int sourceOffset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                x, y, xenosTilePitchBlocks, bc1BytesPerBlock);
            int blockIndex = sourceOffset / bc1BytesPerBlock;
            if (sourceOffset % bc1BytesPerBlock != 0 ||
                blockIndex < 0 || blockIndex >= visitedBc1Offsets.Length ||
                visitedBc1Offsets[blockIndex])
            {
                bc1AddressMapIsBijective = false;
                continue;
            }

            visitedBc1Offsets[blockIndex] = true;
            int linearOffset = (y * xenosTilePitchBlocks + x) * bc1BytesPerBlock;
            for (int b = 0; b < bc1BytesPerBlock; b++)
            {
                byte value = (byte)((x * 13 + y * 7 + b * 19) & 0xff);
                syntheticBc1Tiled[sourceOffset + b] = value;
                expectedBc1Linear[linearOffset + b] = value;
            }
        }
    }

    Check("Xenos BC1 2D tiled address matches documented golden offsets",
        Xbox360TextureUntiler.CalculateTiledBlockOffset(0, 8, 32, 8) == 4224 &&
        Xbox360TextureUntiler.CalculateTiledBlockOffset(0, 16, 32, 8) == 2048 &&
        Xbox360TextureUntiler.CalculateTiledBlockOffset(31, 31, 32, 8) == 8056);
    Check("Xenos BC1 2D tiled address is a bijection across a full macro tile",
        bc1AddressMapIsBijective && visitedBc1Offsets.All(value => value));

    bool smallElementTileMappingsValid = true;
    foreach ((int bytesPerBlock, int tileBlocks) in new[] { (1, 128), (2, 64) })
    {
        bool[] seenOffsets = new bool[tileBlocks * tileBlocks];
        for (int y = 0; y < tileBlocks; y++)
        {
            for (int x = 0; x < tileBlocks; x++)
            {
                int offset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                    x, y, tileBlocks, bytesPerBlock);
                int blockIndex = offset / bytesPerBlock;
                if (offset % bytesPerBlock != 0 ||
                    blockIndex < 0 || blockIndex >= seenOffsets.Length ||
                    seenOffsets[blockIndex])
                {
                    smallElementTileMappingsValid = false;
                    continue;
                }
                seenOffsets[blockIndex] = true;
            }
        }
        smallElementTileMappingsValid &= seenOffsets.All(value => value);
    }
    Check("Xenos 1-byte and 2-byte element maps use 128x128 and 64x64 address periods",
        Xbox360TextureUntiler.GetAddressPeriodBlocks(1) == 128 &&
        Xbox360TextureUntiler.GetAddressPeriodBlocks(2) == 64 &&
        smallElementTileMappingsValid);

    byte[] smallR8Tiled = new byte[2560];
    byte[] smallR8Linear = new byte[32 * 32];
    for (int y = 0; y < 32; y++)
    {
        for (int x = 0; x < 32; x++)
        {
            int tiledOffset = Xbox360TextureUntiler.CalculateTiledBlockOffset(x, y, 32, 1);
            byte value = (byte)((x * 5 + y * 9) & 0xff);
            smallR8Tiled[tiledOffset] = value;
            smallR8Linear[y * 32 + x] = value;
        }
    }
    Check("Xenos 1-byte texture supports 32-block storage pitch despite 128-block address period",
        Xbox360TextureUntiler.Untile2D(smallR8Tiled, 32, 32, 32, 1)
            .SequenceEqual(smallR8Linear));
    Check("Xenos BC1 2D untile restores row-major block order",
        Xbox360TextureUntiler.Untile2D(
            syntheticBc1Tiled, 32, 32, 32, 8).SequenceEqual(expectedBc1Linear));
    long requiredBc1MipBytes = Xbox360TextureUntiler.GetRequiredSourceBytes2D(32, 32, 32, 8);
    Check("Xenos 2D source-size planner matches a complete BC1 macro tile",
        requiredBc1MipBytes == syntheticBc1Tiled.Length);
    Check("Xenos 2D source-size planner accepts an exact-length source buffer",
        Xbox360TextureUntiler.Untile2D(
            syntheticBc1Tiled.AsSpan(0, checked((int)requiredBc1MipBytes)),
            32, 32, 32, 8).SequenceEqual(expectedBc1Linear));
    bool oneByteShort2DRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2D(
            syntheticBc1Tiled.AsSpan(0, checked((int)requiredBc1MipBytes - 1)),
            32, 32, 32, 8);
    }
    catch (InvalidDataException) { oneByteShort2DRejected = true; }
    Check("Xenos 2D source-size planner detects a one-byte-truncated payload",
        oneByteShort2DRejected);
    bool excessiveXenos2DAddressWorkRejected = false;
    try
    {
        Xbox360TextureUntiler.GetRequiredSourceBytes2D(8192, 4097, 8192, 1);
    }
    catch (InvalidDataException) { excessiveXenos2DAddressWorkRejected = true; }
    Check("Xenos 2D source-size planner bounds adversarial address-validation work",
        excessiveXenos2DAddressWorkRejected);
    bool excessiveXenos2DMipSetWorkRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2DMips(new[]
        {
            new Xbox360TextureMip2D(ReadOnlyMemory<byte>.Empty, 5500, 5500, 5504, 1),
            new Xbox360TextureMip2D(ReadOnlyMemory<byte>.Empty, 5500, 5500, 5504, 1),
            new Xbox360TextureMip2D(ReadOnlyMemory<byte>.Empty, 5500, 5500, 5504, 1)
        });
    }
    catch (InvalidDataException) { excessiveXenos2DMipSetWorkRejected = true; }
    Check("Xenos 2D mip-set planner bounds aggregate address-validation work",
        excessiveXenos2DMipSetWorkRejected);




    const int bc3BytesPerBlock = 16;
    byte[] syntheticBc3Tiled = new byte[
        xenosTilePitchBlocks * xenosTileHeightBlocks * bc3BytesPerBlock];
    byte[] expectedBc3Linear = new byte[syntheticBc3Tiled.Length];
    for (int y = 0; y < xenosTileHeightBlocks; y++)
    {
        for (int x = 0; x < xenosTilePitchBlocks; x++)
        {
            int sourceOffset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                x, y, xenosTilePitchBlocks, bc3BytesPerBlock);
            int linearOffset = (y * xenosTilePitchBlocks + x) * bc3BytesPerBlock;
            for (int b = 0; b < bc3BytesPerBlock; b++)
            {
                byte value = (byte)((x * 11 + y * 17 + b * 23) & 0xff);
                syntheticBc3Tiled[sourceOffset + b] = value;
                expectedBc3Linear[linearOffset + b] = value;
            }
        }
    }
    Check("Xenos BC3 2D untile restores 16-byte compression blocks",
        Xbox360TextureUntiler.Untile2D(
            syntheticBc3Tiled, 32, 32, 32, 16).SequenceEqual(expectedBc3Linear));

    byte[] mipLevel0 = (byte[])syntheticBc1Tiled.Clone();
    byte[] mipLevel1 = (byte[])syntheticBc1Tiled.Clone();
    var independentMipSet = new[]
    {
        new Xbox360TextureMip2D(mipLevel0, 32, 32, 32, 8),
        new Xbox360TextureMip2D(mipLevel1, 16, 16, 32, 8)
    };
    IReadOnlyList<byte[]> untiledMipSet = Xbox360TextureUntiler.Untile2DMips(independentMipSet);
    Check("Xenos independently stored mip set untile preserves each level's visible dimensions",
        untiledMipSet.Count == 2 &&
        untiledMipSet[0].Length == 32 * 32 * 8 &&
        untiledMipSet[1].Length == 16 * 16 * 8 &&
        untiledMipSet[0].SequenceEqual(Xbox360TextureUntiler.Untile2D(mipLevel0, 32, 32, 32, 8)) &&
        untiledMipSet[1].SequenceEqual(Xbox360TextureUntiler.Untile2D(mipLevel1, 16, 16, 32, 8)));
    bool mipSetBudgetRejected = false;
    try { Xbox360TextureUntiler.Untile2DMips(independentMipSet, maximumTotalOutputBytes: 100); }
    catch (InvalidDataException) { mipSetBudgetRejected = true; }
    Check("Xenos mip set enforces aggregate output budget before allocation", mipSetBudgetRejected);
    bool emptyMipSetRejected = false;
    try { Xbox360TextureUntiler.Untile2DMips(Array.Empty<Xbox360TextureMip2D>()); }
    catch (ArgumentOutOfRangeException) { emptyMipSetRejected = true; }
    Check("Xenos mip set rejects an empty descriptor list", emptyMipSetRejected);
    bool growingMipRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2DMips(new[]
        {
            new Xbox360TextureMip2D(Array.Empty<byte>(), 8, 8, 32, 8),
            new Xbox360TextureMip2D(Array.Empty<byte>(), 16, 8, 32, 8)
        });
    }
    catch (InvalidDataException) { growingMipRejected = true; }
    Check("Xenos 2D mip set rejects dimensions that grow between levels", growingMipRejected);
    bool inconsistentMipFormatRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2DMips(new[]
        {
            new Xbox360TextureMip2D(Array.Empty<byte>(), 8, 8, 32, 8),
            new Xbox360TextureMip2D(Array.Empty<byte>(), 4, 4, 32, 16)
        });
    }
    catch (InvalidDataException) { inconsistentMipFormatRejected = true; }
    Check("Xenos 2D mip set rejects inconsistent block formats", inconsistentMipFormatRejected);
    using (var cancelledMipSet = new CancellationTokenSource())
    {
        cancelledMipSet.Cancel();
        bool cancellationObserved = false;
        try { Xbox360TextureUntiler.Untile2DMips(independentMipSet, cancellationToken: cancelledMipSet.Token); }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos mip set honors cancellation before processing", cancellationObserved);
    }
    bool nullMipDescriptorRejected = false;
    try { Xbox360TextureUntiler.Untile2DMips(new Xbox360TextureMip2D[] { null! }); }
    catch (ArgumentNullException) { nullMipDescriptorRejected = true; }
    Check("Xenos 2D mip set rejects null descriptors", nullMipDescriptorRejected);
    bool invalidMipBudgetRejected = false;
    try { Xbox360TextureUntiler.Untile2DMips(independentMipSet, maximumTotalOutputBytes: 0); }
    catch (ArgumentOutOfRangeException) { invalidMipBudgetRejected = true; }
    Check("Xenos 2D mip set rejects non-positive aggregate budgets", invalidMipBudgetRejected);
    bool truncatedMipSetRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2DMips(new[]
        {
            new Xbox360TextureMip2D(Array.Empty<byte>(), 1, 1, 32, 8)
        });
    }
    catch (InvalidDataException) { truncatedMipSetRejected = true; }
    Check("Xenos 2D mip set rejects truncated source payloads", truncatedMipSetRejected);
    bool inconsistentMipEndianRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2DMips(new[]
        {
            new Xbox360TextureMip2D(Array.Empty<byte>(), 8, 8, 32, 8),
            new Xbox360TextureMip2D(Array.Empty<byte>(), 4, 4, 32, 8,
                Xbox360TextureEndianMode.Swap8In16)
        });
    }
    catch (InvalidDataException) { inconsistentMipEndianRejected = true; }
    Check("Xenos 2D mip set rejects inconsistent endian modes", inconsistentMipEndianRejected);

    const int xenos3DWidthBlocks = 32;
    const int xenos3DHeightBlocks = 16;
    const int xenos3DDepthBlocks = 4;
    byte[] syntheticXenos3D = new byte[
        xenos3DWidthBlocks * 32 * xenos3DDepthBlocks * bc1BytesPerBlock];
    byte[] expectedXenos3D = new byte[
        xenos3DWidthBlocks * xenos3DHeightBlocks * xenos3DDepthBlocks * bc1BytesPerBlock];
    bool xenos3DAddressMapIsBijective = true;
    bool[] visitedXenos3DOffsets = new bool[
        xenos3DWidthBlocks * xenos3DHeightBlocks * xenos3DDepthBlocks];
    for (int z = 0; z < xenos3DDepthBlocks; z++)
    {
        for (int y = 0; y < xenos3DHeightBlocks; y++)
        {
            for (int x = 0; x < xenos3DWidthBlocks; x++)
            {
                long sourceOffset = Xbox360TextureUntiler.CalculateTiledBlockOffset3D(
                    x, y, z, 32, 32, bc1BytesPerBlock);
                int blockIndex = checked((int)(sourceOffset / bc1BytesPerBlock));
                if (sourceOffset % bc1BytesPerBlock != 0 ||
                    blockIndex < 0 || blockIndex >= visitedXenos3DOffsets.Length ||
                    visitedXenos3DOffsets[blockIndex])
                {
                    xenos3DAddressMapIsBijective = false;
                    continue;
                }

                visitedXenos3DOffsets[blockIndex] = true;
                int destinationOffset =
                    ((z * xenos3DHeightBlocks + y) * xenos3DWidthBlocks + x) *
                    bc1BytesPerBlock;
                for (int b = 0; b < bc1BytesPerBlock; b++)
                {
                    byte value = (byte)((x * 3 + y * 5 + z * 11 + b * 17) & 0xff);
                    syntheticXenos3D[checked((int)sourceOffset) + b] = value;
                    expectedXenos3D[destinationOffset + b] = value;
                }
            }
        }
    }
    Check("Xenos 3D BC1 address matches documented reference vectors",
        Xbox360TextureUntiler.CalculateTiledBlockOffset3D(0, 8, 0, 32, 32, 8) == 2176 &&
        Xbox360TextureUntiler.CalculateTiledBlockOffset3D(0, 0, 1, 32, 32, 8) == 4096 &&
        Xbox360TextureUntiler.CalculateTiledBlockOffset3D(31, 15, 3, 32, 32, 8) == 16248);
    Check("Xenos 3D address map is bijective across one 32x16x4 macro tile",
        xenos3DAddressMapIsBijective && visitedXenos3DOffsets.All(value => value));
    Check("Xenos 3D BC1 untile restores Z/Y/X row-major block order",
        Xbox360TextureUntiler.Untile3D(
            syntheticXenos3D, 32, 16, 4, 32, 32, 8)
            .SequenceEqual(expectedXenos3D));
    long requiredBc1VolumeBytes = Xbox360TextureUntiler.GetRequiredSourceBytes3D(
        32, 16, 4, 32, 32, 8);
    Check("Xenos 3D source-size planner stays within supplied storage",
        requiredBc1VolumeBytes > 0 && requiredBc1VolumeBytes <= syntheticXenos3D.Length);
    Check("Xenos 3D source-size planner accepts an exact-length source buffer",
        Xbox360TextureUntiler.Untile3D(
            syntheticXenos3D.AsSpan(0, checked((int)requiredBc1VolumeBytes)),
            32, 16, 4, 32, 32, 8).SequenceEqual(expectedXenos3D));
    bool oneByteShort3DRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3D(
            syntheticXenos3D.AsSpan(0, checked((int)requiredBc1VolumeBytes - 1)),
            32, 16, 4, 32, 32, 8);
    }
    catch (InvalidDataException) { oneByteShort3DRejected = true; }
    Check("Xenos 3D source-size planner detects a one-byte-truncated payload",
        oneByteShort3DRejected);
    bool excessiveXenos3DAddressWorkRejected = false;
    try
    {
        Xbox360TextureUntiler.GetRequiredSourceBytes3D(512, 512, 129, 512, 512, 1);
    }
    catch (InvalidDataException) { excessiveXenos3DAddressWorkRejected = true; }
    Check("Xenos 3D source-size planner bounds adversarial address-validation work",
        excessiveXenos3DAddressWorkRejected);
    bool excessiveXenos3DMipSetWorkRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3DMips(new[]
        {
            new Xbox360TextureMip3D(ReadOnlyMemory<byte>.Empty, 300, 300, 300, 320, 320, 1),
            new Xbox360TextureMip3D(ReadOnlyMemory<byte>.Empty, 300, 300, 300, 320, 320, 1),
            new Xbox360TextureMip3D(ReadOnlyMemory<byte>.Empty, 300, 300, 300, 320, 320, 1)
        });
    }
    catch (InvalidDataException) { excessiveXenos3DMipSetWorkRejected = true; }
    Check("Xenos 3D mip-set planner bounds aggregate address-validation work",
        excessiveXenos3DMipSetWorkRejected);




    byte[] secondSyntheticXenos3D = syntheticXenos3D
        .Select(value => (byte)(value ^ 0x5A)).ToArray();
    var independentVolumeMips = new[]
    {
        new Xbox360TextureMip3D(syntheticXenos3D, 32, 16, 4, 32, 32, 8),
        new Xbox360TextureMip3D(secondSyntheticXenos3D, 16, 8, 2, 32, 32, 8)
    };
    IReadOnlyList<byte[]> untiledVolumeMipSet =
        Xbox360TextureUntiler.Untile3DMips(independentVolumeMips);
    Check("Xenos independently stored 3D mip set matches individual level untile",
        untiledVolumeMipSet.Count == 2 &&
        untiledVolumeMipSet[0].SequenceEqual(
            Xbox360TextureUntiler.Untile3D(syntheticXenos3D, 32, 16, 4, 32, 32, 8)) &&
        untiledVolumeMipSet[1].SequenceEqual(
            Xbox360TextureUntiler.Untile3D(secondSyntheticXenos3D, 16, 8, 2, 32, 32, 8)) &&
        !untiledVolumeMipSet[0].SequenceEqual(untiledVolumeMipSet[1]));
    bool volumeMipBudgetRejected = false;
    try { Xbox360TextureUntiler.Untile3DMips(independentVolumeMips, maximumTotalOutputBytes: 100); }
    catch (InvalidDataException) { volumeMipBudgetRejected = true; }
    Check("Xenos 3D mip set enforces aggregate output budget", volumeMipBudgetRejected);
    bool emptyVolumeMipSetRejected = false;
    try { Xbox360TextureUntiler.Untile3DMips(Array.Empty<Xbox360TextureMip3D>()); }
    catch (ArgumentOutOfRangeException) { emptyVolumeMipSetRejected = true; }
    Check("Xenos 3D mip set rejects empty descriptors", emptyVolumeMipSetRejected);
    using (var cancelledVolumeMipSet = new CancellationTokenSource())
    {
        cancelledVolumeMipSet.Cancel();
        bool cancellationObserved = false;
        try { Xbox360TextureUntiler.Untile3DMips(independentVolumeMips, cancellationToken: cancelledVolumeMipSet.Token); }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 3D mip set observes cancellation before processing", cancellationObserved);
    }
    bool nullVolumeMipDescriptorRejected = false;
    try { Xbox360TextureUntiler.Untile3DMips(new Xbox360TextureMip3D[] { null! }); }
    catch (ArgumentNullException) { nullVolumeMipDescriptorRejected = true; }
    Check("Xenos 3D mip set rejects null descriptors", nullVolumeMipDescriptorRejected);
    bool invalidVolumeMipBudgetRejected = false;
    try { Xbox360TextureUntiler.Untile3DMips(independentVolumeMips, maximumTotalOutputBytes: 0); }
    catch (ArgumentOutOfRangeException) { invalidVolumeMipBudgetRejected = true; }
    Check("Xenos 3D mip set rejects non-positive aggregate budgets", invalidVolumeMipBudgetRejected);
    bool truncatedVolumeMipSetRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3DMips(new[]
        {
            new Xbox360TextureMip3D(Array.Empty<byte>(), 1, 1, 1, 32, 32, 8)
        });
    }
    catch (InvalidDataException) { truncatedVolumeMipSetRejected = true; }
    Check("Xenos 3D mip set rejects truncated source payloads", truncatedVolumeMipSetRejected);
    bool inconsistentVolumeMipEndianRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3DMips(new[]
        {
            new Xbox360TextureMip3D(Array.Empty<byte>(), 8, 8, 2, 32, 32, 8),
            new Xbox360TextureMip3D(Array.Empty<byte>(), 4, 4, 1, 32, 32, 8,
                Xbox360TextureEndianMode.Swap8In16)
        });
    }
    catch (InvalidDataException) { inconsistentVolumeMipEndianRejected = true; }
    Check("Xenos 3D mip set rejects inconsistent endian modes", inconsistentVolumeMipEndianRejected);

    bool growingVolumeMipRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3DMips(new[]
        {
            new Xbox360TextureMip3D(Array.Empty<byte>(), 8, 8, 2, 32, 32, 8),
            new Xbox360TextureMip3D(Array.Empty<byte>(), 16, 8, 2, 32, 32, 8)
        });
    }
    catch (InvalidDataException) { growingVolumeMipRejected = true; }
    Check("Xenos 3D mip set rejects dimensions that grow between levels", growingVolumeMipRejected);
    bool inconsistentVolumeMipFormatRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3DMips(new[]
        {
            new Xbox360TextureMip3D(Array.Empty<byte>(), 8, 8, 2, 32, 32, 8),
            new Xbox360TextureMip3D(Array.Empty<byte>(), 4, 4, 1, 32, 32, 16)
        });
    }
    catch (InvalidDataException) { inconsistentVolumeMipFormatRejected = true; }
    Check("Xenos 3D mip set rejects inconsistent block formats", inconsistentVolumeMipFormatRejected);

    var xenos3DOneBytePeriod = Xbox360TextureUntiler.GetAddressPeriod3DBlocks(1);
    var xenos3DBc1Period = Xbox360TextureUntiler.GetAddressPeriod3DBlocks(8);
    Check("Xenos 3D address periods distinguish 1-byte from larger elements",
        xenos3DOneBytePeriod == (64, 32, 8) &&
        xenos3DBc1Period == (32, 32, 8));

    var xenos3DTwoBytePeriod = Xbox360TextureUntiler.GetAddressPeriod3DBlocks(2);
    Check("Xenos 3D 2-byte elements use the 32x32x8 address period",
        xenos3DTwoBytePeriod == (32, 32, 8));

    byte[] oneByteTiledVolume = new byte[64 * 32 * 8];
    byte[] oneByteLinearVolume = new byte[oneByteTiledVolume.Length];
    for (int z = 0; z < 8; z++)
    {
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                int offset = checked((int)Xbox360TextureUntiler.CalculateTiledBlockOffset3D(
                    x, y, z, 64, 32, 1));
                byte value = (byte)((x * 3 + y * 5 + z * 11) & 0xff);
                oneByteTiledVolume[offset] = value;
                oneByteLinearVolume[(z * 32 + y) * 64 + x] = value;
            }
        }
    }
    Check("Xenos 3D 1-byte Untile3D round-trips a complete 64x32x8 address period",
        Xbox360TextureUntiler.Untile3D(
            oneByteTiledVolume, 64, 32, 8, 64, 32, 1)
            .SequenceEqual(oneByteLinearVolume));

    byte[] bc1TiledVolume = new byte[32 * 32 * 8 * 8];
    byte[] bc1LinearVolume = new byte[bc1TiledVolume.Length];
    for (int z = 0; z < 8; z++)
    {
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                int offset = checked((int)Xbox360TextureUntiler.CalculateTiledBlockOffset3D(
                    x, y, z, 32, 32, 8));
                int linearOffset = ((z * 32 + y) * 32 + x) * 8;
                for (int b = 0; b < 8; b++)
                {
                    byte value = (byte)((x * 3 + y * 5 + z * 11 + b * 17) & 0xff);
                    bc1TiledVolume[offset + b] = value;
                    bc1LinearVolume[linearOffset + b] = value;
                }
            }
        }
    }
    Check("Xenos 3D BC1 Untile3D round-trips a complete 32x32x8 address period",
        Xbox360TextureUntiler.Untile3D(
            bc1TiledVolume, 32, 32, 8, 32, 32, 8)
            .SequenceEqual(bc1LinearVolume));

    bool xenos3DOneBytePeriodBijective = true;
    bool[] visitedXenos3DOneByte = new bool[64 * 32 * 8];
    for (int z = 0; z < 8; z++)
    {
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                long offset = Xbox360TextureUntiler.CalculateTiledBlockOffset3D(
                    x, y, z, 64, 32, 1);
                if (offset < 0 || offset >= visitedXenos3DOneByte.Length ||
                    visitedXenos3DOneByte[(int)offset])
                    xenos3DOneBytePeriodBijective = false;
                else
                    visitedXenos3DOneByte[(int)offset] = true;
            }
        }
    }
    Check("Xenos 3D 1-byte address map is bijective across its 64x32x8 period",
        xenos3DOneBytePeriodBijective && visitedXenos3DOneByte.All(value => value));

    bool xenos3DBc1PeriodBijective = true;
    bool[] visitedXenos3DBc1 = new bool[32 * 32 * 8];
    for (int z = 0; z < 8; z++)
    {
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                long offset = Xbox360TextureUntiler.CalculateTiledBlockOffset3D(
                    x, y, z, 32, 32, 8);
                int blockIndex = checked((int)(offset / 8));
                if (offset % 8 != 0 || blockIndex < 0 ||
                    blockIndex >= visitedXenos3DBc1.Length ||
                    visitedXenos3DBc1[blockIndex])
                    xenos3DBc1PeriodBijective = false;
                else
                    visitedXenos3DBc1[blockIndex] = true;
            }
        }
    }
    Check("Xenos 3D BC1 address map is bijective across its 32x32x8 period",
        xenos3DBc1PeriodBijective && visitedXenos3DBc1.All(value => value));

    bool truncatedXenos3DRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile3D(
            syntheticXenos3D.AsSpan(0, 8), 32, 16, 4, 32, 32, 8);
    }
    catch (InvalidDataException) { truncatedXenos3DRejected = true; }
    Check("Xenos 3D untile rejects truncated volume payloads", truncatedXenos3DRejected);

    using (var cancelledXenos3DUntile = new CancellationTokenSource())
    {
        cancelledXenos3DUntile.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureUntiler.Untile3D(
                syntheticXenos3D, 32, 16, 4, 32, 32, 8,
                cancellationToken: cancelledXenos3DUntile.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 3D untile observes cancellation", cancellationObserved);
    }

    byte[] endianInput = { 0x01, 0x02, 0x03, 0x04 };
    Check("Xenos 8-in-16 endian transform swaps each halfword",
        Xbox360TextureUntiler.ApplyEndianTransform(
            endianInput, Xbox360TextureEndianMode.Swap8In16)
            .SequenceEqual(new byte[] { 0x02, 0x01, 0x04, 0x03 }) &&
        endianInput.SequenceEqual(new byte[] { 0x01, 0x02, 0x03, 0x04 }));

    byte[] oneTiledBc1Block = { 1, 2, 3, 4, 5, 6, 7, 8 };
    Check("Xenos BC1 untile can normalize 8-in-16 endian order in the same pass",
        Xbox360TextureUntiler.Untile2D(
            oneTiledBc1Block, 1, 1, 32, 8,
            Xbox360TextureEndianMode.Swap8In16)
            .SequenceEqual(new byte[] { 2, 1, 4, 3, 6, 5, 8, 7 }));
    Check("Xenos 8-in-32 endian transform reverses each word",
        Xbox360TextureUntiler.ApplyEndianTransform(
            endianInput, Xbox360TextureEndianMode.Swap8In32)
            .SequenceEqual(new byte[] { 0x04, 0x03, 0x02, 0x01 }));
    Check("Xenos 16-in-32 endian transform swaps word halves",
        Xbox360TextureUntiler.ApplyEndianTransform(
            endianInput, Xbox360TextureEndianMode.Swap16In32)
            .SequenceEqual(new byte[] { 0x03, 0x04, 0x01, 0x02 }));
    Check("Xenos no-swap endian mode preserves element bytes",
        Xbox360TextureUntiler.ApplyEndianTransform(
            endianInput, Xbox360TextureEndianMode.None).SequenceEqual(endianInput));

    bool invalidEndianUnitRejected = false;
    try
    {
        Xbox360TextureUntiler.ApplyEndianTransform(
            new byte[] { 0x01, 0x02, 0x03 },
            Xbox360TextureEndianMode.Swap8In32);
    }
    catch (InvalidDataException) { invalidEndianUnitRejected = true; }
    Check("Xenos endian transform rejects partial 32-bit elements", invalidEndianUnitRejected);

    bool truncatedXenosMipRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2D(
            new byte[8], 32, 32, 32, 8);
    }
    catch (InvalidDataException) { truncatedXenosMipRejected = true; }
    Check("Xenos 2D untile rejects truncated tile allocations", truncatedXenosMipRejected);

    bool unalignedXenosPitchRejected = false;
    try
    {
        Xbox360TextureUntiler.Untile2D(
            new byte[32 * 32 * 8], 16, 16, 16, 8);
    }
    catch (ArgumentOutOfRangeException) { unalignedXenosPitchRejected = true; }
    Check("Xenos 2D untile rejects pitches that violate 32-block alignment",
        unalignedXenosPitchRejected);

    using (var cancelledXenosUntile = new CancellationTokenSource())
    {
        cancelledXenosUntile.Cancel();
        bool cancellationObserved = false;
        try
        {
            Xbox360TextureUntiler.Untile2D(
                syntheticBc1Tiled, 32, 32, 32, 8, cancelledXenosUntile.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("Xenos 2D untile observes cancellation before processing",
            cancellationObserved);
    }

    byte[] croppedBc1 = Xbox360TextureUntiler.Untile2D(
        syntheticBc1Tiled, 19, 21, 32, 8);
    Check("Xenos 2D untile crops visible blocks from a padded macro-tile allocation",
        croppedBc1.Length == 19 * 21 * 8 &&
        croppedBc1.AsSpan(0, 8).SequenceEqual(expectedBc1Linear.AsSpan(0, 8)));

    Check("Xbox 360 resource planner calculates BC1 4x4 block payload",
        bc1Base.BaseLevelBytes == 8 && bc1Base.MipChainBytes == 8);

    Xbox360ResourcePlanner.VolumeTextureEstimate bc1Volume =
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            5, 7, 3, Xbox360ResourcePlanner.TextureFormat.Bc1,
            mipLevels: 1, allocationAlignmentBytes: 64);
    Check("Xbox 360 resource planner estimates compressed 3D texture block volume",
        bc1Volume.BaseLevelBytes == 96 &&
        bc1Volume.MipChainBytes == 96 &&
        bc1Volume.AlignedAllocationBytes == 128 &&
        bc1Volume.BlockWidth == 4 && bc1Volume.BlockHeight == 4 &&
        bc1Volume.BytesPerBlock == 8);
    Xbox360ResourcePlanner.VolumeTextureEstimate bc1VolumeMips =
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            5, 7, 3, Xbox360ResourcePlanner.TextureFormat.Bc1);
    Check("Xbox 360 resource planner halves 3D width, height and depth through mip levels",
        bc1VolumeMips.MipLevels == 3 &&
        bc1VolumeMips.BaseLevelBytes == 96 &&
        bc1VolumeMips.MipChainBytes == 112);
    Xbox360ResourcePlanner.VolumeTextureEstimate rgbaVolume =
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            2, 2, 2, Xbox360ResourcePlanner.TextureFormat.Rgba32);
    Check("Xbox 360 resource planner estimates uncompressed 3D mip chains",
        rgbaVolume.BaseLevelBytes == 32 &&
        rgbaVolume.MipChainBytes == 36 &&
        rgbaVolume.MipLevels == 2);
    bool invalidVolumeDepthRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            4, 4, 0, Xbox360ResourcePlanner.TextureFormat.Bc1);
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeDepthRejected = true; }
    Check("Xbox 360 resource planner rejects invalid 3D texture depth",
        invalidVolumeDepthRejected);
    bool invalidVolumeMipCountRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            4, 4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, mipLevels: 4);
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeMipCountRejected = true; }
    Check("Xbox 360 resource planner rejects impossible 3D mip counts",
        invalidVolumeMipCountRejected);
    bool invalidVolumeAlignmentRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            4, 4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1,
            allocationAlignmentBytes: 0);
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeAlignmentRejected = true; }
    Check("Xbox 360 resource planner rejects invalid 3D texture allocation alignment",
        invalidVolumeAlignmentRejected);

    Xbox360ResourcePlanner.VolumeTextureSetEstimate volumeTextureSet =
        Xbox360ResourcePlanner.EstimateVolumeTextureSet(
        [
            new Xbox360ResourcePlanner.VolumeTextureRequest(
                4, 4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, MipLevels: 1),
            new Xbox360ResourcePlanner.VolumeTextureRequest(
                2, 2, 2, Xbox360ResourcePlanner.TextureFormat.Rgba32, MipLevels: 1)
        ],
        unifiedMemoryBudgetBytes: 50,
        allocationAlignmentBytes: 16);
    Check("Xbox 360 resource planner aggregates mixed 3D texture sets",
        volumeTextureSet.Textures.Count == 2 &&
        volumeTextureSet.TotalLogicalBytes == 64 &&
        volumeTextureSet.TotalAlignedBytes == 64 &&
        volumeTextureSet.ExceedsUnifiedMemoryBudget &&
        Math.Abs(volumeTextureSet.BudgetUtilizationPercent - 128d) < 0.0001 &&
        volumeTextureSet.TotalAlignedBytes ==
            volumeTextureSet.Textures.Sum(texture => texture.AlignedAllocationBytes));

    bool invalidVolumeSetBudgetRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTextureSet(
            Array.Empty<Xbox360ResourcePlanner.VolumeTextureRequest>(),
            unifiedMemoryBudgetBytes: 0);
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeSetBudgetRejected = true; }
    Check("Xbox 360 volume texture-set planner validates budget for empty sets",
        invalidVolumeSetBudgetRejected);

    using (var cancelledVolumePlan = new CancellationTokenSource())
    {
        cancelledVolumePlan.Cancel();
        bool volumePlanningCancelled = false;
        try
        {
            Xbox360ResourcePlanner.EstimateVolumeTextureSet(
                [new Xbox360ResourcePlanner.VolumeTextureRequest(
                    4, 4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1)],
                cancellationToken: cancelledVolumePlan.Token);
        }
        catch (OperationCanceledException) { volumePlanningCancelled = true; }
        Check("Xbox 360 volume texture-set planning honors cancellation",
            volumePlanningCancelled);
    }

    bool excessiveVolumeSetRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTextureSet(
            Enumerable.Repeat(
                new Xbox360ResourcePlanner.VolumeTextureRequest(
                    1, 1, 1, Xbox360ResourcePlanner.TextureFormat.Rgba32),
                Xbox360ResourcePlanner.MaximumTextureRequests + 1));
    }
    catch (InvalidDataException) { excessiveVolumeSetRejected = true; }
    Check("Xbox 360 volume texture-set planning enforces a bounded request count",
        excessiveVolumeSetRejected);

    bool invalidVolumeSetAlignmentRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateVolumeTextureSet(
            Array.Empty<Xbox360ResourcePlanner.VolumeTextureRequest>(),
            allocationAlignmentBytes: 0);
    }
    catch (ArgumentOutOfRangeException) { invalidVolumeSetAlignmentRejected = true; }
    Check("Xbox 360 volume texture-set planner validates alignment for empty sets",
        invalidVolumeSetAlignmentRejected);

    Xbox360ResourcePlanner.TextureEstimate bc3OddDimensions = Xbox360ResourcePlanner.EstimateTexture(
        5, 7, Xbox360ResourcePlanner.TextureFormat.Bc3, mipLevels: 1);
    Check("Xbox 360 resource planner rounds BC3 partial blocks upward",
        bc3OddDimensions.BaseLevelBytes == 64);

    Xbox360ResourcePlanner.TextureEstimate bc4OddDimensions = Xbox360ResourcePlanner.EstimateTexture(
        5, 7, Xbox360ResourcePlanner.TextureFormat.Bc4, mipLevels: 1);
    Check("Xbox 360 resource planner estimates BC4 single-channel partial blocks",
        bc4OddDimensions.BaseLevelBytes == 32 &&
        bc4OddDimensions.BytesPerBlock == 8 &&
        bc4OddDimensions.BlockWidth == 4 &&
        bc4OddDimensions.BlockHeight == 4);

    Xbox360ResourcePlanner.VolumeTextureEstimate bc4Volume =
        Xbox360ResourcePlanner.EstimateVolumeTexture(
            5, 7, 3, Xbox360ResourcePlanner.TextureFormat.Bc4, mipLevels: 1);
    Check("Xbox 360 resource planner estimates BC4 3D block payload",
        bc4Volume.BaseLevelBytes == 96 && bc4Volume.MipChainBytes == 96);

    Xbox360ResourcePlanner.TextureEstimate bc5OddDimensions = Xbox360ResourcePlanner.EstimateTexture(
        5, 7, Xbox360ResourcePlanner.TextureFormat.Bc5, mipLevels: 1);
    Check("Xbox 360 resource planner estimates BC5 two-channel partial blocks",
        bc5OddDimensions.BaseLevelBytes == 64 &&
        bc5OddDimensions.BytesPerBlock == 16 &&
        bc5OddDimensions.BlockWidth == 4 &&
        bc5OddDimensions.BlockHeight == 4);

    bool emptyTextureSetRejectsInvalidAlignment = false;
    try
    {
        Xbox360ResourcePlanner.EstimateTextureSet(
            Array.Empty<Xbox360ResourcePlanner.TextureRequest>(),
            allocationAlignmentBytes: 0);
    }
    catch (ArgumentOutOfRangeException) { emptyTextureSetRejectsInvalidAlignment = true; }
    Check("Xbox 360 resource planner validates alignment even for an empty texture set",
        emptyTextureSetRejectsInvalidAlignment);

    Xbox360ResourcePlanner.TextureEstimate bc1Mips = Xbox360ResourcePlanner.EstimateTexture(
        4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1);
    Check("Xbox 360 resource planner counts minimum one block per compressed mip",
        bc1Mips.MipLevels == 3 && bc1Mips.MipChainBytes == 24);

    Xbox360ResourcePlanner.TextureEstimate rgbaMips = Xbox360ResourcePlanner.EstimateTexture(
        4, 4, Xbox360ResourcePlanner.TextureFormat.Rgba32);
    Check("Xbox 360 resource planner calculates uncompressed RGBA mip chain",
        rgbaMips.BaseLevelBytes == 64 && rgbaMips.MipChainBytes == 84);

    Check("Xbox 360 resource planner applies configurable allocation alignment",
        bc1Mips.AlignedAllocationBytes == 4096 &&
        Xbox360ResourcePlanner.EstimateTexture(4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1,
            mipLevels: 1, allocationAlignmentBytes: 16).AlignedAllocationBytes == 16);

    Xbox360ResourcePlanner.RenderTargetEstimate hdTarget =
        Xbox360ResourcePlanner.EstimateRenderTarget(1280, 720);
    Xbox360ResourcePlanner.RenderTargetEstimate fullHdTarget =
        Xbox360ResourcePlanner.EstimateRenderTarget(1920, 1080);
    Xbox360ResourcePlanner.RenderTargetEstimate multisampledTarget =
        Xbox360ResourcePlanner.EstimateRenderTarget(1280, 720, samples: 4);
    Check("Xbox 360 resource planner keeps 720p logical target under nominal eDRAM budget",
        !hdTarget.ExceedsEdramBudget && hdTarget.LogicalBytes == 7_372_800);
    Check("Xbox 360 resource planner flags 1080p color/depth target over nominal eDRAM budget",
        fullHdTarget.ExceedsEdramBudget && fullHdTarget.LogicalBytes == 16_588_800);
    Check("Xbox 360 resource planner accounts for multisample footprint",
        multisampledTarget.ExceedsEdramBudget &&
        multisampledTarget.LogicalBytes == hdTarget.LogicalBytes * 4);

    bool invalidTextureDimensionsRejected = false;
    try { Xbox360ResourcePlanner.EstimateTexture(0, 16, Xbox360ResourcePlanner.TextureFormat.Bc1); }
    catch (ArgumentOutOfRangeException) { invalidTextureDimensionsRejected = true; }
    Check("Xbox 360 resource planner rejects invalid texture dimensions",
        invalidTextureDimensionsRejected);

    bool invalidMipCountRejected = false;
    try { Xbox360ResourcePlanner.EstimateTexture(4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, mipLevels: 4); }
    catch (ArgumentOutOfRangeException) { invalidMipCountRejected = true; }
    Check("Xbox 360 resource planner rejects impossible mip counts",
        invalidMipCountRejected);

    Xbox360ResourcePlanner.TextureSetEstimate textureSet =
        Xbox360ResourcePlanner.EstimateTextureSet(
        [
            new Xbox360ResourcePlanner.TextureRequest(
                4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, MipLevels: 1),
            new Xbox360ResourcePlanner.TextureRequest(
                8, 4, Xbox360ResourcePlanner.TextureFormat.Bc3, MipLevels: 1)
        ],
        unifiedMemoryBudgetBytes: 40,
        allocationAlignmentBytes: 16);
    Check("Xbox 360 resource planner aggregates mixed texture sets with per-texture alignment",
        textureSet.Textures.Count == 2 &&
        textureSet.TotalLogicalBytes == 40 &&
        textureSet.TotalAlignedBytes == 48 &&
        textureSet.ExceedsUnifiedMemoryBudget &&
        Math.Abs(textureSet.BudgetUtilizationPercent - 120d) < 0.0001 &&
        textureSet.TotalAlignedBytes ==
            textureSet.Textures.Sum(texture => texture.AlignedAllocationBytes));

    using (var cancelledTexturePlan = new CancellationTokenSource())
    {
        cancelledTexturePlan.Cancel();
        bool texturePlanningCancelled = false;
        try
        {
            Xbox360ResourcePlanner.EstimateTextureSet(
                [new Xbox360ResourcePlanner.TextureRequest(4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1)],
                cancellationToken: cancelledTexturePlan.Token);
        }
        catch (OperationCanceledException) { texturePlanningCancelled = true; }
        Check("Xbox 360 texture-set planning honors cancellation", texturePlanningCancelled);
    }

    bool excessiveTextureSetRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateTextureSet(
            Enumerable.Repeat(
                new Xbox360ResourcePlanner.TextureRequest(1, 1, Xbox360ResourcePlanner.TextureFormat.Rgba32),
                Xbox360ResourcePlanner.MaximumTextureRequests + 1));
    }
    catch (InvalidDataException) { excessiveTextureSetRejected = true; }
    Check("Xbox 360 texture-set planning enforces a bounded request count",
        excessiveTextureSetRejected);

    Xbox360ResourcePlanner.TextureSetEstimate tinyBudget =
        Xbox360ResourcePlanner.EstimateTextureSet(
        [new Xbox360ResourcePlanner.TextureRequest(256, 256, Xbox360ResourcePlanner.TextureFormat.Rgba32)],
        unifiedMemoryBudgetBytes: 1024);
    Check("Xbox 360 resource planner flags aggregate texture budget overruns",
        tinyBudget.ExceedsUnifiedMemoryBudget && tinyBudget.BudgetUtilizationPercent > 100);

    Xbox360ResourcePlanner.GeometryBufferEstimate geometryBuffers =
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            vertexCount: 1000, vertexStrideBytes: 32, indexCount: 6000,
            indexElementBits: 16, unifiedMemoryBudgetBytes: 100_000,
            allocationAlignmentBytes: 256);
    Check("Xbox 360 resource planner estimates aligned vertex and index buffers",
        geometryBuffers.VertexBufferBytes == 32_000 &&
        geometryBuffers.IndexBufferBytes == 12_000 &&
        geometryBuffers.LogicalBytes == 44_000 &&
        geometryBuffers.AlignedAllocationBytes == 44_032 &&
        !geometryBuffers.ExceedsUnifiedMemoryBudget);
    Check("Xbox 360 resource planner recommends 16-bit indices at the 65,536-vertex boundary",
        Xbox360ResourcePlanner.RecommendIndexElementBits(65_536, 65_535) == 16);
    Check("Xbox 360 resource planner recommends 32-bit indices when a higher vertex is referenced",
        Xbox360ResourcePlanner.RecommendIndexElementBits(65_537, 65_536) == 32);
    bool invalidReferencedVertexRejected = false;
    try { Xbox360ResourcePlanner.RecommendIndexElementBits(100, 100); }
    catch (ArgumentOutOfRangeException) { invalidReferencedVertexRejected = true; }
    Check("Xbox 360 resource planner rejects out-of-range referenced vertex indices",
        invalidReferencedVertexRejected);
    bool invalidGeometryIndexWidthRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            65_537, 32, 100, 16);
    }
    catch (ArgumentException) { invalidGeometryIndexWidthRejected = true; }
    Check("Xbox 360 resource planner rejects 16-bit indices for more than 65,536 vertices when no maximum index is supplied",
        invalidGeometryIndexWidthRejected);
    Xbox360ResourcePlanner.GeometryBufferEstimate sparseAddressableGeometry =
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            vertexCount: 65_537, vertexStrideBytes: 32, indexCount: 100,
            indexElementBits: 16, maximumReferencedVertexIndex: 65_535);
    Check("Xbox 360 resource planner permits a 65,537-vertex buffer when 16-bit indices reference only the first 65,536 vertices",
        sparseAddressableGeometry.VertexCount == 65_537 &&
        sparseAddressableGeometry.IndexElementBits == 16);
    bool excessiveReferencedIndexRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            vertexCount: 65_537, vertexStrideBytes: 32, indexCount: 100,
            indexElementBits: 16, maximumReferencedVertexIndex: 65_536);
    }
    catch (ArgumentException) { excessiveReferencedIndexRejected = true; }
    Check("Xbox 360 resource planner rejects 16-bit buffers when the highest referenced index exceeds 65,535",
        excessiveReferencedIndexRejected);
    bool outOfRangeGeometryIndexRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            vertexCount: 100, vertexStrideBytes: 32, indexCount: 100,
            indexElementBits: 32, maximumReferencedVertexIndex: 100);
    }
    catch (ArgumentOutOfRangeException) { outOfRangeGeometryIndexRejected = true; }
    Check("Xbox 360 resource planner validates supplied maximum referenced vertex indices",
        outOfRangeGeometryIndexRejected);

    Xbox360ResourcePlanner.TextureSetEstimate typedTextures =
        Xbox360ResourcePlanner.EstimateTextureSet(
            [new Xbox360ResourcePlanner.TextureRequest(
                4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, MipLevels: 1)],
            allocationAlignmentBytes: 16);
    Xbox360ResourcePlanner.VolumeTextureSetEstimate typedVolumes =
        Xbox360ResourcePlanner.EstimateVolumeTextureSet(
            [new Xbox360ResourcePlanner.VolumeTextureRequest(
                4, 4, 4, Xbox360ResourcePlanner.TextureFormat.Bc1, MipLevels: 1)],
            allocationAlignmentBytes: 16);
    Xbox360ResourcePlanner.GeometryBufferEstimate typedGeometry =
        Xbox360ResourcePlanner.EstimateGeometryBuffers(
            vertexCount: 100, vertexStrideBytes: 32, indexCount: 300,
            indexElementBits: 16, allocationAlignmentBytes: 16);
    Xbox360ResourcePlanner.UnifiedMemoryEstimate typedCombined =
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures, typedVolumes, typedGeometry,
            otherReservedBytes: 100, unifiedMemoryBudgetBytes: 10_000);
    Check("Xbox 360 resource planner combines typed 2D, 3D and geometry estimates",
        typedCombined.TexturePayloadBytes == 40 &&
        typedCombined.GeometryAllocationBytes == 3808 &&
        typedCombined.OtherReservedBytes == 100 &&
        typedCombined.TotalPlannedBytes == 3948 &&
        !typedCombined.ExceedsBudget);

    Xbox360ResourcePlanner.UnifiedMemoryEstimate typedOverBudget =
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures, typedVolumes, typedGeometry,
            unifiedMemoryBudgetBytes: 100);
    Check("Xbox 360 resource planner detects over-budget typed combined resources",
        typedOverBudget.ExceedsBudget && typedOverBudget.TotalPlannedBytes == 3848);
    bool negativeTypedTextureTotalRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures with { TotalLogicalBytes = -1 },
            typedVolumes with { TotalLogicalBytes = 1 },
            typedGeometry);
    }
    catch (ArgumentException) { negativeTypedTextureTotalRejected = true; }
    Check("Xbox 360 resource planner rejects negative typed texture totals before aggregation",
        negativeTypedTextureTotalRejected);

    bool inconsistentTypedGeometryRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures, typedVolumes,
            typedGeometry with { AlignedAllocationBytes = typedGeometry.LogicalBytes - 1 });
    }
    catch (ArgumentException) { inconsistentTypedGeometryRejected = true; }
    Check("Xbox 360 resource planner rejects typed geometry allocations smaller than logical payloads",
        inconsistentTypedGeometryRejected);

    bool tamperedTypedTextureEntryRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures with
            {
                Textures = [typedTextures.Textures[0] with { MipChainBytes = 1 }]
            },
            typedVolumes, typedGeometry);
    }
    catch (ArgumentException) { tamperedTypedTextureEntryRejected = true; }
    Check("Xbox 360 resource planner validates individual typed texture entries, not only aggregate totals",
        tamperedTypedTextureEntryRejected);

    bool mismatchedTypedTextureAggregateRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures with { TotalAlignedBytes = typedTextures.TotalAlignedBytes + 16 },
            typedVolumes, typedGeometry);
    }
    catch (ArgumentException) { mismatchedTypedTextureAggregateRejected = true; }
    Check("Xbox 360 resource planner rejects typed texture aggregates that do not equal their entries",
        mismatchedTypedTextureAggregateRejected);

    bool tamperedTypedVolumeEntryRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures,
            typedVolumes with
            {
                Textures = [typedVolumes.Textures[0] with { BaseLevelBytes = 1 }]
            },
            typedGeometry);
    }
    catch (ArgumentException) { tamperedTypedVolumeEntryRejected = true; }
    Check("Xbox 360 resource planner validates individual typed volume-texture entries",
        tamperedTypedVolumeEntryRejected);

    bool tamperedTypedGeometryBytesRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures, typedVolumes,
            typedGeometry with { VertexBufferBytes = typedGeometry.VertexBufferBytes + 1 });
    }
    catch (ArgumentException) { tamperedTypedGeometryBytesRejected = true; }
    Check("Xbox 360 resource planner recomputes typed geometry byte totals before aggregation",
        tamperedTypedGeometryBytesRejected);

    bool typedBudgetStatusMismatchRejected = false;
    try
    {
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            typedTextures with { ExceedsUnifiedMemoryBudget = true },
            typedVolumes, typedGeometry);
    }
    catch (ArgumentException) { typedBudgetStatusMismatchRejected = true; }
    Check("Xbox 360 resource planner rejects typed texture budget flags inconsistent with the estimate",
        typedBudgetStatusMismatchRejected);


    Xbox360ResourcePlanner.UnifiedMemoryEstimate combinedMemory =
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            texturePayloadBytes: 120_000_000,
            geometryAllocationBytes: 80_000_000,
            otherReservedBytes: 16_000_000,
            unifiedMemoryBudgetBytes: 256_000_000);
    Check("Xbox 360 resource planner combines texture, geometry and explicit reserve estimates",
        combinedMemory.TotalPlannedBytes == 216_000_000 &&
        combinedMemory.BudgetBytes == 256_000_000 &&
        !combinedMemory.ExceedsBudget &&
        Math.Abs(combinedMemory.BudgetUtilizationPercent - 84.375) < 0.0001);

    Xbox360ResourcePlanner.UnifiedMemoryEstimate combinedOverBudget =
        Xbox360ResourcePlanner.EstimateUnifiedMemory(
            texturePayloadBytes: 200_000_000,
            geometryAllocationBytes: 100_000_000,
            unifiedMemoryBudgetBytes: 256_000_000);
    Check("Xbox 360 resource planner flags combined texture and geometry budget overruns",
        combinedOverBudget.ExceedsBudget && combinedOverBudget.TotalPlannedBytes == 300_000_000);

    bool negativeCombinedMemoryRejected = false;
    try { Xbox360ResourcePlanner.EstimateUnifiedMemory(-1, 0); }
    catch (ArgumentOutOfRangeException) { negativeCombinedMemoryRejected = true; }
    Check("Xbox 360 resource planner rejects negative combined-memory inputs",
        negativeCombinedMemoryRejected);

    bool combinedMemoryOverflowRejected = false;
    try { Xbox360ResourcePlanner.EstimateUnifiedMemory(long.MaxValue, 1); }
    catch (OverflowException) { combinedMemoryOverflowRejected = true; }
    Check("Xbox 360 resource planner rejects combined-memory arithmetic overflow",
        combinedMemoryOverflowRejected);

    byte[] bc1BasePayload = Enumerable.Range(0, 8).Select(value => (byte)value).ToArray();
    byte[] bc1MipPayload = Enumerable.Range(8, 8).Select(value => (byte)value).ToArray();
    byte[] bc1Dds = Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc1,
        new ReadOnlyMemory<byte>[] { bc1BasePayload, bc1MipPayload });
    Check("Xbox 360 output writer emits a valid legacy BC1 DDS mip header and payload",
        bc1Dds.Length == 144 &&
        bc1Dds.AsSpan(0, 4).SequenceEqual("DDS "u8) &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(4, 4)) == 124 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(8, 4)) == 0x000A1007 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(12, 4)) == 4 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(16, 4)) == 4 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(20, 4)) == 8 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc1Dds.AsSpan(28, 4)) == 2 &&
        bc1Dds.AsSpan(84, 4).SequenceEqual("DXT1"u8) &&
        bc1Dds.AsSpan(128, 8).SequenceEqual(bc1BasePayload) &&
        bc1Dds.AsSpan(136, 8).SequenceEqual(bc1MipPayload));

    byte[] bc4Dds = Xbox360DdsWriter.Build(5, 3, Xbox360DdsFormat.Bc4,
        new ReadOnlyMemory<byte>[] { new byte[16], new byte[8] });
    Check("Xbox 360 output writer emits a DX10 BC4 header and exact odd-dimension mip payloads",
        bc4Dds.Length == 172 &&
        bc4Dds.AsSpan(84, 4).SequenceEqual("DX10"u8) &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc4Dds.AsSpan(128, 4)) == 80 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc4Dds.AsSpan(132, 4)) == 3 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc4Dds.AsSpan(140, 4)) == 1);

    byte[] bc5Dds = Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc5,
        new ReadOnlyMemory<byte>[] { new byte[16] });
    Check("Xbox 360 output writer emits DX10 BC5 UNORM metadata",
        bc5Dds.Length == 164 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bc5Dds.AsSpan(128, 4)) == 83);

    bool truncatedDdsPayloadRejected = false;
    try
    {
        Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc1,
            new ReadOnlyMemory<byte>[] { new byte[7] });
    }
    catch (InvalidDataException) { truncatedDdsPayloadRejected = true; }
    Check("Xbox 360 output writer rejects truncated compressed mip payloads",
        truncatedDdsPayloadRejected);

    bool excessiveDdsMipCountRejected = false;
    try
    {
        Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc1,
            new ReadOnlyMemory<byte>[] { new byte[8], new byte[8], new byte[8], new byte[8] });
    }
    catch (InvalidDataException) { excessiveDdsMipCountRejected = true; }
    Check("Xbox 360 output writer rejects mip counts beyond the source dimensions",
        excessiveDdsMipCountRejected);

    string ddsOutputDirectory = Path.Combine(temp, "XboxDdsOutput");
    Directory.CreateDirectory(ddsOutputDirectory);
    string ddsOutputPath = Path.Combine(ddsOutputDirectory, "linearized-texture.dds");
    Xbox360DdsWriter.WriteNew(ddsOutputPath, 4, 4, Xbox360DdsFormat.Bc1,
        new ReadOnlyMemory<byte>[] { bc1BasePayload });
    bool ddsOverwriteRejected = false;
    try
    {
        Xbox360DdsWriter.WriteNew(ddsOutputPath, 4, 4, Xbox360DdsFormat.Bc1,
            new ReadOnlyMemory<byte>[] { bc1BasePayload });
    }
    catch (IOException) { ddsOverwriteRejected = true; }
    Check("Xbox 360 DDS streaming writer matches in-memory output and refuses overwrite",
        ddsOverwriteRejected && File.ReadAllBytes(ddsOutputPath).AsSpan().SequenceEqual(
            Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc1,
                new ReadOnlyMemory<byte>[] { bc1BasePayload })));

    using (var cancelledDdsWrite = new CancellationTokenSource())
    {
        cancelledDdsWrite.Cancel();
        bool ddsCancellationObserved = false;
        try
        {
            Xbox360DdsWriter.Build(4, 4, Xbox360DdsFormat.Bc1,
                new ReadOnlyMemory<byte>[] { bc1BasePayload }, cancelledDdsWrite.Token);
        }
        catch (OperationCanceledException) { ddsCancellationObserved = true; }
        Check("Xbox 360 DDS writer honors cancellation before processing",
            ddsCancellationObserved);
    }

    string xenosExportDirectory = Path.Combine(temp, "XenosTextureExport");
    Directory.CreateDirectory(xenosExportDirectory);
    string xenosExportPath = Path.Combine(xenosExportDirectory, "untiled-bc1.dds");
    Xbox360TextureExportService.Export2DToDds(
        xenosExportPath, 4, 4, Xbox360DdsFormat.Bc1,
        new Xbox360TextureMip2D[]
        {
            new(new byte[8], 1, 1, 32, 8),
            new(new byte[8], 1, 1, 32, 8)
        });
    var xenosExportPreview = await converter.ConvertBatchAsync(
        [xenosExportPath], Path.Combine(temp, "XenosExportPreview"), xenosExportDirectory, "PNG");
    Check("Xenos 2D untile-to-DDS export produces a DDS that the raster decoder can read",
        xenosExportPreview.Count == 1 && xenosExportPreview[0].Success &&
        xenosExportPreview[0].Width == 4 && xenosExportPreview[0].Height == 4 &&
        File.Exists(xenosExportPath));

    bool xenosExportRejectsWrongBlockDimensions = false;
    string rejectedXenosExportPath = Path.Combine(xenosExportDirectory, "wrong-dimensions.dds");
    try
    {
        Xbox360TextureExportService.Export2DToDds(
            rejectedXenosExportPath, 8, 4, Xbox360DdsFormat.Bc1,
            new Xbox360TextureMip2D[] { new(new byte[8], 1, 1, 32, 8) });
    }
    catch (InvalidDataException) { xenosExportRejectsWrongBlockDimensions = true; }
    Check("Xenos 2D export rejects mip metadata that disagrees with pixel dimensions",
        xenosExportRejectsWrongBlockDimensions && !File.Exists(rejectedXenosExportPath));

    bool xenosExportRejectsExcessMipCount = false;
    string excessMipExportPath = Path.Combine(xenosExportDirectory, "excess-mips.dds");
    try
    {
        Xbox360TextureExportService.Export2DToDds(
            excessMipExportPath, 1, 1, Xbox360DdsFormat.Bc1,
            new Xbox360TextureMip2D[]
            {
                new(new byte[8], 1, 1, 32, 8),
                new(new byte[8], 1, 1, 32, 8)
            });
    }
    catch (InvalidDataException) { xenosExportRejectsExcessMipCount = true; }
    Check("Xenos 2D export rejects repeated levels beyond the legal dimension-derived mip chain",
        xenosExportRejectsExcessMipCount && !File.Exists(excessMipExportPath));

    bool xenosExportRejectsWrongBlockSize = false;
    try
    {
        Xbox360TextureExportService.Export2DToDds(
            Path.Combine(xenosExportDirectory, "wrong-block-size.dds"),
            4, 4, Xbox360DdsFormat.Bc1,
            new Xbox360TextureMip2D[] { new(new byte[16], 1, 1, 32, 16) });
    }
    catch (InvalidDataException) { xenosExportRejectsWrongBlockSize = true; }
    Check("Xenos 2D export rejects block sizes inconsistent with the selected DDS format",
        xenosExportRejectsWrongBlockSize);

    string occupiedDdsPath = Path.Combine(xenosExportDirectory, "already-exists.dds");
    byte[] occupiedDdsBytes = "keep-existing-dds"u8.ToArray();
    File.WriteAllBytes(occupiedDdsPath, occupiedDdsBytes);
    bool xenosExportPreflightsExistingDestination = false;
    try
    {
        Xbox360TextureExportService.Export2DToDds(
            occupiedDdsPath, 4, 4, Xbox360DdsFormat.Bc1,
            new Xbox360TextureMip2D[] { new(new byte[8], 2, 1, 32, 8) });
    }
    catch (IOException) { xenosExportPreflightsExistingDestination = true; }
    Check("Xenos export rejects occupied output before validating or allocating mip payloads",
        xenosExportPreflightsExistingDestination &&
        File.ReadAllBytes(occupiedDdsPath).AsSpan().SequenceEqual(occupiedDdsBytes));

    string occupiedDdsDirectory = Path.Combine(xenosExportDirectory, "existing-directory.dds");
    Directory.CreateDirectory(occupiedDdsDirectory);
    bool ddsDirectoryDestinationPreflighted = false;
    try
    {
        Xbox360DdsWriter.WriteNew(
            occupiedDdsDirectory, 4, 4, Xbox360DdsFormat.Bc1,
            new ReadOnlyMemory<byte>[] { new byte[7] });
    }
    catch (IOException) { ddsDirectoryDestinationPreflighted = true; }
    Check("Xbox 360 DDS writer preflights an existing directory before validating mip payloads",
        ddsDirectoryDestinationPreflighted && Directory.Exists(occupiedDdsDirectory));

    string cancelledDdsOutputPath = Path.Combine(xenosExportDirectory, "cancelled-write.dds");
    using (var cancelledDdsFileWrite = new CancellationTokenSource())
    {
        cancelledDdsFileWrite.Cancel();
        bool cancelledDdsFileWriteObserved = false;
        try
        {
            Xbox360DdsWriter.WriteNew(
                cancelledDdsOutputPath, 4, 4, Xbox360DdsFormat.Bc1,
                new ReadOnlyMemory<byte>[] { bc1BasePayload }, cancelledDdsFileWrite.Token);
        }
        catch (OperationCanceledException) { cancelledDdsFileWriteObserved = true; }
        Check("Xbox 360 DDS file writer honors cancellation without leaving output",
            cancelledDdsFileWriteObserved && !File.Exists(cancelledDdsOutputPath));
    }

    string cancelledXenosExportPath = Path.Combine(xenosExportDirectory, "cancelled-export.dds");
    using (var cancelledXenosExport = new CancellationTokenSource())
    {
        cancelledXenosExport.Cancel();
        bool cancelledXenosExportObserved = false;
        try
        {
            Xbox360TextureExportService.Export2DToDds(
                cancelledXenosExportPath, 4, 4, Xbox360DdsFormat.Bc1,
                new Xbox360TextureMip2D[] { new(new byte[8], 1, 1, 32, 8) },
                cancelledXenosExport.Token);
        }
        catch (OperationCanceledException) { cancelledXenosExportObserved = true; }
        Check("Xenos 2D export honors cancellation before creating output",
            cancelledXenosExportObserved && !File.Exists(cancelledXenosExportPath));
    }

    string semanticReportRoot = Path.Combine(temp, "SemanticReportFixture");
    Directory.CreateDirectory(semanticReportRoot);
    var semanticReportResult = new PreparedPackageSemanticValidationResult(
        ObjFilesChecked: 2,
        MaterialLibrariesChecked: 1,
        ReferencesChecked: 4,
        Issues: Array.Empty<string>());
    string semanticReportPath = new PreparedPackageSemanticValidationReportExporter().Write(
        semanticReportRoot, semanticReportResult);
    string semanticReportJson = File.ReadAllText(semanticReportPath);
    using (JsonDocument semanticReportDocument = JsonDocument.Parse(semanticReportJson))
    {
        JsonElement semanticReport = semanticReportDocument.RootElement;
        Check("Prepared-package semantic report exports stable schema and validation counts",
            semanticReport.GetProperty("schemaVersion").GetInt32() == 1 &&
            semanticReport.GetProperty("isValid").GetBoolean() &&
            semanticReport.GetProperty("objFilesChecked").GetInt32() == 2 &&
            semanticReport.GetProperty("materialLibrariesChecked").GetInt32() == 1 &&
            semanticReport.GetProperty("referencesChecked").GetInt32() == 4 &&
            semanticReport.GetProperty("issues").GetArrayLength() == 0);
        Check("Prepared-package semantic report omits absolute filesystem paths",
            !semanticReportJson.Contains(Path.GetFullPath(semanticReportRoot), StringComparison.OrdinalIgnoreCase));
    }

    bool semanticReportOverwriteRejected = false;
    try
    {
        new PreparedPackageSemanticValidationReportExporter().Write(
            semanticReportRoot, semanticReportResult);
    }
    catch (IOException) { semanticReportOverwriteRejected = true; }
    Check("Prepared-package semantic report refuses to overwrite an existing report",
        semanticReportOverwriteRejected);

    string cancelledSemanticReportRoot = Path.Combine(temp, "CancelledSemanticReportFixture");
    Directory.CreateDirectory(cancelledSemanticReportRoot);
    using (var cancelledSemanticReport = new CancellationTokenSource())
    {
        cancelledSemanticReport.Cancel();
        bool semanticReportCancellationHonored = false;
        try
        {
            new PreparedPackageSemanticValidationReportExporter().Write(
                cancelledSemanticReportRoot, semanticReportResult, cancelledSemanticReport.Token);
        }
        catch (OperationCanceledException) { semanticReportCancellationHonored = true; }
        Check("Prepared-package semantic report honors cancellation before writing",
            semanticReportCancellationHonored &&
            !File.Exists(Path.Combine(cancelledSemanticReportRoot,
                PreparedPackageSemanticValidationReportExporter.ReportFileName)));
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



