using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Numerics;
using PortingStudio.Services;

int passed = 0;
int failed = 0;

void Check(string name, Action action)
{
    try
    {
        action();
        passed++;
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
    }
}

static void Near(float actual, float expected, string label, float epsilon = 1e-5f)
{
    if (!float.IsFinite(actual) || Math.Abs(actual - expected) > epsilon)
        throw new Exception($"{label}: expected {expected:R}, got {actual:R}.");
}

static void NearVector(Vector3 actual, Vector3 expected, string label, float epsilon = 1e-5f)
{
    Near(actual.X, expected.X, label + ".X", epsilon);
    Near(actual.Y, expected.Y, label + ".Y", epsilon);
    Near(actual.Z, expected.Z, label + ".Z", epsilon);
}

static SkeletalMeshData MakeMesh()
{
    return new SkeletalMeshData(
        new[] { new Vector3(1, 2, 3), new Vector3(2, 2, 3), new Vector3(1, 3, 3) },
        new[]
        {
            new SkeletonJoint("root", -1, Matrix4x4.Identity),
            new SkeletonJoint("child", 0, Matrix4x4.CreateTranslation(0, 1, 0))
        },
        new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(0, 1) },
            new[] { new BoneWeight(0, 1) },
            new[] { new BoneWeight(1, 1) }
        },
        new[] { 0, 1, 2 },
        new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ },
        new[] { new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1) },
        new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY });
}

static SkeletalAnimationClip MakeAnimation() => new(
    "walk",
    1,
    new[]
    {
        new JointAnimationTrack(0, new[]
        {
            new JointTransformKeyframe(0, new Vector3(1, 2, 3),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
                Vector3.One)
        })
    });

Check("uniform scale converts positions but leaves normalized directions normalized", () =>
{
    var result = new CoordinateSystemConversionService().Convert(
        MakeMesh(), new MeshCoordinateTransform(Scale: 2));
    NearVector(result.Mesh.Positions[0], new Vector3(2, 4, 6), "scaled position");
    NearVector(result.Mesh.Normals![0], Vector3.UnitZ, "normal");
    NearVector(new Vector3(result.Mesh.Tangents![0].X, result.Mesh.Tangents[0].Y, result.Mesh.Tangents[0].Z),
        Vector3.UnitX, "tangent");
});

Check("single-axis reflection reverses triangle winding and tangent handedness", () =>
{
    var result = new CoordinateSystemConversionService().Convert(
        MakeMesh(), new MeshCoordinateTransform(FlipX: true));
    if (!result.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 2, 1 }))
        throw new Exception("Expected the second and third triangle indices to be swapped.");
    NearVector(result.Mesh.Positions[0], new Vector3(-1, 2, 3), "reflected position");
    Near(result.Mesh.Tangents![0].W, -1, "reflected tangent handedness");
    if (!result.Warnings.Any(w => w.Contains("reverses handedness", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Missing handedness warning.");
});

Check("double-axis reflection preserves winding and tangent handedness", () =>
{
    var result = new CoordinateSystemConversionService().Convert(
        MakeMesh(), new MeshCoordinateTransform(FlipX: true, FlipY: true));
    if (!result.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 1, 2 }))
        throw new Exception("Even reflection count must preserve triangle winding.");
    Near(result.Mesh.Tangents![0].W, 1, "tangent handedness");
});

Check("inverse-bind matrices use basis conjugation", () =>
{
    SkeletalMeshData source = MakeMesh();
    var transform = new MeshCoordinateTransform(Scale: 2, FlipX: true);
    var result = new CoordinateSystemConversionService().Convert(source, transform);
    Matrix4x4 basis = Matrix4x4.CreateScale(-2, 2, 2);
    Matrix4x4.Invert(basis, out Matrix4x4 inverse);
    Matrix4x4 expected = inverse * source.Joints[1].InverseBindMatrix * basis;
    Matrix4x4 actual = result.Mesh.Joints[1].InverseBindMatrix;
    Near(actual.M11, expected.M11, "inverseBind.M11");
    Near(actual.M24, expected.M24, "inverseBind.M24");
    Near(actual.M42, expected.M42, "inverseBind.M42");
    Near(actual.M44, expected.M44, "inverseBind.M44");
});

