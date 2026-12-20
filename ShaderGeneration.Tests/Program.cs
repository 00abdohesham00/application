using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortingStudio.Services;

void WritePsmbFixture(string path, ushort version)
{
    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    using var writer = new BinaryWriter(stream);
    writer.Write("PSMB"u8.ToArray());
    writer.Write(version);
    writer.Write((ushort)0);
    writer.Write(1);
    writer.Write("Brick");
    writer.Write(3);
    writer.Write(3);
    writer.Write((byte)2);
    writer.Write((byte)0);
    writer.Write((ushort)0);
    (float X, float Y, float Z, float U, float V)[] vertices =
    [
        (0, 0, 0, 0, 0), (1, 0, 0, 1, 0), (0, 1, 0, 0, 1)
    ];
    foreach (var vertex in vertices)
    {
        writer.Write(vertex.X); writer.Write(vertex.Y); writer.Write(vertex.Z);
        writer.Write(0f); writer.Write(0f); writer.Write(1f);
        writer.Write(vertex.U); writer.Write(vertex.V);
        if (version >= 2)
        {
            writer.Write(1f); writer.Write(0f); writer.Write(0f); writer.Write(1f);
        }
    }
    writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)2);
}


// "generate <input.mtl> <new-output-dir> [asset-root]" runs the converter; no arguments runs the tests.
if (args.Length >= 3 && args[0] == "generate")
{
    var converted = new MtlMaterialConversionService().Inspect(args[1], args.Length > 3 ? args[3] : null);
    var result = new Xbox360MaterialShaderGenerator().Generate(converted.MaterialDescriptions ?? []);
    Xbox360MaterialShaderGenerator.WritePackage(result, args[2]);
    Console.WriteLine($"{result.Materials.Count} materials, {result.Shaders.Count} shaders -> {args[2]}");
    return 0;
}

int failed = 0, passed = 0;
void Check(string name, bool ok) { if (ok) passed++; else failed++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); }
bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }

var generator = new Xbox360MaterialShaderGenerator();
ConvertedMaterialDescription Material(string name, double opacity = 1, int? illum = null, double[]? kd = null,
    double[]? ks = null, params MaterialTextureReference[] maps) =>
    new(name, null, kd, ks, null, opacity, 32, 1, null, 60, null, null, illum, maps, []);
MaterialTextureReference Map(string property, string path = "a.dds", bool exists = true, params (string, string)[] options) =>
    new(property, path, exists, null, options.ToDictionary(o => o.Item1, o => o.Item2));
Xbox360MaterialBinding One(ConvertedMaterialDescription m, Xbox360ShaderGenerationOptions? o = null) =>
    generator.Generate([m], o).Materials[0];
float[] Constant(Xbox360MaterialBinding b, int register) => b.PixelConstants.Single(c => c.Register == register).Value;

var bump = One(Material("b", maps: Map("bump")));
Check("Height-convention bump maps are not sampled as normals", !bump.RequiresTangents && bump.Samplers.Count == 0);
Check("Bump reinterpretation is opt-in", One(Material("b", maps: Map("map_Bump")), new(TreatBumpAsNormalMap: true)).RequiresTangents);
Check("norm wins over a reinterpreted bump map",
    One(Material("n", maps: [Map("norm", "n.dds"), Map("bump", "h.dds")]), new(TreatBumpAsNormalMap: true)).Samplers.Single().RelativePath == "n.dds");