Check("skin weights, joint hierarchy and UV coordinates are preserved", () =>
{
    SkeletalMeshData source = MakeMesh();
    var result = new CoordinateSystemConversionService().Convert(
        source, new MeshCoordinateTransform(Scale: 3, FlipZ: true));
    if (result.Mesh.Joints.Select(j => (j.Name, j.ParentIndex))
            .SequenceEqual(source.Joints.Select(j => (j.Name, j.ParentIndex))) is false)
        throw new Exception("Joint names or parent links changed.");
    if (!result.Mesh.VertexWeights.SelectMany(x => x)
            .SequenceEqual(source.VertexWeights.SelectMany(x => x)))
        throw new Exception("Skin weights changed.");
    if (!result.Mesh.TextureCoordinates!.SequenceEqual(source.TextureCoordinates!))
        throw new Exception("Texture coordinates changed.");
});

Check("animation translation and rotation are converted with the mesh basis", () =>
{
    SkeletalMeshData sourceMesh = MakeMesh();
    SkeletalAnimationClip sourceAnimation = MakeAnimation();
    var transform = new MeshCoordinateTransform(Scale: 2, FlipX: true);
    var result = new CoordinateSystemConversionService().Convert(
        sourceMesh, transform, sourceAnimation);
    SkeletalAnimationClip converted = result.Animation
        ?? throw new Exception("Animation was not returned.");
    NearVector(converted.Tracks[0].Keyframes[0].Translation, new Vector3(-2, 4, 6),
        "animation translation");
    Matrix4x4 basis = Matrix4x4.CreateScale(-2, 2, 2);
    Matrix4x4.Invert(basis, out Matrix4x4 inverse);
    Matrix4x4 expected = inverse *
        Matrix4x4.CreateFromQuaternion(sourceAnimation.Tracks[0].Keyframes[0].Rotation) *
        basis;
    Matrix4x4 actual = Matrix4x4.CreateFromQuaternion(converted.Tracks[0].Keyframes[0].Rotation);
    Near(actual.M11, expected.M11, "animation rotation M11");
    Near(actual.M12, expected.M12, "animation rotation M12");
    Near(actual.M21, expected.M21, "animation rotation M21");
    Near(actual.M22, expected.M22, "animation rotation M22");
});

Check("texture-V flipping is rejected by skeletal coordinate conversion", () =>
{
    try
    {
        new CoordinateSystemConversionService().Convert(
            MakeMesh(), new MeshCoordinateTransform(FlipTextureV: true));
        throw new Exception("Expected ArgumentException.");
    }
    catch (ArgumentException) { }
});

Check("invalid scale is rejected before conversion", () =>
{
    try
    {
        new CoordinateSystemConversionService().Convert(
            MakeMesh(), new MeshCoordinateTransform(Scale: 0));
        throw new Exception("Expected ArgumentOutOfRangeException.");
    }
    catch (ArgumentOutOfRangeException) { }
});

Check("pre-cancelled conversion publishes no result", () =>
{
    try
    {
        new CoordinateSystemConversionService().Convert(
            MakeMesh(), new MeshCoordinateTransform(Scale: 2),
            cancellationToken: new CancellationToken(true));
        throw new Exception("Expected OperationCanceledException.");
    }
    catch (OperationCanceledException) { }
});

Check("conversion rejects invalid source mesh data", () =>
{
    SkeletalMeshData invalid = MakeMesh() with
    {
        TriangleIndices = new[] { 0, 1, 99 }
    };
    try
    {
        new CoordinateSystemConversionService().Convert(
            invalid, new MeshCoordinateTransform());
        throw new Exception("Expected InvalidDataException.");
    }
    catch (InvalidDataException) { }
});

Check("reflection conjugation reverses a quarter-turn around the reflected basis", () =>
{
    SkeletalAnimationClip source = MakeAnimation();
    var result = new CoordinateSystemConversionService().Convert(
        MakeMesh(), new MeshCoordinateTransform(FlipX: true), source);
    Quaternion converted = result.Animation!.Tracks[0].Keyframes[0].Rotation;
    NearVector(Vector3.Transform(Vector3.UnitX, converted), -Vector3.UnitY,
        "reflected quarter-turn");
    if (result.Animation.Tracks[0].Keyframes[0].Scale != Vector3.One)
        throw new Exception("Dimensionless local animation scale must remain unchanged.");
});