Check("Missing textures are never bound", One(Material("m", maps: Map("map_Kd", exists: false))).Samplers.Count == 0);
var cutout = One(Material("c", maps: [Map("map_Kd"), Map("map_d")]));
Check("Opaque map_d uses alpha test", cutout.AlphaMode == Xbox360AlphaMode.AlphaTest && cutout.DepthWrite);
Check("Opacity shared with diffuse reads alpha", Constant(cutout, 4)[3] == 1);
var faded = One(Material("f", opacity: 0.25, maps: Map("map_d")));
Check("Faded map_d material blends rather than clipping away", faded.AlphaMode == Xbox360AlphaMode.AlphaBlend && !faded.DepthWrite);
var tiled = Material("t", maps: Map("map_Kd", options: [("-s", "2 4"), ("-o", "0.25 0.5"), ("-clamp", "on")]));
Check("Scale, offset and clamp are applied", Constant(One(tiled), 8).SequenceEqual(new float[] { 2, 4, 0.25f, 0.5f }) && One(tiled).Samplers[0].AddressMode == "Clamp");
Check("Flipped-V offset is re-expressed", Constant(One(tiled, new(TextureVWasFlipped: true)), 8)[3] == -3.5f);
Check("Black Ks disables specular", !One(Material("s", ks: [0, 0, 0])).PixelShader.Equals(One(Material("s", ks: [1, 1, 1])).PixelShader));
var unlit = One(Material("u", illum: 0, ks: [1, 1, 1], maps: [Map("norm"), Map("map_Ks")]));
Check("Unlit materials bind no lighting maps", unlit.Samplers.Count == 0 && !unlit.RequiresTangents);
var basicVertexShader = generator.Generate([Material("basic-transform")]).Shaders["vs_basic.hlsl"];
var tangentVertexShader = generator.Generate([
    Material("tangent-transform", maps: Map("norm"))
]).Shaders["vs_tangent.hlsl"];
Check("Generated vertex shaders use inverse-transpose normals for non-uniform world transforms",
    basicVertexShader.Contains("WorldInverseTranspose : register(c8)", StringComparison.Ordinal) &&
    basicVertexShader.Contains("mul(input.normal, (float3x3)WorldInverseTranspose)", StringComparison.Ordinal) &&
    !basicVertexShader.Contains("mul(input.normal, (float3x3)World)", StringComparison.Ordinal));
Check("Tangent shader corrects handedness for mirrored world transforms",
    tangentVertexShader.Contains("WorldTangentParams : register(c12)", StringComparison.Ordinal) &&
    tangentVertexShader.Contains("input.tangent.w * WorldTangentParams.x", StringComparison.Ordinal));
var hostile = generator.Generate([Material("\"; #include <evil>\n", maps: Map("map_Kd", "x\"*/ evil.dds"))]);
Check("Untrusted names and paths never reach HLSL", hostile.Shaders.Values.All(v => !v.Contains("evil")));
Check("Identical feature sets share shaders", generator.Generate([Material("a"), Material("b")]).Shaders.Count == 2);
Check("Non-finite values are rejected", Throws<InvalidDataException>(() => One(Material("x", kd: [double.NaN, 0, 0]))));
Check("Malformed map option is rejected", Throws<InvalidDataException>(() => One(Material("x", maps: Map("map_Kd", options: ("-s", "Infinity"))))));
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    Check("Cancellation is honored", Throws<OperationCanceledException>(() => generator.Generate([], null, cancelled.Token)));
}

// Every combination of source features, so every reachable permutation gets generated.
var matrix = new List<ConvertedMaterialDescription>();
string[] properties = ["map_Kd", "norm", "map_Ks", "map_Ke", "map_d"];
for (int bits = 0; bits < 32; bits++)
    foreach (int? illum in new int?[] { 0, 1, 2 })
        foreach (double opacity in new[] { 1.0, 0.5 })
            matrix.Add(Material($"p{bits}-{illum}-{opacity}", opacity, illum, null, [1, 1, 1],
                properties.Where((_, i) => (bits & (1 << i)) != 0).Select(p => Map(p)).ToArray()));
var all = generator.Generate(matrix);