Check("skeletal interchange round-trip preserves mesh and animation", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalInterchange.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string path = Path.Combine(directory, "roundtrip.psskel.json");
        var service = new SkeletalInterchangeFileService();
        service.Save(path, MakeMesh(), MakeAnimation());
        SkeletalInterchangeLoadResult loaded = service.Load(path);
        NearVector(loaded.Document.Mesh.Positions[0], MakeMesh().Positions[0], "roundtrip position");
        if (loaded.Document.Animation?.Tracks.Count != 1 ||
            loaded.Document.Animation.Tracks[0].Keyframes.Count != 1)
            throw new Exception("Animation track/keyframe data was not preserved.");
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("skeletal interchange rejects duplicate root JSON properties", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalDuplicate.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string path = Path.Combine(directory, "duplicate-root.psskel.json");
        var service = new SkeletalInterchangeFileService();
        service.Save(path, MakeMesh());
        string json = File.ReadAllText(path);
        const string property = "\"schema\": \"PortingStudio.SkeletalInterchange.v2\"";
        if (!json.Contains(property, StringComparison.Ordinal))
            throw new Exception("Expected schema property was not serialized.");
        File.WriteAllText(path, json.Replace(property,
            property + ", " + property, StringComparison.Ordinal));
        try
        {
            service.Load(path);
            throw new Exception("Duplicate root property was accepted.");
        }
        catch (InvalidDataException) { }
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("skeletal interchange rejects duplicate nested JSON properties", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalNestedDuplicate.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string path = Path.Combine(directory, "duplicate-nested.psskel.json");
        var service = new SkeletalInterchangeFileService();
        service.Save(path, MakeMesh());
        string json = File.ReadAllText(path);
        const string property = "\"name\": \"root\"";
        if (!json.Contains(property, StringComparison.Ordinal))
            throw new Exception("Expected joint name property was not serialized.");
        File.WriteAllText(path, json.Replace(property,
            property + ", " + property, StringComparison.Ordinal));
        try
        {
            service.Load(path);
            throw new Exception("Duplicate nested property was accepted.");
        }
        catch (InvalidDataException) { }
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("cancelled skeletal interchange save does not create an output", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalCancel.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string path = Path.Combine(directory, "cancelled.psskel.json");
        try
        {
            new SkeletalInterchangeFileService().Save(path, MakeMesh(),
                cancellationToken: new CancellationToken(true));
            throw new Exception("Expected OperationCanceledException.");
        }
        catch (OperationCanceledException) { }
        if (File.Exists(path))
            throw new Exception("Cancelled save left a published output.");
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("end-to-end skeletal intermediate pipeline stages and verifies every output", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalPipeline.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string sourcePath = Path.Combine(directory, "source.psskel.json");
        string outputPath = Path.Combine(directory, "converted-package");
        var interchange = new SkeletalInterchangeFileService();
        interchange.Save(sourcePath, MakeMesh(), MakeAnimation());
        SkeletalConversionPipelineResult result =
            new SkeletalConversionPipelineService().Build(
                sourcePath, outputPath,
                new MeshCoordinateTransform(Scale: 2, FlipX: true));
        if (!Directory.Exists(result.OutputDirectory) ||
            !File.Exists(result.ManifestPath) ||
            !File.Exists(result.ConvertedSkeletalPath) ||
            !File.Exists(result.PalettePartitionPath))
            throw new Exception("Pipeline did not publish all expected output artifacts.");
        if (!result.SkinnedStreams.Verification.IsValid ||
            result.Manifest.VertexCount != 3 ||
            result.Manifest.TriangleCount != 1 ||
            result.Manifest.JointCount != 2 ||
            result.Manifest.PaletteBatchCount != 1)
            throw new Exception("Pipeline summary or stream verification is inconsistent.");
        SkeletalInterchangeLoadResult converted = interchange.Load(result.ConvertedSkeletalPath);
        NearVector(converted.Document.Mesh.Positions[0], new Vector3(-2, 4, 6),
            "pipeline converted position");
        NearVector(interchange.Load(sourcePath).Document.Mesh.Positions[0],
            new Vector3(1, 2, 3), "pipeline preserves source");
        if (!File.Exists(result.SkinnedStreams.ManifestPath))
            throw new Exception("Final stream manifest path was not relocated after staging publish.");
        SkeletalConversionPipelineVerification verified =
            new SkeletalConversionPipelineService().Verify(result.OutputDirectory);
        if (!verified.IsValid || verified.Manifest?.Schema != SkeletalConversionPipelineService.CurrentSchema ||
            verified.StreamVerification?.IsValid != true)
            throw new Exception("Published skeletal pipeline package failed independent integrity verification: " +
                string.Join("; ", verified.Issues));

        File.AppendAllText(result.ConvertedSkeletalPath, " ");
        SkeletalConversionPipelineVerification tampered =
            new SkeletalConversionPipelineService().Verify(result.OutputDirectory);
        if (tampered.IsValid || !tampered.Issues.Any(issue =>
            issue.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Pipeline verifier did not detect a tampered converted skeletal artifact.");

        File.WriteAllText(Path.Combine(result.OutputDirectory, "unmanifested.txt"), "unexpected");
        SkeletalConversionPipelineVerification extraFile =
            new SkeletalConversionPipelineService().Verify(result.OutputDirectory);
        if (extraFile.IsValid || !extraFile.Issues.Any(issue =>
            issue.Contains("unmanifested", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Pipeline verifier did not reject an unmanifested package file.");

        string manifestPath = result.ManifestPath;
        string originalManifest = File.ReadAllText(manifestPath);
        const string schemaProperty = "\"schema\": \"PortingStudio.SkeletalConversionPipeline.v1\"";
        if (!originalManifest.Contains(schemaProperty, StringComparison.Ordinal))
            throw new Exception("Pipeline manifest fixture did not contain its schema property.");
        File.WriteAllText(manifestPath, originalManifest.Replace(
            schemaProperty, schemaProperty + ", " + schemaProperty, StringComparison.Ordinal));
        SkeletalConversionPipelineVerification duplicateManifest =
            new SkeletalConversionPipelineService().Verify(result.OutputDirectory);
        if (duplicateManifest.IsValid || !duplicateManifest.Issues.Any(issue =>
            issue.Contains("unique-property", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Pipeline verifier did not reject duplicate manifest properties.");

        File.WriteAllText(manifestPath, originalManifest);
        File.WriteAllText(manifestPath, new string(' ', 1024 * 1024 + 1));
        SkeletalConversionPipelineVerification oversizedManifest =
            new SkeletalConversionPipelineService().Verify(result.OutputDirectory);
        if (oversizedManifest.IsValid || !oversizedManifest.Issues.Any(issue =>
            issue.Contains("1 MiB", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Pipeline verifier did not reject an oversized manifest.");
        File.WriteAllText(manifestPath, originalManifest);
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("skeletal pipeline refuses an output directory that contains its source", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalPipelineContainment.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string sourcePath = Path.Combine(directory, "source.psskel.json");
        new SkeletalInterchangeFileService().Save(sourcePath, MakeMesh());
        try
        {
            new SkeletalConversionPipelineService().Build(
                sourcePath, directory, new MeshCoordinateTransform());
            throw new Exception("Pipeline accepted an output directory containing its source file.");
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("cannot contain the source", StringComparison.Ordinal))
        {
        }

        if (!File.Exists(sourcePath))
            throw new Exception("Containment rejection modified or removed the source file.");
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("skeletal pipeline refuses to overwrite an existing output directory", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalPipelineExisting.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string sourcePath = Path.Combine(directory, "source.psskel.json");
        string outputPath = Path.Combine(directory, "existing-output");
        Directory.CreateDirectory(outputPath);
        new SkeletalInterchangeFileService().Save(sourcePath, MakeMesh());
        try
        {
            new SkeletalConversionPipelineService().Build(
                sourcePath, outputPath, new MeshCoordinateTransform());
            throw new Exception("Existing output directory was overwritten.");
        }
        catch (IOException) { }
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Check("pre-cancelled skeletal pipeline creates no output", () =>
{
    string directory = Path.Combine(Path.GetTempPath(),
        "PortingStudio.SkeletalPipelineCancel.Tests." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        string sourcePath = Path.Combine(directory, "source.psskel.json");
        string outputPath = Path.Combine(directory, "cancelled-output");
        new SkeletalInterchangeFileService().Save(sourcePath, MakeMesh());
        try
        {
            new SkeletalConversionPipelineService().Build(
                sourcePath, outputPath, new MeshCoordinateTransform(),
                cancellationToken: new CancellationToken(true));
            throw new Exception("Expected OperationCanceledException.");
        }
        catch (OperationCanceledException) { }
        if (Directory.Exists(outputPath))
            throw new Exception("Cancelled pipeline published an output directory.");
    }
    finally
    {
        try { Directory.Delete(directory, true); } catch { }
    }
});

Console.WriteLine($"Skeletal coordinate conversion checks: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