string root = Path.Combine(Path.GetTempPath(), "shader-tests-" + Guid.NewGuid().ToString("N"));
try
{
    string output = Path.Combine(root, "package");
    Xbox360MaterialShaderGenerator.WritePackage(all, output);
    Check("Package contains every shader and the bindings", Directory.GetFiles(output).Length == all.Shaders.Count + 1);
    Check("Existing output is never overwritten", Throws<IOException>(() => Xbox360MaterialShaderGenerator.WritePackage(all, output)));

    string traversalOutput = Path.Combine(root, "unsafe-shader-package");
    var traversalPackage = new Xbox360ShaderPackage(
        new Dictionary<string, string> { [".."] = "outside" }, all.Materials, all.Limitations);
    Check("Shader package writer rejects traversal-like shader filenames before publication",
        Throws<InvalidDataException>(() => Xbox360MaterialShaderGenerator.WritePackage(traversalPackage, traversalOutput)) &&
        !Directory.Exists(traversalOutput) && !File.Exists(Path.Combine(root, "outside")));

    string unsafeBindingOutput = Path.Combine(root, "unsafe-binding-package");
    var unsafeBinding = all.Materials[0] with
    {
        Samplers = [new Xbox360SamplerBinding(0, "map_Kd", "../outside.dds", "Wrap", "Color")]
    };
    var unsafeBindingPackage = all with { Materials = [unsafeBinding] };
    Check("Shader package writer rejects parent-traversal texture bindings",
        Throws<InvalidDataException>(() => Xbox360MaterialShaderGenerator.WritePackage(unsafeBindingPackage, unsafeBindingOutput)) &&
        !Directory.Exists(unsafeBindingOutput));

    string duplicateNameOutput = Path.Combine(root, "duplicate-name-package");
    var duplicateNamePackage = new Xbox360ShaderPackage(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ps_0a.hlsl"] = "float4 main() : COLOR0 { return 1; }",
            ["ps_0A.hlsl"] = "float4 main() : COLOR0 { return 1; }"
        }, all.Materials, all.Limitations);
    Check("Shader package writer rejects case-insensitive filename collisions",
        Throws<InvalidDataException>(() => Xbox360MaterialShaderGenerator.WritePackage(duplicateNamePackage, duplicateNameOutput)) &&
        !Directory.Exists(duplicateNameOutput));

    string missingShaderOutput = Path.Combine(root, "missing-shader-package");
    var missingShaderMaterial = all.Materials[0] with { PixelShader = "ps_missing.hlsl" };
    var missingShaderPackage = all with { Materials = [missingShaderMaterial] };
    Check("Shader package writer rejects bindings to absent shader source files",
        Throws<InvalidDataException>(() => Xbox360MaterialShaderGenerator.WritePackage(missingShaderPackage, missingShaderOutput)) &&
        !Directory.Exists(missingShaderOutput));

    File.WriteAllText(Path.Combine(root, "d.dds"), "fixture");
    File.WriteAllText(Path.Combine(root, "m.mtl"), "newmtl Brick\nKd 1 1 1\nmap_Kd -s 2 2 1 d.dds\n");
    var parsed = new MtlMaterialConversionService().Inspect(Path.Combine(root, "m.mtl"));
    var brick = One(parsed.MaterialDescriptions![0]);
    Check("Real MTL parser output flows into bindings", brick.Samplers.Count == 1 && Constant(brick, 8)[0] == 2);


    File.WriteAllText(Path.Combine(root, "normal.dds"), "fixture");
    File.WriteAllText(Path.Combine(root, "normal.mtl"),
        "newmtl Brick\nKd 1 1 1\nnorm normal.dds\nnewmtl Trim\nKd 1 1 1\nnorm normal.dds\n");
    string psmbV2 = Path.Combine(root, "tangent-v2.psmb");
    WritePsmbFixture(psmbV2, 2);
    var integrated = new Xbox360MaterialAssetPipeline().GenerateAndWrite(
        Path.Combine(root, "normal.mtl"), psmbV2, Path.Combine(root, "integrated-package"), root);
    Check("MTL + PSMB v2 pipeline accepts validated tangent frames",
        integrated.PsmbVersion == 2 && integrated.NormalMappedSubmeshes == 1 &&
        File.Exists(integrated.ManifestPath) &&
        File.Exists(Path.Combine(integrated.OutputDirectory, "material-bindings.json")) &&
        File.Exists(Path.Combine(integrated.OutputDirectory, "textures", "texture_0000.dds")) &&
        File.ReadAllText(integrated.ManifestPath).Contains("textures/texture_0000.dds") &&
        File.ReadAllText(Path.Combine(integrated.OutputDirectory, "material-bindings.json"))
            .Split("textures/texture_0000.dds", StringSplitOptions.None).Length - 1 == 2 &&
        integrated.Materials == 2 && integrated.BundledTextures == 1 &&
        integrated.BundledTextureBytes == new FileInfo(Path.Combine(root, "normal.dds")).Length);
    Check("Pipeline surfaces per-material shader review items",
        integrated.Warnings.Any(w => w.Contains("Material 'Brick'", StringComparison.Ordinal) &&
            w.Contains("TANGENT0", StringComparison.Ordinal)));
    using var pipelineManifestDocument = JsonDocument.Parse(File.ReadAllText(integrated.ManifestPath));
    Check("Texture manifest explicitly identifies its integrity hash algorithm",
        pipelineManifestDocument.RootElement.GetProperty("TextureIntegrityAlgorithm").GetString() == "SHA-256");
    JsonElement sourceAssets = pipelineManifestDocument.RootElement.GetProperty("SourceAssets");
    JsonElement mtlSource = sourceAssets.GetProperty("Mtl");
    JsonElement psmbSource = sourceAssets.GetProperty("Psmb");
    string expectedMtlHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "normal.mtl"))));
    string expectedPsmbHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(psmbV2)));
    Check("Source MTL and PSMB integrity hashes match exact input files",
        pipelineManifestDocument.RootElement.GetProperty("SourceIntegrityAlgorithm").GetString() == "SHA-256" &&
        mtlSource.GetProperty("Sha256").GetString() == expectedMtlHash &&
        psmbSource.GetProperty("Sha256").GetString() == expectedPsmbHash &&
        mtlSource.GetProperty("Bytes").GetInt64() == new FileInfo(Path.Combine(root, "normal.mtl")).Length &&
        psmbSource.GetProperty("Bytes").GetInt64() == new FileInfo(psmbV2).Length);
    JsonElement textureFileRecord = pipelineManifestDocument.RootElement
        .GetProperty("TextureFiles")[0];
    string bundledTexturePath = Path.Combine(integrated.OutputDirectory, "textures", "texture_0000.dds");
    string expectedTextureHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(bundledTexturePath)));
    Check("Bundled texture manifest records package path, byte length and matching SHA-256",
        textureFileRecord.GetProperty("PackagePath").GetString() == "textures/texture_0000.dds" &&
        textureFileRecord.GetProperty("Bytes").GetInt64() == new FileInfo(bundledTexturePath).Length &&
        textureFileRecord.GetProperty("Sha256").GetString() == expectedTextureHash);

    var materialSourceVerifier = new Xbox360MaterialShaderSourceVerifier();
    Xbox360MaterialShaderSourceVerificationReport sourceShaderVerification =
        materialSourceVerifier.Verify(
            integrated.OutputDirectory, Path.Combine(root, "normal.mtl"), root);
    Check("Material shader verifier regenerates exact HLSL and bindings from the source MTL",
        sourceShaderVerification.IsValid &&
        sourceShaderVerification.MaterialsVerified == integrated.Materials &&
        sourceShaderVerification.ShaderFilesVerified == integrated.ShaderFiles &&
        sourceShaderVerification.TexturesVerified == integrated.BundledTextures &&
        sourceShaderVerification.TextureBytesVerified == integrated.BundledTextureBytes);

    string sourceShaderPath = Directory.GetFiles(
        integrated.OutputDirectory, "*.hlsl", SearchOption.TopDirectoryOnly).First();
    string originalShaderSource = File.ReadAllText(sourceShaderPath);
    File.AppendAllText(sourceShaderPath, "\n// deliberate source mismatch\n");
    Xbox360MaterialAssetPackageVerificationResult integrityOnlyShaderPackage =
        Xbox360MaterialAssetPackageVerifier.Verify(integrated.OutputDirectory);
    Xbox360MaterialShaderSourceVerificationReport changedShaderVerification =
        materialSourceVerifier.Verify(
            integrated.OutputDirectory, Path.Combine(root, "normal.mtl"), root);
    Check("Source-aware material shader verification rejects changed HLSL that passes package structure checks",
        integrityOnlyShaderPackage.ShaderFilesVerified == integrated.ShaderFiles &&
        !changedShaderVerification.IsValid);
    File.WriteAllText(sourceShaderPath, originalShaderSource);
    Check("Restored material shader package passes source regeneration verification",
        materialSourceVerifier.Verify(
            integrated.OutputDirectory, Path.Combine(root, "normal.mtl"), root).IsValid);

    byte[] originalBundledTexture = File.ReadAllBytes(bundledTexturePath);
    byte[] originalAssetPipelineManifest = File.ReadAllBytes(integrated.ManifestPath);
    byte[] tamperedBundledTexture = originalBundledTexture.ToArray();
    tamperedBundledTexture[0] ^= 0x5A;
    File.WriteAllBytes(bundledTexturePath, tamperedBundledTexture);
    JsonNode assetPipelineManifestNode = JsonNode.Parse(
        File.ReadAllText(integrated.ManifestPath))!;
    assetPipelineManifestNode["TextureFiles"]![0]!["Sha256"] =
        Convert.ToHexString(SHA256.HashData(tamperedBundledTexture));
    File.WriteAllText(integrated.ManifestPath, assetPipelineManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    Xbox360MaterialAssetPackageVerificationResult rehashedTexturePackage =
        Xbox360MaterialAssetPackageVerifier.Verify(integrated.OutputDirectory);
    Xbox360MaterialShaderSourceVerificationReport changedTextureVerification =
        materialSourceVerifier.Verify(
            integrated.OutputDirectory, Path.Combine(root, "normal.mtl"), root);
    Check("Source-aware material verification rejects a changed bundled texture after its manifest hash is recalculated",
        rehashedTexturePackage.TexturesVerified == integrated.BundledTextures &&
        !changedTextureVerification.IsValid);
    File.WriteAllBytes(bundledTexturePath, originalBundledTexture);
    File.WriteAllBytes(integrated.ManifestPath, originalAssetPipelineManifest);
    Check("Restored material textures and manifest pass source-aware verification",
        materialSourceVerifier.Verify(
            integrated.OutputDirectory, Path.Combine(root, "normal.mtl"), root).IsValid);
    string cancelledOutput = Path.Combine(root, "cancelled-package");
    using (var pipelineCancellation = new CancellationTokenSource())
    {
        pipelineCancellation.Cancel();
        Check("Cancelled material asset pipeline stops before publishing package output",
            Throws<OperationCanceledException>(() => new Xbox360MaterialAssetPipeline().GenerateAndWrite(
                Path.Combine(root, "normal.mtl"), psmbV2, cancelledOutput, root,
                null, pipelineCancellation.Token)) &&
            !Directory.Exists(cancelledOutput) && !File.Exists(cancelledOutput));
    }

    string psmbV1 = Path.Combine(root, "no-tangent-v1.psmb");
    WritePsmbFixture(psmbV1, 1);
    Check("Normal-mapped PSMB v1 is rejected before package output",
        Throws<InvalidDataException>(() => new Xbox360MaterialAssetPipeline().GenerateAndWrite(
            Path.Combine(root, "normal.mtl"), psmbV1, Path.Combine(root, "rejected-package"), root)) &&
        !Directory.Exists(Path.Combine(root, "rejected-package")));

    File.WriteAllText(Path.Combine(root, "unmatched.mtl"), "newmtl DifferentMaterial\nKd 1 1 1\n");
    string unmatchedOutput = Path.Combine(root, "unmatched-package");
    Check("Pipeline rejects zero material matches before writing output",
        Throws<InvalidDataException>(() => new Xbox360MaterialAssetPipeline().GenerateAndWrite(
            Path.Combine(root, "unmatched.mtl"), psmbV2, unmatchedOutput, root)) &&
        !Directory.Exists(unmatchedOutput));

    string? compiler = Environment.GetEnvironmentVariable("PORTINGSTUDIO_VKD3D_COMPILER");
    if (string.IsNullOrWhiteSpace(compiler))
        Console.WriteLine("SKIP  HLSL compilation (set PORTINGSTUDIO_VKD3D_COMPILER to vkd3d-compiler)");
    else
    {
        var errors = new List<string>();
        foreach (string name in all.Shaders.Keys)
        {
            var start = new ProcessStartInfo(compiler) { RedirectStandardError = true };
            foreach (string a in new[] { "-x", "hlsl", "-b", "d3dbc", "-p", name.StartsWith("vs") ? "vs_3_0" : "ps_3_0",
                "-e", "main", "-o", Path.Combine(root, name + ".cso"), Path.Combine(output, name) })
                start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) errors.Add($"{name}: {error}");
        }
        errors.Take(3).ToList().ForEach(Console.WriteLine);
        Check($"All {all.Shaders.Count} shaders compile as Shader Model 3.0", errors.Count == 0);
    }
}
finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
