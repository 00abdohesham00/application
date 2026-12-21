using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PortingStudio.Core;
using PortingStudio.Services;

int passed = 0, failed = 0;
void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine("PASS " + name); }
    else { failed++; Console.WriteLine("FAIL " + name); }
}

string temp = Path.Combine(Path.GetTempPath(), "ObjAssetScene.Tests." + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    string mtl = Path.Combine(temp, "scene.mtl");
    File.WriteAllText(mtl, """
newmtl body
Ka 0.1 0.1 0.1
Kd 0.8 0.5 0.25
Ks 0.2 0.2 0.2
Ns 32
d 0.5
illum 2
map_Kd albedo.png
""");
    File.WriteAllBytes(Path.Combine(temp, "albedo.png"),
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jXioAAAAASUVORK5CYII="));
    string obj = Path.Combine(temp, "triangle.obj");
    File.WriteAllText(obj, """
mtllib scene.mtl
v 0 0 0
v 1 0 0
v 0 1 0
vt 0 0
vt 1 0
vt 0 1
vn 0 0 1
usemtl body
f 1/1/1 2/2/1 3/3/1
""");

    ObjAssetSceneImportResult imported = new ObjAssetSceneAdapter()
        .ImportToAssetScene(obj, CoordinateSystem.GltfLike);
    AssetScene scene = imported.Scene;
    Check("OBJ adapter produces a valid AssetScene", AssetSceneValidator.Validate(scene).IsValid);
    Check("one OBJ material part becomes one mesh and triangle submesh",
        scene.Meshes.Count == 1 && scene.Meshes[0].Indices.Count == 3 &&
        scene.Meshes[0].SubMeshes.Single().IndexCount == 3);
    var mesh = scene.Meshes.Single();
    Check("position, normal, UV and tangent attributes become typed streams",
        mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Position)) &&
        mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Normal)) &&
        mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.TexCoord)) &&
        mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Tangent)));
    Check("triangle indices are stored as validated UInt32 data",
        mesh.Indices.Format == IndexFormat.UInt32 && mesh.Indices.Read(0) == 0 &&
        mesh.Indices.Read(1) == 1 && mesh.Indices.Read(2) == 2);
    Check("material reference and MTL color/opacity values are preserved",
        mesh.SubMeshes.Single().MaterialId == scene.Materials.Single().Id &&
        scene.Materials.Single().Alpha == AlphaMode.Straight &&
        Math.Abs(scene.Materials.Single().Parameters["diffuseColor"][0] - 0.8f) < 0.01f &&
        Math.Abs(scene.Materials.Single().Parameters["opacity"][0] - 0.5f) < 0.001f);
    Check("map_Kd image is decoded and embedded as a BGRA8 AssetScene texture",
        scene.Textures.Count == 1 &&
        scene.Textures.Single().Format == TextureFormat.Bgra8 &&
        scene.Textures.Single().Data.Length == 4 &&
        scene.Materials.Single().TextureSlots.TryGetValue("diffuse", out string? diffuseId) &&
        diffuseId == scene.Textures.Single().Id);
    string diffuseSourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(temp, "albedo.png"))));
    Check("embedded diffuse texture provenance hashes the exact original image",
        scene.Textures.Single().Provenance.Source?.Sha256 == diffuseSourceHash);
    Check("embedded diffuse texture has a complete single-level BGRA8 mip descriptor",
        scene.Textures.Single().Mips.Count == 1 &&
        scene.Textures.Single().Mips[0].Width == 1 &&
        scene.Textures.Single().Mips[0].Height == 1 &&
        scene.Textures.Single().Mips[0].Length == scene.Textures.Single().Data.LongLength);
    Check("material library provenance limitation is explicit",
        scene.Materials.Single().Provenance.Losses.Any(x => x.Attribute == "MaterialLibraryProvenance"));
    string sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(obj)));
    Check("OBJ source SHA-256 and explicit coordinate convention are retained",
        scene.Meshes.Single().Provenance.Source?.Sha256 == sourceHash &&
        scene.Meshes.Single().Coordinates == CoordinateSystem.GltfLike);
    byte[] json = AssetSceneJson.Serialize(scene);
    Check("OBJ AssetScene survives strict JSON round trip",
        AssetSceneValidator.Validate(AssetSceneJson.Deserialize(json)).IsValid);

    string psmb = Path.Combine(temp, "triangle.psmb");
    AssetScenePsmBExportResult psmbResult = new AssetScenePsmBExporter()
        .ExportWithReadBackValidation(scene, psmb);
    Check("AssetScene static mesh exports through production PSMB writer and reader",
        psmbResult.VerifiedExport.IsValid && File.Exists(psmb) &&
        psmbResult.VerifiedExport.ReadBack.TriangleCount == 1 &&
        psmbResult.VerifiedExport.ReadBack.Submeshes.Count == 1);
    Check("AssetScene UV orientation survives the OBJ bridge conversion",
        Math.Abs(psmbResult.VerifiedExport.ReadBack.Submeshes.Single().Vertices[0].TextureV - 1f) < 0.001f);
    Check("PSMB read-back preserves triangle topology and material label",
        psmbResult.VerifiedExport.ReadBack.Submeshes.Single().Indices.Count == 3 &&
        psmbResult.VerifiedExport.ReadBack.Submeshes.Single().MaterialName == "body");
    Check("PSMB conversion reports material and texture losses explicitly",
        psmbResult.Losses.Any(x => x.Contains("shader parameters", StringComparison.OrdinalIgnoreCase)) &&
        psmbResult.Losses.Any(x => x.Contains("texture-slot bindings", StringComparison.OrdinalIgnoreCase)) &&
        psmbResult.Losses.Any(x => x.Contains("Texture", StringComparison.OrdinalIgnoreCase) && x.Contains("payload", StringComparison.OrdinalIgnoreCase)) &&
        psmbResult.Losses.Any(x => x.Contains("MaterialLibraryProvenance", StringComparison.OrdinalIgnoreCase)));

    // Concave OBJ faces must be tessellated without the gaps/overlaps caused
    // by a naïve fan, and reversed winding must remain reversed.
    string WritePolygon(string name, IReadOnlyList<(double X, double Y)> points)
    {
        string path = Path.Combine(temp, name + ".obj");
        var text = new StringBuilder();
        foreach (var point in points)
            text.Append("v ").Append(point.X.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(' ').Append(point.Y.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AppendLine(" 0");
        text.Append("f ").AppendLine(string.Join(" ", Enumerable.Range(1, points.Count)));
        File.WriteAllText(path, text.ToString());
        return path;
    }

    double SignedMeshArea(ObjMeshPart part)
    {
        double area = 0;
        for (int i = 0; i + 2 < part.Mesh.TriangleIndices.Count; i += 3)
        {
            var a = part.Mesh.Positions[part.Mesh.TriangleIndices[i]];
            var b = part.Mesh.Positions[part.Mesh.TriangleIndices[i + 1]];
            var c = part.Mesh.Positions[part.Mesh.TriangleIndices[i + 2]];
            area += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * 0.5;
        }
        return area;
    }

    var concavePolygon = new (double X, double Y)[]
    {
        (0, 0), (2, 0), (2, 2), (1, 1), (0, 2)
    };
    ObjMeshData concaveImport = new ObjMeshLoader().Load(
        WritePolygon("concave-ccw", concavePolygon));
    Check("concave OBJ polygon triangulates to n-2 triangles with conserved area",
        concaveImport.Parts.Count == 1 &&
        concaveImport.Parts[0].Mesh.TriangleIndices.Count == 9 &&
        Math.Abs(SignedMeshArea(concaveImport.Parts[0]) - 3.0) < 1e-8);

    string concaveAssetScenePath = WritePolygon("concave-assetscene", concavePolygon);
    ObjAssetSceneImportResult concaveAssetScene =
        new ObjAssetSceneAdapter().ImportToAssetScene(
            concaveAssetScenePath, CoordinateSystem.GltfLike);
    string concavePsmbPath = Path.Combine(temp, "concave-assetscene.psmb");
    AssetScenePsmBExportResult concavePsmb =
        new AssetScenePsmBExporter().ExportWithReadBackValidation(
            concaveAssetScene.Scene, concavePsmbPath);
    Check("concave OBJ survives AssetScene validation and production PSMB read-back with three triangles",
        AssetSceneValidator.Validate(concaveAssetScene.Scene).IsValid &&
        concavePsmb.VerifiedExport.IsValid &&
        concavePsmb.VerifiedExport.ReadBack.TriangleCount == 3 &&
        concavePsmb.VerifiedExport.ReadBack.Submeshes.Single().Indices.Count == 9);

    ObjMeshData reversedConcaveImport = new ObjMeshLoader().Load(
        WritePolygon("concave-cw", concavePolygon.Reverse().ToArray()));
    Check("concave OBJ polygon preserves reversed source winding and area",
        reversedConcaveImport.Parts.Count == 1 &&
        reversedConcaveImport.Parts[0].Mesh.TriangleIndices.Count == 9 &&
        Math.Abs(SignedMeshArea(reversedConcaveImport.Parts[0]) + 3.0) < 1e-8);

    var nonPlanarPolygon = new (double X, double Y, double Z)[]
    {
        (0, 0, 0), (2, 0, 0), (2, 2, 0.25), (0, 2, 0)
    };
    string nonPlanarPath = Path.Combine(temp, "non-planar.obj");
    var nonPlanarText = new StringBuilder();
    foreach (var point in nonPlanarPolygon)
        nonPlanarText.Append("v ").Append(point.X.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(' ').Append(point.Y.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(' ').Append(point.Z.ToString(System.Globalization.CultureInfo.InvariantCulture)).AppendLine();
    nonPlanarText.AppendLine("f 1 2 3 4");
    File.WriteAllText(nonPlanarPath, nonPlanarText.ToString());
    bool nonPlanarRejected = false;
    try { _ = new ObjMeshLoader().Load(nonPlanarPath); }
    catch (InvalidDataException) { nonPlanarRejected = true; }
    Check("materially non-planar OBJ polygon is rejected rather than flattened during projection",
        nonPlanarRejected);

    string nearPlanarPath = Path.Combine(temp, "near-planar.obj");
    File.WriteAllText(nearPlanarPath,
        "v 0 0 0\n" +
        "v 2 0 0\n" +
        "v 2 2 0\n" +
        "v 0 2 0.0000000001\n" +
        "f 1 2 3 4\n");
    ObjMeshData nearPlanarImport = new ObjMeshLoader().Load(nearPlanarPath);
    Check("floating-point-scale planarity deviations remain importable",
        nearPlanarImport.Parts.Count == 1 &&
        nearPlanarImport.Parts[0].Mesh.TriangleIndices.Count == 6);

    var selfIntersectingPolygon = new (double X, double Y)[]
    {
        (0, 0), (2, 2), (0, 2), (2, 0)
    };
    bool selfIntersectingRejected = false;
    try
    {
        _ = new ObjMeshLoader().Load(
            WritePolygon("self-intersecting", selfIntersectingPolygon));
    }
    catch (InvalidDataException) { selfIntersectingRejected = true; }
    Check("self-intersecting OBJ polygon is rejected instead of producing partial geometry",
        selfIntersectingRejected);

    bool interchangeRoundTrip = false;
    try
    {
        AssetToSceneResult sceneView = SceneConverter.ToScene(scene);
        string interchangeDirectory = Path.Combine(temp, "obj-scene-interchange");
        SceneInterchangePackage.Write(interchangeDirectory, sceneView);
        SceneInterchangeData package = SceneInterchangePackage.Read(interchangeDirectory);
        SceneToAssetResult reconstructed = SceneConverter.FromScene(package.Scene, package.Sidecar, package.Buffers);
        if (reconstructed.Complete)
        {
            string interchangePsmb = Path.Combine(temp, "obj-scene-interchange.psmb");
            AssetScenePsmBExportResult interchangeExport = new AssetScenePsmBExporter()
                .ExportWithReadBackValidation(reconstructed.Asset!, interchangePsmb);
            interchangeRoundTrip = interchangeExport.VerifiedExport.IsValid &&
                interchangeExport.VerifiedExport.ReadBack.TriangleCount == 1 &&
                interchangeExport.VerifiedExport.ReadBack.Submeshes.Single().MaterialName == "body" &&
                reconstructed.Asset!.Textures.Count == scene.Textures.Count &&
                reconstructed.Asset.Materials.Single().TextureSlots["diffuse"] == reconstructed.Asset.Textures.Single().Id;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine("OBJ → SceneModel/package → AssetScene → PSMB round trip exception: " + ex.Message);
    }
    Check("OBJ/MTL → SceneModel + sidecar + buffers → AssetScene → PSMB end-to-end round trip",
        interchangeRoundTrip);

    var positionStream = mesh.Streams.Single(stream =>
        stream.Elements.Any(element => element.Semantic == VertexSemantic.Position));
    var normalStream = mesh.Streams.Single(stream =>
        stream.Elements.Any(element => element.Semantic == VertexSemantic.Normal));
    var uvStream = mesh.Streams.Single(stream =>
        stream.Elements.Any(element => element.Semantic == VertexSemantic.TexCoord));
    var positionElement = positionStream.Elements.Single(element => element.Semantic == VertexSemantic.Position);
    var normalElement = normalStream.Elements.Single(element => element.Semantic == VertexSemantic.Normal);
    var uvElement = uvStream.Elements.Single(element => element.Semantic == VertexSemantic.TexCoord);
    byte[] interleavedData = new byte[mesh.Streams[0].VertexCount * 32];
    for (int vertex = 0; vertex < mesh.Streams[0].VertexCount; vertex++)
    {
        Buffer.BlockCopy(positionStream.Data, vertex * positionStream.Stride + positionElement.Offset,
            interleavedData, vertex * 32, 12);
        Buffer.BlockCopy(normalStream.Data, vertex * normalStream.Stride + normalElement.Offset,
            interleavedData, vertex * 32 + 12, 12);
        Buffer.BlockCopy(uvStream.Data, vertex * uvStream.Stride + uvElement.Offset,
            interleavedData, vertex * 32 + 24, 8);
    }
    var interleaved = new VertexStream(0, 32, mesh.Streams[0].VertexCount,
        new[]
        {
            new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0),
            new VertexElement(VertexSemantic.Normal, 0, ElementFormat.Float3, 12),
            new VertexElement(VertexSemantic.TexCoord, 0, ElementFormat.Float2, 24)
        }, interleavedData);
    AssetScene interleavedScene = scene with { Meshes = new[] { mesh with { Streams = new[] { interleaved } } } };
    AssetScenePsmBExportResult interleavedExport = new AssetScenePsmBExporter()
        .ExportWithReadBackValidation(interleavedScene, Path.Combine(temp, "interleaved.psmb"));
    Check("PSMB exporter resolves semantic elements correctly inside interleaved vertex streams",
        interleavedExport.VerifiedExport.IsValid &&
        Math.Abs(interleavedExport.VerifiedExport.ReadBack.Submeshes.Single().Vertices[1].PositionX - 1f) < 0.001f &&
        Math.Abs(interleavedExport.VerifiedExport.ReadBack.Submeshes.Single().Vertices[0].TextureV - 1f) < 0.001f);

    AssetScenePsmBImportResult psmbImported = new AssetScenePsmBImporter().ImportToAssetScene(psmb);
    Check("PSMB imports back into a valid typed AssetScene", AssetSceneValidator.Validate(psmbImported.Scene).IsValid);
    Check("PSMB import preserves material labels, triangle ranges and UInt32 indices",
        psmbImported.Scene.Meshes.Single().SubMeshes.Single().MaterialId ==
            psmbImported.Scene.Materials.Single().Id &&
        psmbImported.Scene.Meshes.Single().Indices.Count == 3 &&
        psmbImported.Scene.Meshes.Single().SubMeshes.Single().IndexCount == 3 &&
        psmbImported.Scene.Meshes.Single().Indices.Read(2) == 2);
    Check("PSMB v2 tangent frames become a typed tangent stream",
        psmbImported.Scene.Meshes.Single().Streams.Any(stream =>
            stream.Elements.Any(element => element.Semantic == VertexSemantic.Tangent &&
                element.Format == ElementFormat.Float4)));
    Check("PSMB import records source hash and unknown coordinate convention",
        psmbImported.Scene.Meshes.Single().Provenance.Source?.Sha256 == psmbImported.SourceSha256 &&
        psmbImported.Scene.Meshes.Single().Coordinates == CoordinateSystem.Unknown &&
        psmbImported.Warnings.Any(x => x.Contains("coordinate convention", StringComparison.OrdinalIgnoreCase)));
    string reexportedPsmb = Path.Combine(temp, "triangle-reexport.psmb");
    AssetScenePsmBExportResult reexport = new AssetScenePsmBExporter()
        .ExportWithReadBackValidation(psmbImported.Scene, reexportedPsmb);
    Check("PSMB → AssetScene → PSMB round trip preserves triangle and material identity",
        reexport.VerifiedExport.IsValid &&
        reexport.VerifiedExport.ReadBack.TriangleCount == 1 &&
        reexport.VerifiedExport.ReadBack.Submeshes.Single().MaterialName == "body");

    byte[] multiIndices = new byte[24];
    uint[] multiIndexValues = { 0, 1, 2, 0, 2, 1 };
    for (int i = 0; i < multiIndexValues.Length; i++)
        Buffer.BlockCopy(BitConverter.GetBytes(multiIndexValues[i]), 0, multiIndices, i * 4, 4);
    MaterialAsset trimMaterial = scene.Materials.Single() with { Id = "material:trim", Name = "trim" };
    MeshAsset multiMesh = mesh with
    {
        Indices = new IndexBuffer(IndexFormat.UInt32, PrimitiveType.TriangleList, 6, multiIndices),
        SubMeshes = new[]
        {
            new SubMesh("body-range", scene.Materials.Single().Id, 0, 3, 0),
            new SubMesh("trim-range", trimMaterial.Id, 3, 3, 0)
        }
    };
    AssetScene multiScene = scene with
    {
        Meshes = new[] { multiMesh },
        Materials = new[] { scene.Materials.Single(), trimMaterial }
    };
    string multiPsmb = Path.Combine(temp, "multi-submesh.psmb");
    new AssetScenePsmBExporter().ExportWithReadBackValidation(multiScene, multiPsmb);
    AssetScenePsmBImportResult multiImport = new AssetScenePsmBImporter().ImportToAssetScene(multiPsmb);
    Check("PSMB import preserves multiple material partitions and submesh index ranges",
        multiImport.Scene.Materials.Count == 2 &&
        multiImport.Scene.Meshes.Single().SubMeshes.Count == 2 &&
        multiImport.Scene.Meshes.Single().Indices.Count == 6 &&
        multiImport.SourceDocument.Submeshes.Select(x => x.MaterialName).SequenceEqual(new[] { "body", "trim" }));

    bool psmbImportCancelled = false;
    try { new AssetScenePsmBImporter().ImportToAssetScene(psmb, new CancellationToken(true)); }
    catch (OperationCanceledException) { psmbImportCancelled = true; }
    Check("PSMB importer honors pre-cancellation", psmbImportCancelled);

    string legacyPsmb = Path.Combine(temp, "legacy-v1.psmb");
    using (var legacyStream = new FileStream(legacyPsmb, FileMode.CreateNew, FileAccess.Write))
    using (var legacyWriter = new BinaryWriter(legacyStream))
    {
        legacyWriter.Write("PSMB"u8);
        legacyWriter.Write((ushort)1);
        legacyWriter.Write((ushort)0);
        legacyWriter.Write(1);
        legacyWriter.Write("legacy-material");
        legacyWriter.Write(3);
        legacyWriter.Write(3);
        legacyWriter.Write((byte)2);
        legacyWriter.Write((byte)0);
        legacyWriter.Write((ushort)0);
        float[][] legacyVertices =
        {
            new[] { 0f, 0f, 0f, 0f, 0f, 1f, 0f, 0f },
            new[] { 1f, 0f, 0f, 0f, 0f, 1f, 1f, 0f },
            new[] { 0f, 1f, 0f, 0f, 0f, 1f, 0f, 1f }
        };
        foreach (float[] vertex in legacyVertices)
            foreach (float component in vertex) legacyWriter.Write(component);
        legacyWriter.Write((ushort)0);
        legacyWriter.Write((ushort)1);
        legacyWriter.Write((ushort)2);
    }
    AssetScenePsmBImportResult legacyImport = new AssetScenePsmBImporter().ImportToAssetScene(legacyPsmb);
    Check("PSMB v1 imports without fabricating a tangent stream",
        legacyImport.SourceDocument.Version == 1 &&
        legacyImport.Scene.Meshes.Single().Streams.All(stream =>
            stream.Elements.All(element => element.Semantic != VertexSemantic.Tangent)) &&
        legacyImport.Warnings.Any(x => x.Contains("no tangent frame", StringComparison.OrdinalIgnoreCase)) &&
        legacyImport.Scene.Meshes.Single().Provenance.Decoder?.Version == "1");

    bool outputCollisionRejected = false;
    try { new AssetScenePsmBExporter().ExportWithReadBackValidation(scene, psmb); }
    catch (IOException) { outputCollisionRejected = true; }
    Check("PSMB exporter refuses to overwrite an existing destination", outputCollisionRejected);

    var mixedAttributeMesh = mesh with
    {
        Id = "mesh-without-normal-stream",
        Name = "mesh without normals",
        Streams = mesh.Streams.Where(stream =>
            !stream.Elements.Any(element => element.Semantic == VertexSemantic.Normal)).ToArray()
    };
    bool mixedAttributesRejected = false;
    try
    {
        AssetScene mixedAttributes = scene with { Meshes = new[] { mesh, mixedAttributeMesh } };
        new AssetScenePsmBExporter().ExportWithReadBackValidation(
            mixedAttributes, Path.Combine(temp, "mixed-attributes.psmb"));
    }
    catch (NotSupportedException) { mixedAttributesRejected = true; }
    Check("PSMB bridge rejects mixed per-mesh normal/UV layouts instead of misaligning OBJ indices",
        mixedAttributesRejected);

    bool cancelled = false;
    try
    {
        new ObjAssetSceneAdapter().ImportToAssetScene(obj, CoordinateSystem.GltfLike,
            cancellationToken: new CancellationToken(true));
    }
    catch (OperationCanceledException) { cancelled = true; }
    Check("OBJ adapter honors pre-cancellation", cancelled);

    string manyMaterialsPath = Path.Combine(temp, "many-textures.mtl");
    string manyObjPath = Path.Combine(temp, "many-textures.obj");
    var manyMaterials = new System.Text.StringBuilder();
    var manyObj = new System.Text.StringBuilder("mtllib many-textures.mtl" + Environment.NewLine);
    string onePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jXioAAAAASUVORK5CYII=";
    for (int textureIndex = 0; textureIndex < 65; textureIndex++)
    {
        string imageName = $"many-albedo-{textureIndex:D2}.png";
        File.WriteAllBytes(Path.Combine(temp, imageName), Convert.FromBase64String(onePixelPng));
        manyMaterials.AppendLine($"newmtl many-{textureIndex:D2}");
        manyMaterials.AppendLine("Kd 1 1 1");
        manyMaterials.AppendLine($"map_Kd {imageName}");
        int firstVertex = textureIndex * 3 + 1;
        manyObj.AppendLine($"v {textureIndex * 2} 0 0");
        manyObj.AppendLine($"v {textureIndex * 2 + 1} 0 0");
        manyObj.AppendLine($"v {textureIndex * 2} 1 0");
        manyObj.AppendLine($"usemtl many-{textureIndex:D2}");
        manyObj.AppendLine($"f {firstVertex} {firstVertex + 1} {firstVertex + 2}");
    }
    File.WriteAllText(manyMaterialsPath, manyMaterials.ToString());
    File.WriteAllText(manyObjPath, manyObj.ToString());
    ObjAssetSceneImportResult manyTextures = new ObjAssetSceneAdapter()
        .ImportToAssetScene(manyObjPath, CoordinateSystem.GltfLike);
    Check("OBJ AssetScene import enforces a 64-texture aggregate count limit and reports skipped bindings",
        manyTextures.Scene.Textures.Count == 64 &&
        manyTextures.Warnings.Any(warning => warning.Contains("64-texture limit", StringComparison.OrdinalIgnoreCase)));

    string missingMaterialObj = Path.Combine(temp, "missing-material.obj");
    File.WriteAllText(missingMaterialObj, """
v 0 0 0
v 1 0 0
v 0 1 0
usemtl not-present
f 1 2 3
""");
    ObjAssetSceneImportResult missing = new ObjAssetSceneAdapter()
        .ImportToAssetScene(missingMaterialObj, CoordinateSystem.GltfLike);
    Check("missing MTL definitions do not create fake material references",
        missing.Scene.Materials.Count == 0 &&
        missing.Scene.Meshes.Single().SubMeshes.Single().MaterialId is null &&
        missing.Warnings.Any(x => x.Contains("not found", StringComparison.OrdinalIgnoreCase)));

    AssetSceneXenosTextureEncodingResult xenosTexture =
        new AssetSceneXenosTextureEncoder().Encode(
            scene.Textures.Single(), 32, Xbox360TextureEndianMode.None);
    Check("embedded BGRA8 AssetScene texture converts to verified Xenos RGBA8 tiled surface",
        xenosTexture.Width == scene.Textures.Single().Width &&
        xenosTexture.Height == scene.Textures.Single().Height &&
        xenosTexture.PitchInBlocks == 32 &&
        xenosTexture.TiledPayloadBytes == xenosTexture.TiledPayload.LongLength &&
        xenosTexture.TiledPayloadSha256 == Convert.ToHexString(SHA256.HashData(xenosTexture.TiledPayload)) &&
        xenosTexture.Limitations.Count >= 5);
    byte[] twoMipPixels = Enumerable.Range(0, 20).Select(value => (byte)(value * 11)).ToArray();
    TextureAsset twoMipTexture = scene.Textures.Single() with
    {
        Width = 2,
        Height = 2,
        Data = twoMipPixels,
        Mips = new[]
        {
            new MipLevel(0, 2, 2, 1, 0, 16),
            new MipLevel(1, 1, 1, 1, 16, 4)
        }
    };
    AssetSceneXenosTextureEncodingResult twoMipEncoded =
        new AssetSceneXenosTextureEncoder().Encode(twoMipTexture, 32, Xbox360TextureEndianMode.None);
    Check("AssetScene Xenos encoder tiles and verifies every explicit mip level",
        twoMipEncoded.Mips.Count == 2 &&
        twoMipEncoded.Mips[0].Level == 0 && twoMipEncoded.Mips[0].PayloadOffset == 0 &&
        twoMipEncoded.Mips[0].Width == 2 && twoMipEncoded.Mips[0].Height == 2 &&
        twoMipEncoded.Mips[1].Level == 1 && twoMipEncoded.Mips[1].Width == 1 &&
        twoMipEncoded.Mips[1].Height == 1 &&
        twoMipEncoded.Mips[1].PayloadOffset == twoMipEncoded.Mips[0].PayloadBytes &&
        twoMipEncoded.Mips.Sum(mip => mip.PayloadBytes) == twoMipEncoded.TiledPayloadBytes);
    AssetSceneXenosTextureEncodingResult twoMipRepeated =
        new AssetSceneXenosTextureEncoder().Encode(twoMipTexture, 32, Xbox360TextureEndianMode.None);
    Check("AssetScene Xenos mip-chain encoding is deterministic across repeated runs",
        twoMipEncoded.TiledPayload.AsSpan().SequenceEqual(twoMipRepeated.TiledPayload) &&
        twoMipEncoded.Mips.Select(mip => mip.PayloadSha256)
            .SequenceEqual(twoMipRepeated.Mips.Select(mip => mip.PayloadSha256)));
    string assetSceneXenosPayloadPath = Path.Combine(temp, "asset-scene-two-mip.rgba8.xenos");
    File.WriteAllBytes(assetSceneXenosPayloadPath, twoMipEncoded.TiledPayload);
    string assetSceneXenosLayoutPath =
        new Xbox360TextureResourceLayoutDescriptorWriter().WriteAssetSceneRgba8Surface(
            assetSceneXenosPayloadPath, twoMipEncoded.Width, twoMipEncoded.Height,
            twoMipEncoded.EndianMode, twoMipEncoded.TiledPayloadBytes,
            twoMipEncoded.TiledPayloadSha256,
            twoMipEncoded.Mips.Select(mip => new Xbox360TextureResourceMipPayload(
                mip.Level, mip.Width, mip.Height, mip.PitchInPixels,
                mip.PayloadOffset, mip.PayloadBytes, mip.PayloadSha256)).ToArray());
    Xbox360TextureResourceLayout parsedAssetSceneXenosLayout =
        new Xbox360TextureResourceLayoutReader().Read(assetSceneXenosLayoutPath);
    Xbox360TextureResourcePackageVerificationReport assetSceneXenosPackageVerification =
        new Xbox360TextureResourcePackageVerifier().Verify(
            assetSceneXenosLayoutPath, assetSceneXenosPayloadPath);
    Check("AssetScene Xenos mip chain writes a schema-v1 resource descriptor with every mip range",
        parsedAssetSceneXenosLayout.Format == Xbox360TextureResourceFormat.RGBA8 &&
        parsedAssetSceneXenosLayout.MaximumMipLevel == 1 &&
        parsedAssetSceneXenosLayout.Subresources.Count == 2 &&
        parsedAssetSceneXenosLayout.Subresources[1].DataOffset == twoMipEncoded.Mips[1].PayloadOffset &&
        assetSceneXenosPackageVerification.IsValid);
    byte[] changedAssetSceneXenosPayload = File.ReadAllBytes(assetSceneXenosPayloadPath);
    changedAssetSceneXenosPayload[^1] ^= 0x5A;
    File.WriteAllBytes(assetSceneXenosPayloadPath, changedAssetSceneXenosPayload);
    Xbox360TextureResourcePackageVerificationReport changedAssetSceneXenosVerification =
        new Xbox360TextureResourcePackageVerifier().Verify(
            assetSceneXenosLayoutPath, assetSceneXenosPayloadPath);
    Check("AssetScene Xenos resource descriptor rejects a tampered mip-chain payload",
        !changedAssetSceneXenosVerification.IsValid &&
        changedAssetSceneXenosVerification.Errors.Any(issue =>
            issue.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)));

    string badMipHashPayloadPath = Path.Combine(temp, "asset-scene-bad-mip-hash.rgba8.xenos");
    File.WriteAllBytes(badMipHashPayloadPath, twoMipEncoded.TiledPayload);
    Xbox360TextureResourceMipPayload[] badMipHashes = twoMipEncoded.Mips.Select(mip =>
        new Xbox360TextureResourceMipPayload(
            mip.Level, mip.Width, mip.Height, mip.PitchInPixels,
            mip.PayloadOffset, mip.PayloadBytes,
            mip.Level == 1 ? new string('0', 64) : mip.PayloadSha256)).ToArray();
    bool incorrectMipHashRejected = false;
    try
    {
        _ = new Xbox360TextureResourceLayoutDescriptorWriter().WriteAssetSceneRgba8Surface(
            badMipHashPayloadPath, twoMipEncoded.Width, twoMipEncoded.Height,
            twoMipEncoded.EndianMode, twoMipEncoded.TiledPayloadBytes,
            twoMipEncoded.TiledPayloadSha256, badMipHashes);
    }
    catch (InvalidDataException) { incorrectMipHashRejected = true; }
    Check("AssetScene Xenos descriptor writer independently verifies each supplied mip SHA-256",
        incorrectMipHashRejected);

    bool invalidMipChainRejected = false;
    try
    {
        TextureAsset invalidChain = twoMipTexture with
        {
            Mips = new[]
            {
                new MipLevel(0, 2, 2, 1, 0, 16),
                new MipLevel(1, 1, 1, 1, 15, 4)
            }
        };
        _ = new AssetSceneXenosTextureEncoder().Encode(invalidChain, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { invalidMipChainRejected = true; }
    Check("AssetScene Xenos encoder rejects overlapping or non-contiguous mip payload ranges",
        invalidMipChainRejected);

    bool excessiveMipChainRejected = false;
    try
    {
        TextureAsset excessiveMipChain = twoMipTexture with
        {
            Data = twoMipTexture.Data.Concat(new byte[] { 1, 2, 3, 4 }).ToArray(),
            Mips = new[]
            {
                new MipLevel(0, 2, 2, 1, 0, 16),
                new MipLevel(1, 1, 1, 1, 16, 4),
                new MipLevel(2, 1, 1, 1, 20, 4)
            }
        };
        _ = new AssetSceneXenosTextureEncoder().Encode(
            excessiveMipChain, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { excessiveMipChainRejected = true; }
    Check("AssetScene Xenos encoder rejects mip levels beyond the dimensions' maximum chain",
        excessiveMipChainRejected);

    bool unsupportedTextureFormatRejected = false;
    try
    {
        TextureAsset compressed = scene.Textures.Single() with { Format = TextureFormat.Bc1 };
        _ = new AssetSceneXenosTextureEncoder().Encode(compressed, 32, Xbox360TextureEndianMode.None);
    }
    catch (NotSupportedException) { unsupportedTextureFormatRejected = true; }
    Check("AssetScene Xenos encoder rejects compressed textures instead of reinterpreting their bytes",
        unsupportedTextureFormatRejected);

    bool compressedAssetSceneRoundTrips = true;
    foreach (TextureFormat compressedFormat in new[]
        { TextureFormat.Bc1, TextureFormat.Bc2, TextureFormat.Bc3, TextureFormat.Bc5 })
    {
        int bytesPerBlock = compressedFormat == TextureFormat.Bc1 ? 8 : 16;
        int totalCompressedBytes = 56 * bytesPerBlock / 8;
        byte[] compressedBytes = Enumerable.Range(0, totalCompressedBytes)
            .Select(value => (byte)(value * 13 + 7)).ToArray();
        TextureAsset compressedMipTexture = scene.Textures.Single() with
        {
            Id = "texture:" + compressedFormat,
            Name = compressedFormat + " compressed mip fixture",
            Format = compressedFormat,
            Width = 8,
            Height = 8,
            Data = compressedBytes,
            Mips = new[]
            {
                new MipLevel(0, 8, 8, 1, 0, 4L * bytesPerBlock),
                new MipLevel(1, 4, 4, 1, 4L * bytesPerBlock, bytesPerBlock),
                new MipLevel(2, 2, 2, 1, 5L * bytesPerBlock, bytesPerBlock),
                new MipLevel(3, 1, 1, 1, 6L * bytesPerBlock, bytesPerBlock)
            }
        };
        AssetSceneXenosBlockTextureEncodingResult compressedResult =
            new AssetSceneXenosBlockTextureEncoder().Encode(
                compressedMipTexture, 32, Xbox360TextureEndianMode.None);
        string compressedPayloadPath = Path.Combine(temp, compressedFormat + ".bc.xenos");
        File.WriteAllBytes(compressedPayloadPath, compressedResult.TiledPayload);
        Xbox360TextureResourceFormat resourceFormat = (Xbox360TextureResourceFormat)Enum.Parse(
            typeof(Xbox360TextureResourceFormat), compressedFormat.ToString(), ignoreCase: true);
        string compressedLayoutPath = new Xbox360TextureResourceLayoutDescriptorWriter()
            .WriteAssetSceneBlockSurface(
                compressedPayloadPath, resourceFormat,
                compressedResult.Width, compressedResult.Height, compressedResult.BytesPerBlock,
                compressedResult.EndianMode, compressedResult.TiledPayloadBytes,
                compressedResult.TiledPayloadSha256,
                compressedResult.Mips.Select(mip => new Xbox360TextureResourceMipPayload(
                    mip.Level, mip.WidthInBlocks, mip.HeightInBlocks, mip.PitchInBlocks,
                    mip.PayloadOffset, mip.PayloadBytes, mip.PayloadSha256)).ToArray());
        Xbox360TextureResourceLayout compressedLayout =
            new Xbox360TextureResourceLayoutReader().Read(compressedLayoutPath);
        compressedAssetSceneRoundTrips &= compressedResult.Format == compressedFormat &&
            compressedResult.BytesPerBlock == bytesPerBlock &&
            compressedResult.Mips.Count == 4 &&
            compressedResult.Mips[0].WidthInBlocks == 2 &&
            compressedResult.Mips[0].HeightInBlocks == 2 &&
            compressedResult.Mips.Select(mip => mip.Level).SequenceEqual(new[] { 0, 1, 2, 3 }) &&
            compressedResult.TiledPayloadBytes == compressedResult.TiledPayload.LongLength &&
            compressedResult.Mips.All(mip => mip.PayloadBytes > 0 && mip.PayloadSha256.Length == 64) &&
            compressedLayout.Format == (Xbox360TextureResourceFormat)Enum.Parse(
                typeof(Xbox360TextureResourceFormat), compressedFormat.ToString(), ignoreCase: true) &&
            compressedLayout.Subresources.Count == 4 &&
            string.Equals(compressedLayout.PackageSha256,
                Convert.ToHexString(SHA256.HashData(compressedResult.TiledPayload)).ToLowerInvariant(),
                StringComparison.OrdinalIgnoreCase);

        if (compressedFormat == TextureFormat.Bc1)
        {
            AssetSceneXenosBlockMipEncodingResult[] tamperedMips = compressedResult.Mips
                .Select((mip, index) => index == 0
                    ? mip with { PayloadSha256 = new string('0', 64) }
                    : mip)
                .ToArray();
            bool tamperedMipHashRejected = false;
            try
            {
                _ = new Xbox360TextureResourceLayoutDescriptorWriter().WriteAssetSceneBlockSurface(
                    compressedPayloadPath, resourceFormat,
                    compressedResult.Width, compressedResult.Height, compressedResult.BytesPerBlock,
                    compressedResult.EndianMode, compressedResult.TiledPayloadBytes,
                    compressedResult.TiledPayloadSha256,
                    tamperedMips.Select(mip => new Xbox360TextureResourceMipPayload(
                        mip.Level, mip.WidthInBlocks, mip.HeightInBlocks, mip.PitchInBlocks,
                        mip.PayloadOffset, mip.PayloadBytes, mip.PayloadSha256)).ToArray());
            }
            catch (InvalidDataException) { tamperedMipHashRejected = true; }
            compressedAssetSceneRoundTrips &= tamperedMipHashRejected;
        }

        foreach (Xbox360TextureEndianMode mode in Enum.GetValues<Xbox360TextureEndianMode>())
        {
            AssetSceneXenosBlockTextureEncodingResult endianResult =
                new AssetSceneXenosBlockTextureEncoder().Encode(compressedMipTexture, 32, mode);
            compressedAssetSceneRoundTrips &= endianResult.EndianMode == mode &&
                endianResult.Mips.Count == 4 &&
                endianResult.TiledPayloadSha256.Length == 64;
        }
    }
    Check("AssetScene BC1/BC2/BC3/BC5 mip chains tile and independently round-trip as compressed blocks",
        compressedAssetSceneRoundTrips);

    string bcReadinessRoot = Path.Combine(temp, "bc-xenos-readiness");
    Directory.CreateDirectory(bcReadinessRoot);
    string bcPayloadSource = Path.Combine(temp, "Bc1.bc.xenos");
    string bcPayloadForAudit = Path.Combine(bcReadinessRoot, "fixture.bc.xenos");
    File.Copy(bcPayloadSource, bcPayloadForAudit);
    File.Copy(bcPayloadSource + ".layout.json", bcPayloadForAudit + ".layout.json");
    Xbox360PreparedPackageReadinessReport bcReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(bcReadinessRoot);
    Check("Prepared-package readiness audit discovers and verifies BC Xenos descriptor sidecars",
        bcReadiness.Findings.Any(finding =>
            finding.Category == "Xenos resource layout" && finding.Status == "PASS"));
    string orphanBcPayload = Path.Combine(bcReadinessRoot, "orphan.bc.xenos");
    File.Copy(bcPayloadSource, orphanBcPayload);
    Xbox360PreparedPackageReadinessReport orphanBcReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(bcReadinessRoot);
    File.Delete(orphanBcPayload);
    Check("Prepared-package readiness audit rejects BC Xenos payloads without descriptors",
        orphanBcReadiness.Findings.Any(finding =>
            finding.Category == "Xenos resource layout" && finding.Status == "FAIL"));

    bool compressedMipGapRejected = false;
    try
    {
        TextureAsset compressedGap = scene.Textures.Single() with
        {
            Format = TextureFormat.Bc1,
            Width = 8,
            Height = 8,
            Data = new byte[56],
            Mips = new[]
            {
                new MipLevel(0, 8, 8, 1, 0, 32),
                new MipLevel(1, 4, 4, 1, 33, 8),
                new MipLevel(2, 2, 2, 1, 41, 8),
                new MipLevel(3, 1, 1, 1, 49, 8)
            }
        };
        _ = new AssetSceneXenosBlockTextureEncoder().Encode(
            compressedGap, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { compressedMipGapRejected = true; }
    Check("AssetScene BC Xenos encoder rejects gapped compressed mip payload ranges",
        compressedMipGapRejected);

    bool compressedEncoderCancellationObserved = false;
    try
    {
        _ = new AssetSceneXenosBlockTextureEncoder().Encode(
            scene.Textures.Single() with { Format = TextureFormat.Bc1 },
            32, Xbox360TextureEndianMode.None, new CancellationToken(true));
    }
    catch (OperationCanceledException) { compressedEncoderCancellationObserved = true; }
    Check("AssetScene BC Xenos encoder honors pre-cancellation",
        compressedEncoderCancellationObserved);

    bool invalidMipDescriptorRejected = false;
    try
    {
        TextureAsset invalidMip = scene.Textures.Single() with
        {
            Mips = new[] { new MipLevel(0, 2, 1, 1, 0, 4) }
        };
        _ = new AssetSceneXenosTextureEncoder().Encode(invalidMip, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { invalidMipDescriptorRejected = true; }
    Check("AssetScene Xenos encoder rejects mip metadata that does not match the embedded payload",
        invalidMipDescriptorRejected);
    bool invalidPitchRejected = false;
    try { _ = new AssetSceneXenosTextureEncoder().Encode(scene.Textures.Single(), 1, Xbox360TextureEndianMode.None); }
    catch (ArgumentOutOfRangeException) { invalidPitchRejected = true; }
    Check("AssetScene Xenos encoder requires explicit 32-pixel-aligned pitch",
        invalidPitchRejected);
    bool xenosTextureCancellationObserved = false;
    try
    {
        _ = new AssetSceneXenosTextureEncoder().Encode(
            scene.Textures.Single(), 32, Xbox360TextureEndianMode.None,
            new CancellationToken(true));
    }
    catch (OperationCanceledException) { xenosTextureCancellationObserved = true; }
    Check("AssetScene Xenos texture encoding honors pre-cancellation",
        xenosTextureCancellationObserved);

    string batchPackageRoot = Path.Combine(temp, "asset-scene-xenos-batch");
    string batchSceneRoot = Path.Combine(batchPackageRoot, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(batchSceneRoot);
    TextureAsset unsupportedBatchTexture = scene.Textures.Single() with
    {
        Id = "unsupported-bc1",
        Name = "Unsupported BC1",
        Format = TextureFormat.Bc1,
        Data = new byte[8],
        Mips = new[] { new MipLevel(0, 1, 1, 1, 0, 8) }
    };
    AssetScene batchScene = scene with
    {
        Textures = new[] { scene.Textures.Single(), unsupportedBatchTexture }
    };
    string batchScenePath = Path.Combine(batchSceneRoot, "fixture.assetscene.v1.json");
    File.WriteAllBytes(batchScenePath, AssetSceneJson.Serialize(batchScene));
    var batchService = new PreparedPackageAssetSceneXenosTextureBatchService();
    PreparedPackageAssetSceneXenosTextureResult batchResult =
        batchService.Convert(batchPackageRoot, Xbox360TextureEndianMode.None);
    string batchReportPath = Path.Combine(
        batchResult.OutputDirectory, PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosTextureReport verifiedBatch =
        batchService.Verify(batchPackageRoot, batchReportPath);
    string generatedLayoutPath = Path.Combine(
        batchPackageRoot,
        batchResult.Items.Single().OutputRelativePath.Replace('/', Path.DirectorySeparatorChar) + ".layout.json");
    Check("AssetScene Xenos batch reconciles every source texture and its resource descriptor",
        verifiedBatch.ScenesDiscovered == 1 && verifiedBatch.TexturesDiscovered == 2 &&
        verifiedBatch.TexturesConverted == 1 && verifiedBatch.UnsupportedTexturesSkipped == 1 &&
        File.Exists(generatedLayoutPath));

    string originalBatchReport = File.ReadAllText(batchReportPath);
    string alteredCounterReport = originalBatchReport.Replace(
        "\"texturesDiscovered\": 2", "\"texturesDiscovered\": 3", StringComparison.Ordinal);
    bool alteredCounterRejected = false;
    if (!string.Equals(alteredCounterReport, originalBatchReport, StringComparison.Ordinal))
    {
        File.WriteAllText(batchReportPath, alteredCounterReport);
        try { _ = batchService.Verify(batchPackageRoot, batchReportPath); }
        catch (InvalidDataException) { alteredCounterRejected = true; }
        File.WriteAllText(batchReportPath, originalBatchReport);
    }
    Check("AssetScene Xenos batch verifier rejects tampered source-texture counters",
        alteredCounterRejected);

    string alteredSkippedReport = originalBatchReport.Replace(
        "unsupported-bc1", "unknown-texture", StringComparison.Ordinal);
    bool alteredSkippedRejected = false;
    if (!string.Equals(alteredSkippedReport, originalBatchReport, StringComparison.Ordinal))
    {
        File.WriteAllText(batchReportPath, alteredSkippedReport);
        try { _ = batchService.Verify(batchPackageRoot, batchReportPath); }
        catch (InvalidDataException) { alteredSkippedRejected = true; }
        File.WriteAllText(batchReportPath, originalBatchReport);
    }
    Check("AssetScene Xenos batch verifier reconciles the exact unsupported-source inventory",
        alteredSkippedRejected);


    string blockBatchPackageRoot = Path.Combine(temp, "asset-scene-xenos-block-batch");
    string blockBatchSceneRoot = Path.Combine(blockBatchPackageRoot, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(blockBatchSceneRoot);
    int bcBytesPerBlock = 8;
    byte[] bcPayload = Enumerable.Range(0, 7 * bcBytesPerBlock)
        .Select(value => (byte)(value * 17 + 3)).ToArray();
    TextureAsset batchBcTexture = scene.Textures.Single() with
    {
        Id = "batch-bc1",
        Name = "Batch BC1 fixture",
        Format = TextureFormat.Bc1,
        Width = 8,
        Height = 8,
        Data = bcPayload,
        Mips = new[]
        {
            new MipLevel(0, 8, 8, 1, 0, 4L * bcBytesPerBlock),
            new MipLevel(1, 4, 4, 1, 4L * bcBytesPerBlock, bcBytesPerBlock),
            new MipLevel(2, 2, 2, 1, 5L * bcBytesPerBlock, bcBytesPerBlock),
            new MipLevel(3, 1, 1, 1, 6L * bcBytesPerBlock, bcBytesPerBlock)
        }
    };
    AssetScene blockBatchScene = scene with
    {
        Textures = new[] { batchBcTexture, scene.Textures.Single() }
    };
    string blockBatchScenePath = Path.Combine(blockBatchSceneRoot, "fixture.assetscene.v1.json");
    File.WriteAllBytes(blockBatchScenePath, AssetSceneJson.Serialize(blockBatchScene));
    var blockBatchService = new PreparedPackageAssetSceneXenosBlockTextureBatchService();
    PreparedPackageAssetSceneXenosBlockTextureResult blockBatchResult =
        blockBatchService.Convert(blockBatchPackageRoot, Xbox360TextureEndianMode.None);
    string blockBatchReportPath = Path.Combine(
        blockBatchResult.OutputDirectory,
        PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosBlockTextureReport verifiedBlockBatch =
        blockBatchService.Verify(blockBatchPackageRoot, blockBatchReportPath);
    string generatedBlockLayoutPath = Path.Combine(
        blockBatchPackageRoot,
        blockBatchResult.Items.Single().OutputRelativePath.Replace('/', Path.DirectorySeparatorChar) +
        ".layout.json");
    Check("AssetScene BC batch converts supported block textures, records skipped RGBA textures and verifies every output",
        verifiedBlockBatch.ScenesDiscovered == 1 &&
        verifiedBlockBatch.TexturesDiscovered == 2 &&
        verifiedBlockBatch.TexturesConverted == 1 &&
        verifiedBlockBatch.UnsupportedTexturesSkipped == 1 &&
        blockBatchResult.Items.Single().OutputRelativePath.EndsWith(".bc.xenos", StringComparison.Ordinal) &&
        File.Exists(generatedBlockLayoutPath));
    string blockPayloadPath = Path.Combine(
        blockBatchPackageRoot,
        blockBatchResult.Items.Single().OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
    byte[] originalBlockPayload = File.ReadAllBytes(blockPayloadPath);
    byte[] alteredBlockPayload = (byte[])originalBlockPayload.Clone();
    alteredBlockPayload[^1] ^= 0x6D;
    File.WriteAllBytes(blockPayloadPath, alteredBlockPayload);
    bool alteredBlockPayloadRejected = false;
    try { _ = blockBatchService.Verify(blockBatchPackageRoot, blockBatchReportPath); }
    catch (InvalidDataException) { alteredBlockPayloadRejected = true; }
    File.WriteAllBytes(blockPayloadPath, originalBlockPayload);
    Check("AssetScene BC batch verifier rejects modified tiled block payload bytes",
        alteredBlockPayloadRejected);

    string originalBlockLayout = File.ReadAllText(generatedBlockLayoutPath);
    var alteredBlockLayoutNode = System.Text.Json.Nodes.JsonNode.Parse(originalBlockLayout)!.AsObject();
    alteredBlockLayoutNode["packageSha256"] = new string('0', 64);
    string alteredBlockLayout = alteredBlockLayoutNode.ToJsonString(
        new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    bool alteredBlockLayoutRejected = false;
    if (!string.Equals(alteredBlockLayout, originalBlockLayout, StringComparison.Ordinal))
    {
        File.WriteAllText(generatedBlockLayoutPath, alteredBlockLayout);
        try { _ = blockBatchService.Verify(blockBatchPackageRoot, blockBatchReportPath); }
        catch (InvalidDataException) { alteredBlockLayoutRejected = true; }
        File.WriteAllText(generatedBlockLayoutPath, originalBlockLayout);
    }
    Check("AssetScene BC batch verifier rejects a tampered resource-layout package hash",
        alteredBlockLayoutRejected);

    string originalBlockReport = File.ReadAllText(blockBatchReportPath);
    string alteredBlockCounter = originalBlockReport.Replace(
        "\"texturesDiscovered\": 2", "\"texturesDiscovered\": 3", StringComparison.Ordinal);
    bool alteredBlockCounterRejected = false;
    if (!string.Equals(alteredBlockCounter, originalBlockReport, StringComparison.Ordinal))
    {
        File.WriteAllText(blockBatchReportPath, alteredBlockCounter);
        try { _ = blockBatchService.Verify(blockBatchPackageRoot, blockBatchReportPath); }
        catch (InvalidDataException) { alteredBlockCounterRejected = true; }
        File.WriteAllText(blockBatchReportPath, originalBlockReport);
    }
    Check("AssetScene BC batch verifier rejects tampered source inventory counters",
        alteredBlockCounterRejected);

    string unexpectedBlockFile = Path.Combine(blockBatchResult.OutputDirectory, "unexpected.bin");
    File.WriteAllBytes(unexpectedBlockFile, new byte[] { 1, 2, 3 });
    bool unexpectedBlockFileRejected = false;
    try { _ = blockBatchService.Verify(blockBatchPackageRoot, blockBatchReportPath); }
    catch (InvalidDataException) { unexpectedBlockFileRejected = true; }
    File.Delete(unexpectedBlockFile);
    Check("AssetScene BC batch verifier rejects unreported files in its published output directory",
        unexpectedBlockFileRejected);

    string allBcFormatsPackageRoot = Path.Combine(temp, "asset-scene-xenos-all-bc-formats");
    string allBcFormatsSceneRoot = Path.Combine(
        allBcFormatsPackageRoot, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(allBcFormatsSceneRoot);
    TextureAsset CreateBatchBcTexture(TextureFormat format, int bytesPerBlock)
    {
        long offset = 0;
        MipLevel[] mips = new[]
        {
            (Width: 8, Height: 8, Blocks: 4),
            (Width: 4, Height: 4, Blocks: 1),
            (Width: 2, Height: 2, Blocks: 1),
            (Width: 1, Height: 1, Blocks: 1)
        }.Select((mip, level) =>
        {
            long length = (long)mip.Blocks * bytesPerBlock;
            var result = new MipLevel(level, mip.Width, mip.Height, 1, offset, length);
            offset += length;
            return result;
        }).ToArray();
        byte[] data = Enumerable.Range(0, checked((int)offset))
            .Select(index => (byte)(index * 29 + (int)format)).ToArray();
        return batchBcTexture with
        {
            Id = $"batch-{format}",
            Name = $"Batch {format} fixture",
            Format = format,
            Width = 8,
            Height = 8,
            Data = data,
            Mips = mips
        };
    }
    AssetScene allBcFormatsScene = new()
    {
        Name = "BC1 BC2 BC3 BC5 batch coverage",
        Textures = new[]
        {
            CreateBatchBcTexture(TextureFormat.Bc1, 8),
            CreateBatchBcTexture(TextureFormat.Bc2, 16),
            CreateBatchBcTexture(TextureFormat.Bc3, 16),
            CreateBatchBcTexture(TextureFormat.Bc5, 16)
        }
    };
    File.WriteAllBytes(
        Path.Combine(allBcFormatsSceneRoot, "all-bc-formats.assetscene.v1.json"),
        AssetSceneJson.Serialize(allBcFormatsScene));
    var allBcFormatsService = new PreparedPackageAssetSceneXenosBlockTextureBatchService();
    PreparedPackageAssetSceneXenosBlockTextureResult allBcFormatsResult =
        allBcFormatsService.Convert(allBcFormatsPackageRoot, Xbox360TextureEndianMode.Swap8In16);
    string allBcFormatsReportPath = Path.Combine(
        allBcFormatsResult.OutputDirectory,
        PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosBlockTextureReport allBcFormatsVerified =
        allBcFormatsService.Verify(allBcFormatsPackageRoot, allBcFormatsReportPath);
    Check("AssetScene BC prepared-package batch converts and independently verifies BC1, BC2, BC3 and BC5",
        allBcFormatsVerified.TexturesDiscovered == 4 &&
        allBcFormatsVerified.TexturesConverted == 4 &&
        allBcFormatsVerified.UnsupportedTexturesSkipped == 0 &&
        allBcFormatsVerified.Items.Select(item => item.SourceFormat).ToHashSet().SetEquals(
            new[] { TextureFormat.Bc1, TextureFormat.Bc2, TextureFormat.Bc3, TextureFormat.Bc5 }) &&
        allBcFormatsVerified.Items.All(item =>
            File.Exists(Path.Combine(allBcFormatsPackageRoot,
                item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar) + ".layout.json"))));

    string originalAllBcScene = File.ReadAllText(Path.Combine(
        allBcFormatsSceneRoot, "all-bc-formats.assetscene.v1.json"));
    File.WriteAllText(Path.Combine(
        allBcFormatsSceneRoot, "all-bc-formats.assetscene.v1.json"), originalAllBcScene + Environment.NewLine);
    bool changedAllBcSceneRejected = false;
    try { _ = allBcFormatsService.Verify(allBcFormatsPackageRoot, allBcFormatsReportPath); }
    catch (InvalidDataException) { changedAllBcSceneRejected = true; }
    File.WriteAllText(Path.Combine(
        allBcFormatsSceneRoot, "all-bc-formats.assetscene.v1.json"), originalAllBcScene);
    Check("AssetScene BC batch verifier rejects source-scene byte drift after conversion",
        changedAllBcSceneRejected);

    string rgbaCollisionPackageRoot = Path.Combine(temp, "asset-scene-rgba-path-collision");
    string rgbaCollisionSceneRoot = Path.Combine(
        rgbaCollisionPackageRoot, "Xbox360-Preparation", "AssetScenes");
    string rgbaCollisionFirstPath = Path.Combine(rgbaCollisionSceneRoot, "a_b", "c.assetscene.v1.json");
    string rgbaCollisionSecondPath = Path.Combine(rgbaCollisionSceneRoot, "a", "b_c.assetscene.v1.json");
    Directory.CreateDirectory(Path.GetDirectoryName(rgbaCollisionFirstPath)!);
    Directory.CreateDirectory(Path.GetDirectoryName(rgbaCollisionSecondPath)!);
    byte[] sameRgbaSceneBytes = AssetSceneJson.Serialize(scene);
    File.WriteAllBytes(rgbaCollisionFirstPath, sameRgbaSceneBytes);
    File.WriteAllBytes(rgbaCollisionSecondPath, sameRgbaSceneBytes);
    var rgbaCollisionService = new PreparedPackageAssetSceneXenosTextureBatchService();
    PreparedPackageAssetSceneXenosTextureResult rgbaCollisionResult =
        rgbaCollisionService.Convert(rgbaCollisionPackageRoot, Xbox360TextureEndianMode.None);
    PreparedPackageAssetSceneXenosTextureReport rgbaCollisionVerified =
        rgbaCollisionService.Verify(
            rgbaCollisionPackageRoot,
            Path.Combine(rgbaCollisionResult.OutputDirectory,
                PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName));
    Check("AssetScene RGBA batch uses collision-resistant identities for nested scene paths",
        rgbaCollisionVerified.ScenesDiscovered == 2 &&
        rgbaCollisionVerified.TexturesConverted == 2 &&
        rgbaCollisionResult.Items.Select(item => item.OutputRelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2);

    string bcCollisionPackageRoot = Path.Combine(temp, "asset-scene-bc-path-collision");
    string bcCollisionSceneRoot = Path.Combine(
        bcCollisionPackageRoot, "Xbox360-Preparation", "AssetScenes");
    string bcCollisionFirstPath = Path.Combine(bcCollisionSceneRoot, "a_b", "c.assetscene.v1.json");
    string bcCollisionSecondPath = Path.Combine(bcCollisionSceneRoot, "a", "b_c.assetscene.v1.json");
    Directory.CreateDirectory(Path.GetDirectoryName(bcCollisionFirstPath)!);
    Directory.CreateDirectory(Path.GetDirectoryName(bcCollisionSecondPath)!);
    AssetScene bcCollisionScene = new()
    {
        Name = "Identical BC source scene at two paths",
        Textures = new[] { batchBcTexture }
    };
    byte[] sameBcSceneBytes = AssetSceneJson.Serialize(bcCollisionScene);
    File.WriteAllBytes(bcCollisionFirstPath, sameBcSceneBytes);
    File.WriteAllBytes(bcCollisionSecondPath, sameBcSceneBytes);
    var bcCollisionService = new PreparedPackageAssetSceneXenosBlockTextureBatchService();
    PreparedPackageAssetSceneXenosBlockTextureResult bcCollisionResult =
        bcCollisionService.Convert(bcCollisionPackageRoot, Xbox360TextureEndianMode.None);
    PreparedPackageAssetSceneXenosBlockTextureReport bcCollisionVerified =
        bcCollisionService.Verify(
            bcCollisionPackageRoot,
            Path.Combine(bcCollisionResult.OutputDirectory,
                PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName));
    Check("AssetScene BC batch distinguishes identical scene bytes stored at different paths",
        bcCollisionVerified.ScenesDiscovered == 2 &&
        bcCollisionVerified.TexturesConverted == 2 &&
        bcCollisionResult.Items.Select(item => item.OutputRelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2);

    string cancelledBlockBatchRoot = Path.Combine(temp, "asset-scene-xenos-block-cancelled");
    string cancelledBlockSceneRoot = Path.Combine(
        cancelledBlockBatchRoot, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(cancelledBlockSceneRoot);
    File.Copy(blockBatchScenePath,
        Path.Combine(cancelledBlockSceneRoot, Path.GetFileName(blockBatchScenePath)));
    bool blockBatchCancellationObserved = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosBlockTextureBatchService().Convert(
            cancelledBlockBatchRoot, Xbox360TextureEndianMode.None, new CancellationToken(true));
    }
    catch (OperationCanceledException) { blockBatchCancellationObserved = true; }
    Check("AssetScene BC batch honors pre-cancellation without publishing output",
        blockBatchCancellationObserved &&
        !Directory.Exists(Path.Combine(cancelledBlockBatchRoot, "Xbox360-Preparation", "AssetSceneXenosBlockTextures")));

    byte[] BuildSyntheticTsh(bool appendUnexpectedBytes)
    {
        const int tableOffset = 24;
        const int entryOffset = tableOffset + 20;
        const int atlasOffset = entryOffset + 56;
        int trailingBytes = appendUnexpectedBytes ? 4 : 0;
        byte[] bytes = new byte[atlasOffset + 128 + 8 + trailingBytes];
        Encoding.ASCII.GetBytes(".CC4").CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes("HSERHSER").CopyTo(bytes, 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), 1);
        Encoding.ASCII.GetBytes(".CC4").CopyTo(bytes, 20);
        Encoding.ASCII.GetBytes("HSXTHSXT").CopyTo(bytes, tableOffset);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(tableOffset + 8, 4), 4);
        Encoding.ASCII.GetBytes("ROTV").CopyTo(bytes, tableOffset + 12);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(tableOffset + 16, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entryOffset, 4), BitConverter.SingleToInt32Bits(0));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entryOffset + 4, 4), BitConverter.SingleToInt32Bits(0));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entryOffset + 8, 4), BitConverter.SingleToInt32Bits(1));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entryOffset + 12, 4), BitConverter.SingleToInt32Bits(1));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entryOffset + 24, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entryOffset + 28, 4), 1);
        Encoding.ASCII.GetBytes("DXT1").CopyTo(bytes, entryOffset + 32);
        Encoding.ASCII.GetBytes("DDS ").CopyTo(bytes, atlasOffset);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 4, 4), 124);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 8, 4), 0x00081007);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 12, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 16, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 76, 4), 32);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(atlasOffset + 80, 4), 0x4);
        Encoding.ASCII.GetBytes("DXT1").CopyTo(bytes, atlasOffset + 84);
        bytes.AsSpan(atlasOffset + 128, 8).Fill(0x5A);
        return bytes;
    }

    byte[] validTshBytes = BuildSyntheticTsh(appendUnexpectedBytes: false);
    string validTshPath = Path.Combine(temp, "valid-v4.tsh");
    File.WriteAllBytes(validTshPath, validTshBytes);
    string validTshOutput = Path.Combine(temp, "valid-v4-extracted");
    TtGamesTextureSheetExtractionResult validTshResult =
        new TtGamesTextureSheetExtractionService().Extract(validTshPath, validTshOutput);
    Check("TT Games TSH v4 extraction preserves an exact embedded DDS payload",
        validTshResult.Version == 4 && validTshResult.EntriesExtracted == 1 &&
        validTshResult.AtlasBytes == 136 && File.Exists(validTshResult.AtlasPath));

    byte[] trailingTshBytes = BuildSyntheticTsh(appendUnexpectedBytes: true);
    string trailingTshPath = Path.Combine(temp, "trailing-v4.tsh");
    File.WriteAllBytes(trailingTshPath, trailingTshBytes);
    string trailingTshOutput = Path.Combine(temp, "trailing-v4-extracted");
    bool trailingTshRejected = false;
    try
    {
        _ = new TtGamesTextureSheetExtractionService().Extract(trailingTshPath, trailingTshOutput);
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("unexpected trailing", StringComparison.OrdinalIgnoreCase))
    {
        trailingTshRejected = true;
    }
    Check("TT Games TSH extraction rejects bytes after the declared DDS mip payload",
        trailingTshRejected && !Directory.Exists(trailingTshOutput));

    byte[] ghgInventoryBytes = new byte[80];
    Encoding.ASCII.GetBytes("HSERHSER").CopyTo(ghgInventoryBytes, 0);
    Encoding.ASCII.GetBytes("02UN").CopyTo(ghgInventoryBytes, 16);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ghgInventoryBytes.AsSpan(20, 4), 0x3D);
    Encoding.ASCII.GetBytes("HGXT").CopyTo(ghgInventoryBytes, 28);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ghgInventoryBytes.AsSpan(32, 4), 1);
    Encoding.ASCII.GetBytes("HSEM").CopyTo(ghgInventoryBytes, 40);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ghgInventoryBytes.AsSpan(44, 4), 0xAF);
    Encoding.ASCII.GetBytes("5LVI").CopyTo(ghgInventoryBytes, 56);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ghgInventoryBytes.AsSpan(60, 4), 1);
    Encoding.ASCII.GetBytes("OFNI").CopyTo(ghgInventoryBytes, 68);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ghgInventoryBytes.AsSpan(72, 4), 1);
    Encoding.ASCII.GetBytes("ATEM").CopyTo(ghgInventoryBytes, 76);
    string ghgInventoryPath = Path.Combine(temp, "synthetic-ghg-inventory.GHG");
    File.WriteAllBytes(ghgInventoryPath, ghgInventoryBytes);
    TtGamesGhGChunkInventory ghgInventory =
        new TtGamesGhGChunkInventoryReader().Read(ghgInventoryPath);
    Check("TT Games GHG inventory finds both reversed RESH signatures", ghgInventory.ResourceHeaderMarkerOffsets.Count == 2);
    Check("TT Games GHG inventory reads the 02UN version", ghgInventory.Nu20Versions.SequenceEqual(new uint[] { 0x3D }));
    Check("TT Games GHG inventory reads TXGH version", ghgInventory.TxghChunks.Single().Version == 1);
    Check("TT Games GHG inventory reads MESH 0xAF and recognizes its community version", ghgInventory.MeshChunks.Single().Version == 0xAF && ghgInventory.MeshChunks.Single().VersionKnownToCommunityTooling);
    Check("TT Games GHG inventory reads IVL5 version", ghgInventory.Ivl5Chunks.Single().Version == 1);
    Check("TT Games GHG inventory does not mark TXGH or IVL5 versions as known MESH versions",
        !ghgInventory.TxghChunks.Single().VersionKnownToCommunityTooling && !ghgInventory.Ivl5Chunks.Single().VersionKnownToCommunityTooling);
    Check("TT Games GHG inventory records INFO candidate marker and offset",
        ghgInventory.CandidateChunks.Single(item => item.FourCc == "INFO").Version == 1 &&
        ghgInventory.CandidateChunks.Single(item => item.FourCc == "INFO").MarkerOffset == 68);
    Check("TT Games GHG inventory skips a truncated META candidate marker",
        ghgInventory.CandidateChunks.All(item => item.FourCc != "META") &&
        ghgInventory.Warnings.Any(warning => warning.Contains("candidate marker(s) were too close to end-of-file", StringComparison.OrdinalIgnoreCase)));
    Check("TT Games GHG inventory hashes the exact source bytes",
        ghgInventory.SourceSha256 == Convert.ToHexString(SHA256.HashData(ghgInventoryBytes)));
    Check("TT Games GHG inventory discloses that other chunks are not fully parsed",
        ghgInventory.Warnings.Any(warning => warning.Contains("does not parse every chunk", StringComparison.OrdinalIgnoreCase)));

    byte[] unknownGhgBytes = ghgInventoryBytes.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(unknownGhgBytes.AsSpan(44, 4), 0xDE);
    string unknownGhgPath = Path.Combine(temp, "unknown-mesh-version.GHG");
    File.WriteAllBytes(unknownGhgPath, unknownGhgBytes);
    TtGamesGhGChunkInventory unknownGhgInventory =
        new TtGamesGhGChunkInventoryReader().Read(unknownGhgPath);
    Check("TT Games GHG/GSC inventory reports unknown MESH versions without treating them as supported",
        unknownGhgInventory.MeshChunks.Single().Version == 0xDE &&
        !unknownGhgInventory.MeshChunks.Single().VersionKnownToCommunityTooling &&
        unknownGhgInventory.Warnings.Any(warning => warning.Contains("not in the community extraction-tool version list")));

    string truncatedGhgPath = Path.Combine(temp, "truncated-ghg.GHG");
    byte[] truncatedGhg = new byte[12];
    Encoding.ASCII.GetBytes("02UN").CopyTo(truncatedGhg, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(truncatedGhg.AsSpan(4, 4), 1);
    Encoding.ASCII.GetBytes("HSEM").CopyTo(truncatedGhg, 8);
    File.WriteAllBytes(truncatedGhgPath, truncatedGhg);
    bool truncatedGhgRejected = false;
    try { _ = new TtGamesGhGChunkInventoryReader().Read(truncatedGhgPath); }
    catch (InvalidDataException) { truncatedGhgRejected = true; }
    Check("TT Games GHG/GSC inventory rejects a truncated MESH version word", truncatedGhgRejected);

    byte[] authorBytes = Encoding.ASCII.GetBytes("TTGames Workshop");
    byte[] dateBytes = Encoding.ASCII.GetBytes("2014-06-22");
    byte[] nameTableBytes = Encoding.ASCII.GetBytes("character_mesh_name_table\0body_mesh_name_table\0");
    int infoCursor = 20 + authorBytes.Length + 1 + 4 + dateBytes.Length + 1 + 1;
    byte[] metadataGhg = new byte[infoCursor + 12 + nameTableBytes.Length];
    Encoding.ASCII.GetBytes("02UN").CopyTo(metadataGhg, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(4, 4), 1);
    Encoding.ASCII.GetBytes("OFNI").CopyTo(metadataGhg, 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(12, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(16, 4), (uint)(authorBytes.Length + 1));
    authorBytes.CopyTo(metadataGhg, 20);
    metadataGhg[20 + authorBytes.Length] = 0;
    int dateLengthOffset = 21 + authorBytes.Length;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(dateLengthOffset, 4), (uint)(dateBytes.Length + 1));
    dateBytes.CopyTo(metadataGhg, dateLengthOffset + 4);
    metadataGhg[dateLengthOffset + 4 + dateBytes.Length] = 0;
    metadataGhg[dateLengthOffset + 5 + dateBytes.Length] = 0x7F;
    Encoding.ASCII.GetBytes("LBTN").CopyTo(metadataGhg, infoCursor);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(infoCursor + 4, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(metadataGhg.AsSpan(infoCursor + 8, 4), (uint)nameTableBytes.Length);
    nameTableBytes.CopyTo(metadataGhg, infoCursor + 12);
    string metadataGhgPath = Path.Combine(temp, "metadata-ghg.GHG");
    File.WriteAllBytes(metadataGhgPath, metadataGhg);
    TtGamesGhGChunkInventory metadataInventory =
        new TtGamesGhGChunkInventoryReader().Read(metadataGhgPath);
    Check("TT Games GHG/GSC inventory parses bounded INFO author/date and NTBL names",
        metadataInventory.InfoBlocks.Single().Author == "TTGames Workshop" &&
        metadataInventory.InfoBlocks.Single().Date == "2014-06-22" &&
        metadataInventory.InfoBlocks.Single().LegacyUnknown == 0x7F &&
        metadataInventory.NameTables.Single().RawText == "character_mesh_name_table\0body_mesh_name_table\0");

    byte[] malformedMetadataGhg = new byte[32];
    Encoding.ASCII.GetBytes("02UN").CopyTo(malformedMetadataGhg, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(malformedMetadataGhg.AsSpan(4, 4), 1);
    Encoding.ASCII.GetBytes("OFNI").CopyTo(malformedMetadataGhg, 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(malformedMetadataGhg.AsSpan(12, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(malformedMetadataGhg.AsSpan(16, 4), 0x7FFFFFFF);
    string malformedMetadataPath = Path.Combine(temp, "malformed-metadata-ghg.GHG");
    File.WriteAllBytes(malformedMetadataPath, malformedMetadataGhg);
    TtGamesGhGChunkInventory malformedMetadataInventory =
        new TtGamesGhGChunkInventoryReader().Read(malformedMetadataPath);
    Check("TT Games GHG/GSC inventory bounds malformed candidate INFO string lengths",
        malformedMetadataInventory.InfoBlocks.Count == 0 &&
        malformedMetadataInventory.Warnings.Any(warning => warning.Contains("INFO author length", StringComparison.OrdinalIgnoreCase)));

    byte[] versionTwoInfoGhg = new byte[29];
    Encoding.ASCII.GetBytes("02UN").CopyTo(versionTwoInfoGhg, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(versionTwoInfoGhg.AsSpan(4, 4), 1);
    Encoding.ASCII.GetBytes("OFNI").CopyTo(versionTwoInfoGhg, 8);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(versionTwoInfoGhg.AsSpan(12, 4), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(versionTwoInfoGhg.AsSpan(16, 2), 2);
    Encoding.ASCII.GetBytes("A\0").CopyTo(versionTwoInfoGhg, 18);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(versionTwoInfoGhg.AsSpan(20, 2), 2);
    Encoding.ASCII.GetBytes("B\0").CopyTo(versionTwoInfoGhg, 22);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(versionTwoInfoGhg.AsSpan(24, 2), 3);
    Encoding.ASCII.GetBytes("P1\0").CopyTo(versionTwoInfoGhg, 26);
    string versionTwoInfoPath = Path.Combine(temp, "version-two-info-ghg.GHG");
    File.WriteAllBytes(versionTwoInfoPath, versionTwoInfoGhg);
    TtGamesGhGChunkInventory versionTwoInfoInventory =
        new TtGamesGhGChunkInventoryReader().Read(versionTwoInfoPath);
    Check("TT Games GHG INFO v2 uses 16-bit sized strings and preserves LEGO part ID",
        versionTwoInfoInventory.InfoBlocks.Single().Author == "A" &&
        versionTwoInfoInventory.InfoBlocks.Single().Date == "B" &&
        versionTwoInfoInventory.InfoBlocks.Single().LegoPartId == "P1" &&
        versionTwoInfoInventory.InfoBlocks.Single().LegacyUnknown == null);

    byte[] nuMeshBlock = new byte[201];
    const int nuMeshMarkerOffset = 8;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(4, 4), 193);
    Encoding.ASCII.GetBytes("HSEM").CopyTo(nuMeshBlock, nuMeshMarkerOffset);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(12, 4), 0xAF);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(16, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(20, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(24, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(28, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(32, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(36, 4), 3);
    Encoding.ASCII.GetBytes("DXTV").CopyTo(nuMeshBlock, 40);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(44, 4), 0x2E);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(48, 4), 1);
    nuMeshBlock[52] = 0;
    nuMeshBlock[53] = 3;
    nuMeshBlock[54] = 0;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(97, 4), 0x1234);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(101, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(105, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(109, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(113, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(117, 4), 2);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(127, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(131, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(135, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(139, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(nuMeshBlock.AsSpan(143, 2), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(145, 4), 3);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(149, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(153, 4), 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshBlock.AsSpan(197, 4), 0);
    TtGamesNuRenderMeshBlockSummary nuMeshSummary =
        new TtGamesNuRenderMeshBlockReader().Read(nuMeshBlock, nuMeshMarkerOffset);
    Check("TT Games MESH 0xAF NuRenderMesh layout reader bounds and inventories vertex/index buffers",
        nuMeshSummary.Version == 0xAF &&
        nuMeshSummary.OuterBlockSize == 193 &&
        nuMeshSummary.VertexBuffers.Count == 1 &&
        nuMeshSummary.VertexBuffers.Single().VertexCount == 3 &&
        nuMeshSummary.VertexBuffers.Single().Stride == 12 &&
        nuMeshSummary.VertexBuffers.Single().DataOffset == 61 &&
        nuMeshSummary.VertexBuffers.Single().DataLength == 36 &&
        nuMeshSummary.VertexBuffers.Single().ByteOffset == 0x1234 &&
        nuMeshSummary.VertexBuffers.Single().Attributes.Single().Semantic == 0 &&
        nuMeshSummary.IndexBuffers.Count == 1 &&
        nuMeshSummary.IndexBuffers.Single().IndexCount == 3 &&
        nuMeshSummary.IndexBuffers.Single().DeclaredElementSize == 2 &&
        nuMeshSummary.IndexBuffers.Single().DataOffset == 121 &&
        nuMeshSummary.IndexBuffers.Single().DataLength == 6 &&
        nuMeshSummary.PrimitiveType == 0 &&
        nuMeshSummary.VertexBufferUsedCount == 3 &&
        nuMeshSummary.TrailingBytes == 0);

    byte[] truncatedNuMesh = nuMeshBlock.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(truncatedNuMesh.AsSpan(4, 4), 192);
    bool truncatedNuMeshRejected = false;
    try { _ = new TtGamesNuRenderMeshBlockReader().Read(truncatedNuMesh, nuMeshMarkerOffset); }
    catch (InvalidDataException) { truncatedNuMeshRejected = true; }
    Check("TT Games MESH 0xAF reader rejects an outer block that truncates the final draw field", truncatedNuMeshRejected);

    byte[] unknownNuMeshAttribute = nuMeshBlock.ToArray();
    unknownNuMeshAttribute[53] = 0xFF;
    bool unknownNuMeshAttributeRejected = false;
    try { _ = new TtGamesNuRenderMeshBlockReader().Read(unknownNuMeshAttribute, nuMeshMarkerOffset); }
    catch (InvalidDataException) { unknownNuMeshAttributeRejected = true; }
    Check("TT Games MESH 0xAF reader rejects unknown vertex attribute encodings", unknownNuMeshAttributeRejected);

    byte[] nonSequentialNuMeshAttribute = nuMeshBlock.ToArray();
    nonSequentialNuMeshAttribute[54] = 4;
    bool nonSequentialNuMeshRejected = false;
    try { _ = new TtGamesNuRenderMeshBlockReader().Read(nonSequentialNuMeshAttribute, nuMeshMarkerOffset); }
    catch (InvalidDataException ex) when (ex.Message.Contains("expects offset", StringComparison.OrdinalIgnoreCase))
    { nonSequentialNuMeshRejected = true; }
    Check("TT Games MESH 0xAF reader rejects vertex descriptors whose offsets do not match inferred packed stride",
        nonSequentialNuMeshRejected);

    byte[] unusualNuMeshIndexSize = nuMeshBlock.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(unusualNuMeshIndexSize.AsSpan(117, 4), 0xFFFFFFFF);
    TtGamesNuRenderMeshBlockSummary unusualIndexSummary =
        new TtGamesNuRenderMeshBlockReader().Read(unusualNuMeshIndexSize, nuMeshMarkerOffset);
    Check("TT Games MESH 0xAF reader preserves unknown index-size metadata and uses bounded two-byte raw cursor width",
        unusualIndexSummary.IndexBuffers.Single().DeclaredElementSize == 0xFFFFFFFF &&
        unusualIndexSummary.IndexBuffers.Single().DataLength == 6 &&
        unusualIndexSummary.PrimitiveType == 0);

    bool nuMeshCancelled = false;
    try { _ = new TtGamesNuRenderMeshBlockReader().Read(nuMeshBlock, nuMeshMarkerOffset, new CancellationToken(true)); }
    catch (OperationCanceledException) { nuMeshCancelled = true; }
    Check("TT Games MESH 0xAF reader honors pre-cancellation", nuMeshCancelled);

    byte[] nuMeshGhG = new byte[209];
    Encoding.ASCII.GetBytes("02UN").CopyTo(nuMeshGhG, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshGhG.AsSpan(4, 4), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nuMeshGhG.AsSpan(12, 4), 193);
    nuMeshBlock.AsSpan(nuMeshMarkerOffset, 193).CopyTo(nuMeshGhG.AsSpan(16));
    string nuMeshGhGPath = Path.Combine(temp, "nu-render-mesh-ghg.GHG");
    File.WriteAllBytes(nuMeshGhGPath, nuMeshGhG);
    TtGamesGhGChunkInventory nuMeshGhGInventory =
        new TtGamesGhGChunkInventoryReader().Read(
            nuMeshGhGPath, includeNuRenderMeshAf: true);
    Check("TT Games GHG inventory invokes bounded NuRenderMesh parser for MESH 0xAF only when explicitly selected",
        nuMeshGhGInventory.MeshChunks.Single().Version == 0xAF &&
        nuMeshGhGInventory.NuRenderMeshBlocks.Count == 1 &&
        nuMeshGhGInventory.NuRenderMeshBlocks.Single().VertexBuffers.Single().VertexCount == 3 &&
        nuMeshGhGInventory.NuRenderMeshBlocks.Single().IndexBuffers.Single().IndexCount == 3);

 
    byte[] BuildLegacyDx11MeshAf(bool includeReferencePart, out int secondVertexReferenceIdOffset, bool includeRelativePositionList = false, bool includeNonEmptyRelativePositionRecord = false, uint relativeTupleCount = 0, uint relativeUnknownValueCount = 0, byte[]? opaqueByteRegion = null)
    {
        var bytes = new List<byte>();
        void U32(uint value)
        {
            Span<byte> encoded = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(encoded, value);
            bytes.AddRange(encoded.ToArray());
        }
        void U16(ushort value)
        {
            Span<byte> encoded = stackalloc byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(encoded, value);
            bytes.AddRange(encoded.ToArray());
        }
        void Zeroes(int count)
        {
            for (int i = 0; i < count; i++) bytes.Add(0);
        }
        void DrawTail()
        {
            U32(0); // index offset
            U32(3); // index count
            U32(0); // vertex offset
            U16(0); // required zero
            U32(3); // vertex count
            U32(0); // unknown word
            U32((uint)(opaqueByteRegion?.Length ?? 0)); // opaque byte-region length
            if (opaqueByteRegion is not null) bytes.AddRange(opaqueByteRegion);
            U32(includeRelativePositionList ? 1u : 0u); // relative-position flag
            if (includeRelativePositionList)
            {
                U32(0); // relative-position list header
                U32(0); // list-table sentinel
                U32(0); // second post-sentinel MESHAF word
                U32(includeNonEmptyRelativePositionRecord ? 1u : 0u); // one list's record count
                if (includeNonEmptyRelativePositionRecord)
                {
                    Zeroes(12); // one relative-position vector record
                    Zeroes(21); // DX11 relative-position vector trailer
                }
                else
                {
                    U32(0); // empty-record size preamble
                    U32(0); // raw position byte length
                    U32(relativeTupleCount); // tuple count
                    Zeroes(checked((int)relativeTupleCount * 4));
                    U32(relativeUnknownValueCount); // trailing unknown-value count
                    Zeroes(checked((int)relativeUnknownValueCount * 4));
                    U32(0); // empty-record trailer
                }
            }
            else
                U32(0); // absent relative-position trailer
            Zeroes(36);
        }
        void NewVertexList()
        {
            U32(0); U32(0); // new-list preamble
            U32(3);          // vertex count
            U32(0);          // MESH2E pre-ReadVertexList word
            U32(0); U32(0);  // MESHA9 vertex-list body header
            U32(1);          // descriptor count
            bytes.Add(0);    // position semantic
            bytes.Add(3);    // vec3float (12 bytes)
            bytes.Add(0);    // packed offset
            Zeroes(6);       // descriptor trailer
            for (int value = 1; value <= 36; value++) bytes.Add((byte)value); // raw DX11 vertex payload
            U32(0);          // new-list trailer
        }
        void NewIndexList()
        {
            U32(0); U32(0);  // unknown words
            U32(3);          // index count
            U32(0);          // payload preamble
            Zeroes(6);       // raw 16-bit index payload
        }
        void Reference(ushort id, int trailerBytes)
        {
            bytes.Add(0xC0);
            bytes.Add(0);
            U16(id);
            Zeroes(trailerBytes);
        }

        bytes.AddRange(Encoding.ASCII.GetBytes("HSEM"));
        U32(0xAF);
        U32(includeReferencePart ? 2u : 1u);

        U32(0); // part 0 leading unknown
        U32(1); // one vertex-list slot
        NewVertexList(); // generated ID 5
        U32(0); // unknown before index list
        NewIndexList(); // generated ID 6
        DrawTail();

        secondVertexReferenceIdOffset = -1;
        if (includeReferencePart)
        {
            U32(0); // part 1 leading unknown
            U32(1); // one vertex-list slot
            secondVertexReferenceIdOffset = bytes.Count + 2;
            Reference(5, 8); // 12-byte vertex-list reference
            U32(0); // unknown before index list
            Reference(6, 4); // 8-byte index-list reference
            DrawTail();
        }
        return bytes.ToArray();
    }

    byte[] legacyDx11MeshAf = BuildLegacyDx11MeshAf(
        includeReferencePart: true, out int legacyVertexReferenceIdOffset);
    TtGamesDx11MeshAfSummary legacyDx11Summary =
        new TtGamesDx11MeshAfReader().Read(legacyDx11MeshAf, 0);
    Check("Legacy DX11 MESH 0xAF reader inventories a new vertex stream and raw index list",
        legacyDx11Summary.Version == 0xAF &&
        legacyDx11Summary.PartCount == 2 &&
        legacyDx11Summary.VertexLists.Count == 1 &&
        legacyDx11Summary.VertexLists.Single().Id == 5 &&
        legacyDx11Summary.VertexLists.Single().VertexCount == 3 &&
        legacyDx11Summary.VertexLists.Single().Stride == 12 &&
        legacyDx11Summary.VertexLists.Single().DataLength == 36 &&
        legacyDx11MeshAf.AsSpan(checked((int)legacyDx11Summary.VertexLists.Single().DataOffset), 36)[0] == 1 &&
        legacyDx11MeshAf.AsSpan(checked((int)legacyDx11Summary.VertexLists.Single().DataOffset), 36)[35] == 36 &&
        legacyDx11Summary.IndexLists.Count == 1 &&
        legacyDx11Summary.IndexLists.Single().Id == 6 &&
        legacyDx11Summary.IndexLists.Single().IndexCount == 3 &&
        legacyDx11Summary.IndexLists.Single().DataLength == 6);
    Check("MESH 0xAF vertex descriptors expose semantic and type names for diagnostics",
        legacyDx11Summary.VertexLists.Single().Attributes.Single().SemanticName == "position" &&
        legacyDx11Summary.VertexLists.Single().Attributes.Single().TypeName == "vec3float");
    Check("Legacy DX11 MESH 0xAF reader resolves backward shared-list references across parts",
        legacyDx11Summary.Parts[0].VertexListIds.SequenceEqual(new[] { 5 }) &&
        legacyDx11Summary.Parts[0].IndexListId == 6 &&
        legacyDx11Summary.Parts[1].VertexListIds.SequenceEqual(new[] { 5 }) &&
        legacyDx11Summary.Parts[1].IndexListId == 6 &&
        legacyDx11Summary.FinalReferenceCounter == 11 &&
        legacyDx11Summary.ParsedEndOffset == legacyDx11MeshAf.Length);

    byte[] missingLegacyReference = legacyDx11MeshAf.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(
        missingLegacyReference.AsSpan(legacyVertexReferenceIdOffset, 2), 99);
    bool missingLegacyReferenceRejected = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(missingLegacyReference, 0); }
    catch (InvalidDataException ex) when (ex.Message.Contains("unknown or forward ID", StringComparison.OrdinalIgnoreCase))
    { missingLegacyReferenceRejected = true; }
    Check("Legacy DX11 MESH 0xAF reader rejects missing and forward vertex-list references",
        missingLegacyReferenceRejected);

    byte[] oversizedLegacyReference = legacyDx11MeshAf.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(
        oversizedLegacyReference.AsSpan(legacyVertexReferenceIdOffset, 2), ushort.MaxValue);
    bool oversizedLegacyReferenceRejected = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(oversizedLegacyReference, 0); }
    catch (InvalidDataException ex) when (ex.Message.Contains("signed 16-bit", StringComparison.OrdinalIgnoreCase))
    { oversizedLegacyReferenceRejected = true; }
    Check("Legacy DX11 MESH 0xAF reader enforces the positive signed 16-bit reference-ID range",
        oversizedLegacyReferenceRejected);

    byte[] invalidLegacyIndexRange = legacyDx11MeshAf.ToArray();
    int legacyDrawIndexOffset = checked((int)(
        legacyDx11Summary.IndexLists.Single().DataOffset +
        legacyDx11Summary.IndexLists.Single().DataLength));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        invalidLegacyIndexRange.AsSpan(legacyDrawIndexOffset, 4), 2);
    bool invalidLegacyIndexRangeRejected = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(invalidLegacyIndexRange, 0); }
    catch (InvalidDataException ex) when (ex.Message.Contains("index range", StringComparison.OrdinalIgnoreCase))
    { invalidLegacyIndexRangeRejected = true; }
    Check("Legacy DX11 MESH 0xAF reader rejects draw index ranges outside the referenced list",
        invalidLegacyIndexRangeRejected);

    bool truncatedLegacyMeshRejected = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(legacyDx11MeshAf.AsSpan(0, legacyDx11MeshAf.Length - 1), 0); }
    catch (InvalidDataException) { truncatedLegacyMeshRejected = true; }
    Check("Legacy DX11 MESH 0xAF reader rejects truncated per-part trailing data",
        truncatedLegacyMeshRejected);

    bool legacyMeshCancelled = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(legacyDx11MeshAf, 0,
        cancellationToken: new CancellationToken(true)); }
    catch (OperationCanceledException) { legacyMeshCancelled = true; }
    Check("Legacy DX11 MESH 0xAF reader honors pre-cancellation", legacyMeshCancelled);

    byte[] legacyRelativePositionMesh = BuildLegacyDx11MeshAf(
        includeReferencePart: false, out _, includeRelativePositionList: true);
    TtGamesDx11MeshAfSummary legacyRelativeSummary =
        new TtGamesDx11MeshAfReader().Read(legacyRelativePositionMesh, 0);
    Check("Legacy DX11 MESH 0xAF relative-position parser consumes the sentinel table and bounded records",
        legacyRelativeSummary.Parts.Single().RelativePositionListCount == 1 &&
        legacyRelativeSummary.Parts.Single().RelativePositionLength > 0 &&
        legacyRelativeSummary.FinalReferenceCounter == 11 &&
        legacyRelativeSummary.ParsedEndOffset == legacyRelativePositionMesh.Length);



    byte[] legacyNonEmptyRelativeMesh = BuildLegacyDx11MeshAf(
        includeReferencePart: false, out _, includeRelativePositionList: true,
        includeNonEmptyRelativePositionRecord: true);
    TtGamesDx11MeshAfSummary legacyNonEmptyRelativeSummary =
        new TtGamesDx11MeshAfReader().Read(legacyNonEmptyRelativeMesh, 0);
    Check("Legacy DX11 MESH 0xAF reader traverses non-empty relative-position vector records",
        legacyNonEmptyRelativeSummary.Parts.Single().RelativePositionListCount == 1 &&
        legacyNonEmptyRelativeSummary.Parts.Single().RelativePositionLength == 49 &&
        legacyNonEmptyRelativeSummary.FinalReferenceCounter == 11 &&
        legacyNonEmptyRelativeSummary.ParsedEndOffset == legacyNonEmptyRelativeMesh.Length);

    byte[] legacyRelativeAuxiliaryDataMesh = BuildLegacyDx11MeshAf(
        includeReferencePart: false, out _, includeRelativePositionList: true,
        relativeTupleCount: 1, relativeUnknownValueCount: 2);
    TtGamesDx11MeshAfSummary legacyRelativeAuxiliaryDataSummary =
        new TtGamesDx11MeshAfReader().Read(legacyRelativeAuxiliaryDataMesh, 0);
    Check("Legacy DX11 MESH 0xAF consumes relative-position tuple and trailing unknown-value arrays",
        legacyRelativeAuxiliaryDataSummary.Parts.Single().RelativePositionLength == 48 &&
        legacyRelativeAuxiliaryDataSummary.FinalReferenceCounter == 12 &&
        legacyRelativeAuxiliaryDataSummary.ParsedEndOffset == legacyRelativeAuxiliaryDataMesh.Length);

    byte[] legacyOversizedRelativeUnknownArray = legacyRelativeAuxiliaryDataMesh.ToArray();
    int legacyUnknownCountOffset = checked((int)(
        legacyRelativeAuxiliaryDataSummary.Parts.Single().RelativePositionOffset + 32));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        legacyOversizedRelativeUnknownArray.AsSpan(legacyUnknownCountOffset, 4),
        TtGamesDx11MeshAfReader.MaximumRelativeRecordCount + 1u);
    bool legacyUnknownCountRejected = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(legacyOversizedRelativeUnknownArray, 0); }
    catch (InvalidDataException) { legacyUnknownCountRejected = true; }
    Check("Legacy DX11 MESH 0xAF bounds the trailing relative-position unknown-value array",
        legacyUnknownCountRejected);

    byte[] BuildNxgMeshAf(bool includeReferencePart, out int secondVertexReferenceIdOffset, bool includeRelativePositionList = false, bool includeNonEmptyRelativePositionRecord = false, byte[]? opaqueByteRegion = null)
    {
        var bytes = new List<byte>();
        void U32(uint value)
        {
            Span<byte> encoded = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(encoded, value);
            bytes.AddRange(encoded.ToArray());
        }
        void U16(ushort value)
        {
            Span<byte> encoded = stackalloc byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(encoded, value);
            bytes.AddRange(encoded.ToArray());
        }
        void Zeroes(int count)
        {
            for (int i = 0; i < count; i++) bytes.Add(0);
        }
        void DrawTail()
        {
            U32(0); // index offset
            U32(3); // index count
            U32(0); // part-level vertex offset; use per-list byte offsets
            U16(0); // required zero
            U32(2); // draw two vertices from effective vertex offset 1
            U32(0); // unknown word
            U32((uint)(opaqueByteRegion?.Length ?? 0)); // opaque byte-region length
            if (opaqueByteRegion is not null) bytes.AddRange(opaqueByteRegion);
            U32(includeRelativePositionList ? 1u : 0u);
            if (includeRelativePositionList)
            {
                U32(0); // relative-position header
                U32(0); // list-table sentinel
                U32(0); // list preamble
                U32(includeNonEmptyRelativePositionRecord ? 1u : 0u); // record count
                if (includeNonEmptyRelativePositionRecord)
                {
                    U32(0); // vector preamble
                    Zeroes(12); // one vector record
                    Zeroes(12); // three-word vector trailer
                }
                else
                {
                    U32(0); // empty-record preamble
                    U32(0); // raw position byte length
                    U32(0); // tuple preamble
                    U32(0); // tuple count
                }
            }
            U32(0); // NXG post-relative-position word
            Zeroes(36);
        }
        void NewVertexList()
        {
            U32(0); U32(0); // new-list unknown words
            U32(3);          // vertex count
            U32(1);          // NXG descriptor count follows vertex count directly
            bytes.Add(0);    // position semantic
            bytes.Add(3);    // vec3float (12 bytes)
            bytes.Add(0);    // packed offset
            for (int value = 0x41; value < 0x41 + 36; value++) bytes.Add((byte)value); // raw NXG vertex payload
            U32(12);         // per-list byte offset -> one vertex
        }
        void NewIndexList()
        {
            U32(0); U32(0);  // unknown words
            U32(3);          // index count
            U32(0);          // payload preamble
            Zeroes(6);       // raw 16-bit index payload
        }
        void VertexReference(ushort id, uint byteOffset)
        {
            bytes.Add(0xC0);
            bytes.Add(0);
            U16(id);
            U32(0);          // reference unknown word
            U32(byteOffset); // per-list byte offset
        }
        void IndexReference(ushort id)
        {
            bytes.Add(0xC0);
            bytes.Add(0);
            U16(id);
            U32(0); // reference unknown word
        }

        bytes.AddRange(Encoding.ASCII.GetBytes("HSEM"));
        U32(0xAF);
        U32(includeReferencePart ? 2u : 1u);

        U32(0); // part 0 leading unknown
        U32(1); // one vertex-list slot
        NewVertexList(); // generated ID 5
        U32(0); // unknown before index list
        NewIndexList(); // generated ID 6
        DrawTail();

        secondVertexReferenceIdOffset = -1;
        if (includeReferencePart)
        {
            U32(0); // part 1 leading unknown
            U32(1); // one vertex-list slot
            secondVertexReferenceIdOffset = bytes.Count + 2;
            VertexReference(5, 12);
            U32(0); // unknown before index list
            IndexReference(6);
            DrawTail();
        }
        return bytes.ToArray();
    }

    byte[] nxgMeshAf = BuildNxgMeshAf(
        includeReferencePart: true, out int nxgVertexReferenceIdOffset);
    TtGamesNxgMeshAfSummary nxgMeshAfSummary =
        new TtGamesNxgMeshAfReader().Read(nxgMeshAf, 0);
    Check("NXG MESH 0xAF reader inventories raw vertex/index payloads and per-list offsets",
        nxgMeshAfSummary.Version == 0xAF &&
        nxgMeshAfSummary.VertexLists.Single().Id == 5 &&
        nxgMeshAfSummary.VertexLists.Single().Stride == 12 &&
        nxgMeshAfSummary.VertexLists.Single().DataLength == 36 &&
        nxgMeshAf.AsSpan(checked((int)nxgMeshAfSummary.VertexLists.Single().DataOffset), 36)[0] == 0x41 &&
        nxgMeshAf.AsSpan(checked((int)nxgMeshAfSummary.VertexLists.Single().DataOffset), 36)[35] == 0x64 &&
        nxgMeshAfSummary.IndexLists.Single().Id == 6 &&
        nxgMeshAfSummary.IndexLists.Single().IndexCount == 3 &&
        nxgMeshAfSummary.IndexLists.Single().DataLength == 6);
    Check("NXG MESH 0xAF reader resolves shared lists and derives per-stream vertex offsets",
        nxgMeshAfSummary.Parts.Count == 2 &&
        nxgMeshAfSummary.Parts.All(part => part.VertexLists.Single().Id == 5) &&
        nxgMeshAfSummary.Parts.All(part => part.VertexLists.Single().RawByteOffset == 12) &&
        nxgMeshAfSummary.Parts.All(part => part.VertexLists.Single().EffectiveVertexOffset == 1) &&
        nxgMeshAfSummary.Parts.All(part => part.IndexListId == 6) &&
        nxgMeshAfSummary.FinalReferenceCounter == 11 &&
        nxgMeshAfSummary.ParsedEndOffset == nxgMeshAf.Length);

    bool dx11RejectedNxgLayout = false;
    try { _ = new TtGamesDx11MeshAfReader().Read(nxgMeshAf, 0); }
    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
    {
        dx11RejectedNxgLayout = true;
    }
    Check("DX11 MESH 0xAF reader rejects the distinct NXG vertex-list body layout",
        dx11RejectedNxgLayout &&
        nxgMeshAfSummary.Parts[0].VertexLists.Single().EffectiveVertexOffset == 1);


    byte[] dx11OpaqueByteRegion = [0xDE, 0xAD, 0xBE, 0xEF];
    byte[] nxgOpaqueByteRegion = [0xBA, 0xAD, 0xF0, 0x0D];
    byte[] dx11RawExportMesh = BuildLegacyDx11MeshAf(
        includeReferencePart: false, out _, opaqueByteRegion: dx11OpaqueByteRegion);
    byte[] nxgRawExportMesh = BuildNxgMeshAf(
        includeReferencePart: false, out _, opaqueByteRegion: nxgOpaqueByteRegion);
    byte[] combinedRawPayloadSource = new byte[
        dx11RawExportMesh.Length + nxgRawExportMesh.Length + legacyRelativeAuxiliaryDataMesh.Length];
    dx11RawExportMesh.CopyTo(combinedRawPayloadSource, 0);
    nxgRawExportMesh.CopyTo(combinedRawPayloadSource, dx11RawExportMesh.Length);
    legacyRelativeAuxiliaryDataMesh.CopyTo(
        combinedRawPayloadSource, dx11RawExportMesh.Length + nxgRawExportMesh.Length);
    int nxgCombinedMarkerOffset = dx11RawExportMesh.Length;
    int relativeCombinedMarkerOffset = dx11RawExportMesh.Length + nxgRawExportMesh.Length;
    TtGamesDx11MeshAfSummary combinedDx11Summary =
        new TtGamesDx11MeshAfReader().Read(combinedRawPayloadSource, 0);
    TtGamesNxgMeshAfSummary combinedNxgSummary =
        new TtGamesNxgMeshAfReader().Read(combinedRawPayloadSource, nxgCombinedMarkerOffset);
    TtGamesDx11MeshAfSummary combinedRelativeDx11Summary =
        new TtGamesDx11MeshAfReader().Read(combinedRawPayloadSource, relativeCombinedMarkerOffset);
    Check("DX11 MESH 0xAF reader retains opaque per-part byte-region offsets and exact lengths",
        combinedDx11Summary.Parts.Single().UnknownByteRegionLength == dx11OpaqueByteRegion.Length &&
        combinedRawPayloadSource.AsSpan(
            checked((int)combinedDx11Summary.Parts.Single().UnknownByteRegionOffset),
            checked((int)combinedDx11Summary.Parts.Single().UnknownByteRegionLength))
            .SequenceEqual(dx11OpaqueByteRegion));
    Check("NXG MESH 0xAF reader retains opaque per-part byte-region offsets and exact lengths",
        combinedNxgSummary.Parts.Single().UnknownByteRegionLength == nxgOpaqueByteRegion.Length &&
        combinedRawPayloadSource.AsSpan(
            checked((int)combinedNxgSummary.Parts.Single().UnknownByteRegionOffset),
            checked((int)combinedNxgSummary.Parts.Single().UnknownByteRegionLength))
            .SequenceEqual(nxgOpaqueByteRegion));

    string rawExportSourcePath = Path.Combine(temp, "mesh-af-raw-export.ghg");
    string rawExportZipPath = Path.Combine(temp, "mesh-af-raw-export.zip");
    File.WriteAllBytes(rawExportSourcePath, combinedRawPayloadSource);
    var rawExportInventory = new TtGamesGhGChunkInventory(
        Path.GetFileName(rawExportSourcePath),
        combinedRawPayloadSource.LongLength,
        Convert.ToHexString(SHA256.HashData(combinedRawPayloadSource)),
        Array.Empty<long>(), Array.Empty<uint>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<string>())
    {
        LegacyDx11MeshAfBlocks =
        [
            new TtGamesLegacyDx11MeshAfObservation(0, combinedDx11Summary, null),
            new TtGamesLegacyDx11MeshAfObservation(
                relativeCombinedMarkerOffset, combinedRelativeDx11Summary, null)
        ],
        NxgMeshAfBlocks =
        [
            new TtGamesNxgMeshAfObservation(nxgCombinedMarkerOffset, combinedNxgSummary, null)
        ]
    };
    TtGamesRawPayloadExportSummary rawExportSummary =
        TtGamesMeshAfRawPayloadExporter.Export(
            rawExportSourcePath, rawExportInventory, rawExportZipPath);
    using (ZipArchive rawExportArchive = ZipFile.OpenRead(rawExportZipPath))
    {
        string dx11VertexEntryName = "dx11-mesh-af-0-vertex-list-00005.bin";
        string nxgVertexEntryName =
            $"nxg-mesh-af-{nxgCombinedMarkerOffset:X}-vertex-list-00005.bin";
        string relativeEntryName =
            $"dx11-mesh-af-{relativeCombinedMarkerOffset:X}-part-00000-relative-position.bin";
        string dx11OpaqueEntryName = "dx11-mesh-af-0-part-00000-opaque-byte-region.bin";
        string nxgOpaqueEntryName =
            $"nxg-mesh-af-{nxgCombinedMarkerOffset:X}-part-00000-opaque-byte-region.bin";
        using var dx11EntryStream = rawExportArchive.GetEntry(dx11VertexEntryName)!.Open();
        using var dx11EntryBytes = new MemoryStream();
        dx11EntryStream.CopyTo(dx11EntryBytes);
        using var nxgEntryStream = rawExportArchive.GetEntry(nxgVertexEntryName)!.Open();
        using var nxgEntryBytes = new MemoryStream();
        nxgEntryStream.CopyTo(nxgEntryBytes);
        using var relativeEntryStream = rawExportArchive.GetEntry(relativeEntryName)!.Open();
        using var relativeEntryBytes = new MemoryStream();
        relativeEntryStream.CopyTo(relativeEntryBytes);
        using var dx11OpaqueStream = rawExportArchive.GetEntry(dx11OpaqueEntryName)!.Open();
        using var dx11OpaqueBytes = new MemoryStream();
        dx11OpaqueStream.CopyTo(dx11OpaqueBytes);
        using var nxgOpaqueStream = rawExportArchive.GetEntry(nxgOpaqueEntryName)!.Open();
        using var nxgOpaqueBytes = new MemoryStream();
        nxgOpaqueStream.CopyTo(nxgOpaqueBytes);
        using var manifestStream = rawExportArchive.GetEntry("manifest.json")!.Open();
        using var manifestReader = new StreamReader(manifestStream);
        string manifestJson = manifestReader.ReadToEnd();
        Check("TT Games raw-payload exporter archives exact DX11, NXG and relative-position byte ranges",
            rawExportSummary.PayloadCount == 9 &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == dx11VertexEntryName).MarkerOffset == 0 &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == dx11VertexEntryName).ElementCount == 3 &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == dx11VertexEntryName).Stride == 12 &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == nxgVertexEntryName).MarkerOffset == nxgCombinedMarkerOffset &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == nxgVertexEntryName).ElementCount == 3 &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == nxgVertexEntryName).Stride == 12 &&
            dx11EntryBytes.ToArray().AsSpan().SequenceEqual(
                combinedRawPayloadSource.AsSpan(
                    checked((int)combinedDx11Summary.VertexLists.Single().DataOffset), 36)) &&
            nxgEntryBytes.ToArray().AsSpan().SequenceEqual(
                combinedRawPayloadSource.AsSpan(
                    checked((int)combinedNxgSummary.VertexLists.Single().DataOffset), 36)) &&
            relativeEntryBytes.ToArray().AsSpan().SequenceEqual(
                combinedRawPayloadSource.AsSpan(
                    checked((int)combinedRelativeDx11Summary.Parts.Single().RelativePositionOffset),
                    checked((int)combinedRelativeDx11Summary.Parts.Single().RelativePositionLength))) &&
            dx11OpaqueBytes.ToArray().SequenceEqual(dx11OpaqueByteRegion) &&
            nxgOpaqueBytes.ToArray().SequenceEqual(nxgOpaqueByteRegion) &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == dx11OpaqueEntryName).SourceOffset ==
                combinedDx11Summary.Parts.Single().UnknownByteRegionOffset &&
            rawExportSummary.Payloads.Single(payload => payload.ArchiveEntry == nxgOpaqueEntryName).SourceOffset ==
                combinedNxgSummary.Parts.Single().UnknownByteRegionOffset &&
            manifestJson.Contains("opaque-part-byte-region", StringComparison.Ordinal) &&
            manifestJson.Contains("ttgames-mesh-raw-payloads.v1", StringComparison.Ordinal) &&
            manifestJson.Contains("No vertex/index decoding", StringComparison.Ordinal));
    }

    string changedSourceDirectory = Path.Combine(temp, "changed-source");
    Directory.CreateDirectory(changedSourceDirectory);
    string changedRawExportSourcePath =
        Path.Combine(changedSourceDirectory, Path.GetFileName(rawExportSourcePath));
    byte[] changedRawExportSource = combinedRawPayloadSource.ToArray();
    changedRawExportSource[0] ^= 0xFF;
    File.WriteAllBytes(changedRawExportSourcePath, changedRawExportSource);
    string changedRawExportPath = Path.Combine(temp, "changed-source-export.zip");
    bool rawExportSourceHashRejected = false;
    try
    {
        _ = TtGamesMeshAfRawPayloadExporter.Export(
            changedRawExportSourcePath, rawExportInventory, changedRawExportPath);
    }
    catch (InvalidDataException) { rawExportSourceHashRejected = true; }
    Check("TT Games raw-payload exporter rejects source bytes changed after inventory",
        rawExportSourceHashRejected && !File.Exists(changedRawExportPath));

    TtGamesDx11MeshAfSummary outOfRangeRawSummary = combinedDx11Summary with
    {
        VertexLists = combinedDx11Summary.VertexLists
            .Select(list => list with { DataOffset = long.MaxValue }).ToArray()
    };
    var outOfRangeRawInventory = rawExportInventory with
    {
        LegacyDx11MeshAfBlocks =
        [
            new TtGamesLegacyDx11MeshAfObservation(0, outOfRangeRawSummary, null)
        ],
        NxgMeshAfBlocks = Array.Empty<TtGamesNxgMeshAfObservation>()
    };
    string outOfRangeRawExportPath = Path.Combine(temp, "out-of-range-raw-export.zip");
    bool rawExportOutOfRangeRejected = false;
    try
    {
        _ = TtGamesMeshAfRawPayloadExporter.Export(
            rawExportSourcePath, outOfRangeRawInventory, outOfRangeRawExportPath);
    }
    catch (InvalidDataException) { rawExportOutOfRangeRejected = true; }
    Check("TT Games raw-payload exporter rejects ranges outside the hashed source",
        rawExportOutOfRangeRejected && !File.Exists(outOfRangeRawExportPath));

    using (var rawExportCancellation = new CancellationTokenSource())
    {
        rawExportCancellation.Cancel();
        string cancelledRawExportPath = Path.Combine(temp, "cancelled-raw-export.zip");
        bool rawExportCancelled = false;
        try
        {
            _ = TtGamesMeshAfRawPayloadExporter.Export(
                rawExportSourcePath, rawExportInventory, cancelledRawExportPath,
                rawExportCancellation.Token);
        }
        catch (OperationCanceledException) { rawExportCancelled = true; }
        Check("TT Games raw-payload exporter honors pre-cancellation without publishing output",
            rawExportCancelled && !File.Exists(cancelledRawExportPath));
    }


    byte[] dx11PositionPayload = new byte[24];
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(0, 4), BitConverter.SingleToInt32Bits(1.25f));
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(4, 4), BitConverter.SingleToInt32Bits(-2.5f));
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(8, 4), BitConverter.SingleToInt32Bits(3.75f));
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(12, 4), BitConverter.SingleToInt32Bits(4.5f));
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(16, 4), BitConverter.SingleToInt32Bits(5.25f));
    BinaryPrimitives.WriteInt32LittleEndian(dx11PositionPayload.AsSpan(20, 4), BitConverter.SingleToInt32Bits(-6.0f));
    var dx11PositionList = new TtGamesDx11MeshAfVertexList(
        9, 2, 12, 0, 24, [new TtGamesMeshAfVertexAttribute(0, 3, 0, 12)]);
    TtGamesMeshAfPositionList decodedDx11Positions =
        TtGamesMeshAfPositionDecoder.DecodeDx11(dx11PositionPayload, dx11PositionList);
    Check("DX11 position-only decoder reads little-endian vec3float without altering source coordinates",
        decodedDx11Positions.Parser == "LegacyDX11MESHAF" &&
        decodedDx11Positions.ByteOrder == "little" &&
        decodedDx11Positions.Positions.Count == 2 &&
        decodedDx11Positions.Positions[0].X == 1.25f &&
        decodedDx11Positions.Positions[0].Y == -2.5f &&
        decodedDx11Positions.Positions[0].Z == 3.75f &&
        decodedDx11Positions.Positions[1].X == 4.5f &&
        decodedDx11Positions.Positions[1].Y == 5.25f &&
        decodedDx11Positions.Positions[1].Z == -6.0f);

    byte[] nxgPositionPayload = new byte[24];
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(0, 4), BitConverter.SingleToInt32Bits(-10.5f));
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(4, 4), BitConverter.SingleToInt32Bits(11.25f));
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(8, 4), BitConverter.SingleToInt32Bits(12.0f));
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(12, 4), BitConverter.SingleToInt32Bits(13.5f));
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(16, 4), BitConverter.SingleToInt32Bits(-14.25f));
    BinaryPrimitives.WriteInt32BigEndian(nxgPositionPayload.AsSpan(20, 4), BitConverter.SingleToInt32Bits(15.75f));
    var nxgPositionList = new TtGamesNxgMeshAfVertexList(
        12, 2, 12, 0, 24, [new TtGamesMeshAfVertexAttribute(0, 3, 0, 12)]);
    TtGamesMeshAfPositionList decodedNxgPositions =
        TtGamesMeshAfPositionDecoder.DecodeNxg(nxgPositionPayload, nxgPositionList);
    Check("NXG position-only decoder reads big-endian vec3float without altering source coordinates",
        decodedNxgPositions.Parser == "NXGMESHAF" &&
        decodedNxgPositions.ByteOrder == "big" &&
        decodedNxgPositions.Positions.Count == 2 &&
        decodedNxgPositions.Positions[0].X == -10.5f &&
        decodedNxgPositions.Positions[0].Y == 11.25f &&
        decodedNxgPositions.Positions[0].Z == 12.0f &&
        decodedNxgPositions.Positions[1].X == 13.5f &&
        decodedNxgPositions.Positions[1].Y == -14.25f &&
        decodedNxgPositions.Positions[1].Z == 15.75f);

    byte[] paddedPositionPayload = new byte[36];
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(8, 4), BitConverter.SingleToInt32Bits(2.0f));
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(12, 4), BitConverter.SingleToInt32Bits(4.0f));
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(16, 4), BitConverter.SingleToInt32Bits(6.0f));
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(24, 4), BitConverter.SingleToInt32Bits(8.0f));
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(28, 4), BitConverter.SingleToInt32Bits(10.0f));
    BinaryPrimitives.WriteInt32LittleEndian(paddedPositionPayload.AsSpan(32, 4), BitConverter.SingleToInt32Bits(12.0f));
    var paddedPositionList = new TtGamesDx11MeshAfVertexList(
        13, 2, 16, 4, 32, [new TtGamesMeshAfVertexAttribute(0, 3, 4, 12)]);
    TtGamesMeshAfPositionList decodedPaddedPositions =
        TtGamesMeshAfPositionDecoder.DecodeDx11(paddedPositionPayload, paddedPositionList);
    Check("MESH 0xAF position-only decoder honors nonzero source and attribute offsets",
        decodedPaddedPositions.Positions[0].X == 2.0f &&
        decodedPaddedPositions.Positions[0].Y == 4.0f &&
        decodedPaddedPositions.Positions[0].Z == 6.0f &&
        decodedPaddedPositions.Positions[1].X == 8.0f &&
        decodedPaddedPositions.Positions[1].Y == 10.0f &&
        decodedPaddedPositions.Positions[1].Z == 12.0f);

    bool unsupportedPositionTypeRejected = false;
    try
    {
        _ = TtGamesMeshAfPositionDecoder.DecodeDx11(
            dx11PositionPayload,
            dx11PositionList with
            {
                Attributes = [new TtGamesMeshAfVertexAttribute(0, 5, 0, 4)]
            });
    }
    catch (NotSupportedException) { unsupportedPositionTypeRejected = true; }
    Check("MESH 0xAF position-only decoder refuses unverified half-float position conversion",
        unsupportedPositionTypeRejected);

    bool shortPositionPayloadRejected = false;
    try
    {
        _ = TtGamesMeshAfPositionDecoder.DecodeDx11(
            dx11PositionPayload,
            dx11PositionList with { DataLength = 20 });
    }
    catch (InvalidDataException) { shortPositionPayloadRejected = true; }
    Check("MESH 0xAF position-only decoder rejects inconsistent vertex payload lengths",
        shortPositionPayloadRejected);

    using (var positionDecodeCancellation = new CancellationTokenSource())
    {
        positionDecodeCancellation.Cancel();
        bool positionDecodeCancelled = false;
        try
        {
            _ = TtGamesMeshAfPositionDecoder.DecodeDx11(
                dx11PositionPayload, dx11PositionList, positionDecodeCancellation.Token);
        }
        catch (OperationCanceledException) { positionDecodeCancelled = true; }
        Check("MESH 0xAF position-only decoder honors pre-cancellation",
            positionDecodeCancelled);
    }


    byte[] dx11IndexPayload = [0x34, 0x12, 0x78, 0x56, 0xFF, 0xFF];
    var dx11IndexList = new TtGamesDx11MeshAfIndexList(4, 3, 0, 6);
    TtGamesMeshAfDecodedIndexList decodedDx11Indices =
        TtGamesMeshAfIndexDecoder.DecodeDx11(dx11IndexPayload, dx11IndexList);
    Check("DX11 index decoder reads raw 16-bit indices little-endian without applying a base vertex",
        decodedDx11Indices.Parser == "LegacyDX11MESHAF" &&
        decodedDx11Indices.ByteOrder == "little" &&
        decodedDx11Indices.Indices.SequenceEqual(new ushort[] { 0x1234, 0x5678, 0xFFFF }));

    byte[] nxgIndexPayload = [0x12, 0x34, 0x56, 0x78, 0xFF, 0xFF];
    var nxgIndexList = new TtGamesNxgMeshAfIndexList(7, 3, 0, 6);
    TtGamesMeshAfDecodedIndexList decodedNxgIndices =
        TtGamesMeshAfIndexDecoder.DecodeNxg(nxgIndexPayload, nxgIndexList);
    Check("NXG index decoder reads raw 16-bit indices big-endian without applying a base vertex",
        decodedNxgIndices.Parser == "NXGMESHAF" &&
        decodedNxgIndices.ByteOrder == "big" &&
        decodedNxgIndices.Indices.SequenceEqual(new ushort[] { 0x1234, 0x5678, 0xFFFF }));

    bool shortIndexPayloadRejected = false;
    try
    {
        _ = TtGamesMeshAfIndexDecoder.DecodeDx11(
            dx11IndexPayload, dx11IndexList with { DataLength = 4 });
    }
    catch (InvalidDataException) { shortIndexPayloadRejected = true; }
    Check("MESH 0xAF index decoder rejects inconsistent 16-bit payload lengths",
        shortIndexPayloadRejected);

    using (var indexDecodeCancellation = new CancellationTokenSource())
    {
        indexDecodeCancellation.Cancel();
        bool indexDecodeCancelled = false;
        try
        {
            _ = TtGamesMeshAfIndexDecoder.DecodeNxg(
                nxgIndexPayload, nxgIndexList, indexDecodeCancellation.Token);
        }
        catch (OperationCanceledException) { indexDecodeCancelled = true; }
        Check("MESH 0xAF index decoder honors pre-cancellation",
            indexDecodeCancelled);
    }


    byte[] dx11PartIndexBytes = [0x0A, 0x00, 0x14, 0x00, 0x1E, 0x00, 0x28, 0x00];
    var dx11PartIndexList = new TtGamesDx11MeshAfIndexList(5, 4, 0, 8);
    var dx11PartForIndexWindow = new TtGamesDx11MeshAfPart(
        2, 0, Array.Empty<int>(), 5, 1, 2, 17, 3, 0, 0, 0, 0, 0);
    var dx11IndexWindowSummary = new TtGamesDx11MeshAfSummary(
        0, 0xAF, 1,
        Array.Empty<TtGamesDx11MeshAfVertexList>(),
        [dx11PartIndexList],
        [dx11PartForIndexWindow],
        5, 7, 8, Array.Empty<string>());
    TtGamesMeshAfPartIndexWindow dx11PartWindow =
        TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
            dx11PartIndexBytes, dx11IndexWindowSummary, dx11PartForIndexWindow);
    Check("DX11 part index-window decoder slices the draw range and preserves the vertex-offset hint",
        dx11PartWindow.FirstIndex == 1 &&
        dx11PartWindow.IndexCount == 2 &&
        dx11PartWindow.VertexOffsetHint == 17 &&
        dx11PartWindow.VertexCount == 3 &&
        dx11PartWindow.RawIndices.SequenceEqual(new ushort[] { 20, 30 }));

    byte[] nxgPartIndexBytes = [0x00, 0x0A, 0x00, 0x14, 0x00, 0x1E, 0x00, 0x28];
    var nxgPartIndexList = new TtGamesNxgMeshAfIndexList(8, 4, 0, 8);
    var nxgPartForIndexWindow = new TtGamesNxgMeshAfPart(
        1, 0, Array.Empty<TtGamesNxgMeshAfVertexListReference>(),
        8, 2, 1, 23, 3, 0, 0, 0, 0, 0);
    var nxgIndexWindowSummary = new TtGamesNxgMeshAfSummary(
        0, 0xAF, 1,
        Array.Empty<TtGamesNxgMeshAfVertexList>(),
        [nxgPartIndexList],
        [nxgPartForIndexWindow],
        5, 7, 8, Array.Empty<string>());
    TtGamesMeshAfPartIndexWindow nxgPartWindow =
        TtGamesMeshAfIndexDecoder.DecodeNxgPartWindow(
            nxgPartIndexBytes, nxgIndexWindowSummary, nxgPartForIndexWindow);
    Check("NXG part index-window decoder slices the draw range and preserves the vertex-offset hint",
        nxgPartWindow.FirstIndex == 2 &&
        nxgPartWindow.IndexCount == 1 &&
        nxgPartWindow.VertexOffsetHint == 23 &&
        nxgPartWindow.VertexCount == 3 &&
        nxgPartWindow.RawIndices.SequenceEqual(new ushort[] { 30 }));

    var invalidDx11PartIndexWindow = dx11PartForIndexWindow with
    {
        IndexOffset = 3,
        IndexCount = 2
    };
    bool partIndexWindowOutOfRangeRejected = false;
    try
    {
        _ = TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
            dx11PartIndexBytes, dx11IndexWindowSummary, invalidDx11PartIndexWindow);
    }
    catch (InvalidDataException) { partIndexWindowOutOfRangeRejected = true; }
    Check("MESH 0xAF part index-window decoder rejects draw ranges beyond the referenced index list",
        partIndexWindowOutOfRangeRejected);

    byte[] dx11PartCandidateSource = new byte[56];
    float[] dx11CandidateValues =
    [
        0, 0, 0,
        1, 2, 3,
        4, 5, 6,
        7, 8, 9
    ];
    for (int i = 0; i < dx11CandidateValues.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(
            dx11PartCandidateSource.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(dx11CandidateValues[i]));
    for (int i = 0; i < 4; i++)
        BinaryPrimitives.WriteUInt16LittleEndian(
            dx11PartCandidateSource.AsSpan(48 + i * 2, 2), (ushort)i);
    var dx11CandidateVertexList = new TtGamesDx11MeshAfVertexList(
        5, 4, 12, 0, 48, [new TtGamesMeshAfVertexAttribute(0, 3, 0, 12)]);
    var dx11CandidateIndexList = new TtGamesDx11MeshAfIndexList(6, 4, 48, 8);
    var dx11CandidatePart = new TtGamesDx11MeshAfPart(
        4, 0, [5], 6, 1, 2, 1, 2, 0, 0, 0, 0, 0);
    var dx11CandidateSummary = new TtGamesDx11MeshAfSummary(
        0, 0xAF, 1, [dx11CandidateVertexList], [dx11CandidateIndexList],
        [dx11CandidatePart], 5, 7, 56, Array.Empty<string>());
    TtGamesMeshAfPartDataCandidate dx11PartCandidate =
        TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(
            dx11PartCandidateSource, dx11CandidateSummary, dx11CandidatePart);
    Check("DX11 part-data candidate joins the declared position and index windows without guessing geometry rules",
        dx11PartCandidate.Parser == "LegacyDX11MESHAF" &&
        dx11PartCandidate.PositionListId == 5 &&
        dx11PartCandidate.IndexListId == 6 &&
        dx11PartCandidate.FirstVertex == 1 &&
        dx11PartCandidate.Positions.Count == 2 &&
        dx11PartCandidate.Positions[0].X == 1 &&
        dx11PartCandidate.Positions[1].X == 4 &&
        dx11PartCandidate.FirstIndex == 1 &&
        dx11PartCandidate.RawIndices.SequenceEqual(new ushort[] { 1, 2 }) &&
        dx11PartCandidate.PrimitiveTopology == "unresolved" &&
        dx11PartCandidate.IndexBaseConvention == "unresolved" &&
        dx11PartCandidate.CoordinateSystem == "unknown");

    byte[] nxgPartCandidateSource = new byte[56];
    float[] nxgCandidateValues =
    [
        10, 0, 0,
        11, 0, 0,
        12, 0, 0,
        13, 0, 0
    ];
    for (int i = 0; i < nxgCandidateValues.Length; i++)
        BinaryPrimitives.WriteInt32BigEndian(
            nxgPartCandidateSource.AsSpan(i * 4, 4),
            BitConverter.SingleToInt32Bits(nxgCandidateValues[i]));
    for (int i = 0; i < 4; i++)
        BinaryPrimitives.WriteUInt16BigEndian(
            nxgPartCandidateSource.AsSpan(48 + i * 2, 2), (ushort)i);
    var nxgCandidateVertexList = new TtGamesNxgMeshAfVertexList(
        7, 4, 12, 0, 48, [new TtGamesMeshAfVertexAttribute(0, 3, 0, 12)]);
    var nxgCandidateIndexList = new TtGamesNxgMeshAfIndexList(8, 4, 48, 8);
    var nxgCandidateReference = new TtGamesNxgMeshAfVertexListReference(7, 24, 2);
    var nxgCandidatePart = new TtGamesNxgMeshAfPart(
        3, 0, [nxgCandidateReference], 8, 2, 1, 2, 1, 0, 0, 0, 0, 0);
    var nxgCandidateSummary = new TtGamesNxgMeshAfSummary(
        0, 0xAF, 1, [nxgCandidateVertexList], [nxgCandidateIndexList],
        [nxgCandidatePart], 5, 7, 56, Array.Empty<string>());
    TtGamesMeshAfPartDataCandidate nxgPartCandidate =
        TtGamesMeshAfPartDataCandidateBuilder.BuildNxg(
            nxgPartCandidateSource, nxgCandidateSummary, nxgCandidatePart);
    Check("NXG part-data candidate joins effective vertex offset and raw index window without guessing geometry rules",
        nxgPartCandidate.Parser == "NXGMESHAF" &&
        nxgPartCandidate.PositionListId == 7 &&
        nxgPartCandidate.IndexListId == 8 &&
        nxgPartCandidate.FirstVertex == 2 &&
        nxgPartCandidate.Positions.Count == 1 &&
        nxgPartCandidate.Positions[0].X == 12 &&
        nxgPartCandidate.FirstIndex == 2 &&
        nxgPartCandidate.RawIndices.SequenceEqual(new ushort[] { 2 }) &&
        nxgPartCandidate.PrimitiveTopology == "unresolved" &&
        nxgPartCandidate.IndexBaseConvention == "unresolved" &&
        nxgPartCandidate.CoordinateSystem == "unknown");

    bool partPositionWindowOutOfRangeRejected = false;
    try
    {
        _ = TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(
            dx11PartCandidateSource, dx11CandidateSummary,
            dx11CandidatePart with { VertexOffset = 4, VertexCount = 1 });
    }
    catch (InvalidDataException) { partPositionWindowOutOfRangeRejected = true; }
    Check("MESH 0xAF part-data candidate rejects vertex windows outside the position list",
        partPositionWindowOutOfRangeRejected);

    var mixedIndexEvidenceCandidate = new TtGamesMeshAfPartDataCandidate(
        "LegacyDX11MESHAF", 9, 3, 7, 1, 3,
        Array.Empty<System.Numerics.Vector3>(), 0, 3,
        new ushort[] { 1, 2, 0xFFFF },
        "little", "unresolved", "unresolved", "unknown", Array.Empty<string>());
    TtGamesMeshAfIndexValueDiagnosticSummary mixedIndexEvidence =
        TtGamesMeshAfIndexValueDiagnostics.Analyze(mixedIndexEvidenceCandidate);
    Check("MESH 0xAF index diagnostics preserve potential restart values and report overlapping base candidates",
        mixedIndexEvidence.MinimumNonRestartValue == 1 &&
        mixedIndexEvidence.MaximumNonRestartValue == 2 &&
        mixedIndexEvidence.PotentialRestartValueCount == 1 &&
        mixedIndexEvidence.ValuesWithinPartLocalRange == 2 &&
        mixedIndexEvidence.ValuesWithinSourceVertexWindow == 2 &&
        mixedIndexEvidence.ValuesOutsideBothCandidateRanges == 0 &&
        mixedIndexEvidence.IndexCountModuloThree == 0 &&
        mixedIndexEvidence.Interpretation == "both-local-and-source-window-candidates");

    var globalIndexEvidenceCandidate = mixedIndexEvidenceCandidate with
    {
        FirstVertex = 4,
        RawIndices = new ushort[] { 4, 5, 6 },
        IndexCount = 3
    };
    TtGamesMeshAfIndexValueDiagnosticSummary globalIndexEvidence =
        TtGamesMeshAfIndexValueDiagnostics.Analyze(globalIndexEvidenceCandidate);
    Check("MESH 0xAF index diagnostics distinguish a source-window-only range candidate without applying it",
        globalIndexEvidence.ValuesWithinPartLocalRange == 0 &&
        globalIndexEvidence.ValuesWithinSourceVertexWindow == 3 &&
        globalIndexEvidence.Interpretation == "source-window-range-candidate");

    bool inconsistentIndexDiagnosticsRejected = false;
    try
    {
        _ = TtGamesMeshAfIndexValueDiagnostics.Analyze(
            mixedIndexEvidenceCandidate with { IndexCount = 8 });
    }
    catch (InvalidDataException) { inconsistentIndexDiagnosticsRejected = true; }
    Check("MESH 0xAF index diagnostics reject mismatched declared and decoded index counts",
        inconsistentIndexDiagnosticsRejected);

    byte[] combinedPointCloudSource = new byte[
        dx11PartCandidateSource.Length + nxgPartCandidateSource.Length];
    dx11PartCandidateSource.CopyTo(combinedPointCloudSource, 0);
    nxgPartCandidateSource.CopyTo(combinedPointCloudSource, dx11PartCandidateSource.Length);
    var nxgPointCloudVertexList = nxgCandidateVertexList with
    {
        DataOffset = dx11PartCandidateSource.Length
    };
    var nxgPointCloudIndexList = nxgCandidateIndexList with
    {
        DataOffset = dx11PartCandidateSource.Length + 48
    };
    var nxgPointCloudSummary = nxgCandidateSummary with
    {
        MarkerOffset = dx11PartCandidateSource.Length,
        VertexLists = [nxgPointCloudVertexList],
        IndexLists = [nxgPointCloudIndexList],
        ParsedEndOffset = combinedPointCloudSource.Length
    };
    string pointCloudSourcePath = Path.Combine(temp, "mesh-af-point-cloud.ghg");
    string pointCloudObjPath = Path.Combine(temp, "mesh-af-point-cloud.obj");
    File.WriteAllBytes(pointCloudSourcePath, combinedPointCloudSource);
    var pointCloudInventory = new TtGamesGhGChunkInventory(
        Path.GetFileName(pointCloudSourcePath),
        combinedPointCloudSource.LongLength,
        Convert.ToHexString(SHA256.HashData(combinedPointCloudSource)),
        Array.Empty<long>(), Array.Empty<uint>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<string>())
    {
        LegacyDx11MeshAfBlocks =
        [
            new TtGamesLegacyDx11MeshAfObservation(0, dx11CandidateSummary, null)
        ],
        NxgMeshAfBlocks =
        [
            new TtGamesNxgMeshAfObservation(
                dx11PartCandidateSource.Length, nxgPointCloudSummary, null)
        ]
    };
    TtGamesMeshAfPointCloudExportSummary pointCloudExport =
        TtGamesMeshAfPointCloudObjExporter.Export(
            pointCloudSourcePath, pointCloudInventory, pointCloudObjPath);
    string pointCloudText = File.ReadAllText(pointCloudObjPath);
    string[] pointCloudLines = pointCloudText.Split(
        new[] { "\r\n", "\n" }, StringSplitOptions.None);
    Check("TT Games point-cloud OBJ exporter writes per-part points without inventing faces",
        pointCloudExport.PartCount == 2 &&
        pointCloudExport.VertexCount == 3 &&
        pointCloudExport.Warnings.Count == 0 &&
        pointCloudLines.Count(line => line.StartsWith("v ", StringComparison.Ordinal)) == 3 &&
        pointCloudLines.Count(line => line.StartsWith("p ", StringComparison.Ordinal)) == 2 &&
        !pointCloudLines.Any(line => line.StartsWith("f ", StringComparison.Ordinal)) &&
        pointCloudText.Contains("o LegacyDX11MESHAF_0_part_00004", StringComparison.Ordinal) &&
        pointCloudText.Contains("o NXGMESHAF_38_part_00003", StringComparison.Ordinal) &&
        pointCloudText.Contains("CoordinateSystem=unknown", StringComparison.Ordinal) &&
        pointCloudText.Contains("# IndexDiagnostics:", StringComparison.Ordinal) &&
        pointCloudText.Contains("interpretation=", StringComparison.Ordinal));

    string changedPointCloudDirectory = Path.Combine(temp, "changed-point-cloud-source");
    Directory.CreateDirectory(changedPointCloudDirectory);
    string changedPointCloudSourcePath =
        Path.Combine(changedPointCloudDirectory, Path.GetFileName(pointCloudSourcePath));
    byte[] changedPointCloudSource = combinedPointCloudSource.ToArray();
    changedPointCloudSource[0] ^= 0x01;
    File.WriteAllBytes(changedPointCloudSourcePath, changedPointCloudSource);
    string changedPointCloudObjPath = Path.Combine(temp, "changed-point-cloud.obj");
    bool pointCloudChangedSourceRejected = false;
    try
    {
        _ = TtGamesMeshAfPointCloudObjExporter.Export(
            changedPointCloudSourcePath, pointCloudInventory, changedPointCloudObjPath);
    }
    catch (InvalidDataException) { pointCloudChangedSourceRejected = true; }
    Check("TT Games point-cloud exporter rejects source bytes changed after inventory",
        pointCloudChangedSourceRejected && !File.Exists(changedPointCloudObjPath));

    using (var pointCloudCancellation = new CancellationTokenSource())
    {
        pointCloudCancellation.Cancel();
        string cancelledPointCloudPath = Path.Combine(temp, "cancelled-point-cloud.obj");
        bool pointCloudCancelled = false;
        try
        {
            _ = TtGamesMeshAfPointCloudObjExporter.Export(
                pointCloudSourcePath, pointCloudInventory, cancelledPointCloudPath,
                pointCloudCancellation.Token);
        }
        catch (OperationCanceledException) { pointCloudCancelled = true; }
        Check("TT Games point-cloud exporter honors pre-cancellation without publishing output",
            pointCloudCancelled && !File.Exists(cancelledPointCloudPath));
    }

    byte[] misalignedNxgVertexOffset = nxgMeshAf.ToArray();
    int nxgRawVertexOffsetField = checked((int)(
        nxgMeshAfSummary.VertexLists.Single().DataOffset +
        nxgMeshAfSummary.VertexLists.Single().DataLength));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        misalignedNxgVertexOffset.AsSpan(nxgRawVertexOffsetField, 4), 13);
    bool misalignedNxgOffsetRejected = false;
    try { _ = new TtGamesNxgMeshAfReader().Read(misalignedNxgVertexOffset, 0); }
    catch (InvalidDataException ex) when (ex.Message.Contains("not divisible by stride", StringComparison.OrdinalIgnoreCase))
    { misalignedNxgOffsetRejected = true; }
    Check("NXG MESH 0xAF reader rejects per-list byte offsets that cannot map to whole vertices",
        misalignedNxgOffsetRejected);

    byte[] nxgPartOffsetOverride = nxgMeshAf.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nxgPartOffsetOverride.AsSpan(nxgRawVertexOffsetField, 4), 13);
    int nxgPartVertexOffsetField = checked((int)(
        nxgMeshAfSummary.IndexLists.Single().DataOffset +
        nxgMeshAfSummary.IndexLists.Single().DataLength + 8));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nxgPartOffsetOverride.AsSpan(nxgPartVertexOffsetField, 4), 1);
    TtGamesNxgMeshAfSummary nxgPartOffsetOverrideSummary =
        new TtGamesNxgMeshAfReader().Read(nxgPartOffsetOverride, 0);
    Check("NXG part-level vertex offset overrides per-list byte offsets as in the inspected extractor",
        nxgPartOffsetOverrideSummary.Parts[0].PartVertexOffset == 1 &&
        nxgPartOffsetOverrideSummary.Parts[0].VertexLists.Single().EffectiveVertexOffset == 1 &&
        nxgPartOffsetOverrideSummary.Parts[1].PartVertexOffset == 0 &&
        nxgPartOffsetOverrideSummary.Parts[1].VertexLists.Single().EffectiveVertexOffset == 1);

    byte[] missingNxgReference = nxgMeshAf.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(
        missingNxgReference.AsSpan(nxgVertexReferenceIdOffset, 2), 99);
    bool missingNxgReferenceRejected = false;
    try { _ = new TtGamesNxgMeshAfReader().Read(missingNxgReference, 0); }
    catch (InvalidDataException ex) when (ex.Message.Contains("unknown or forward ID", StringComparison.OrdinalIgnoreCase))
    { missingNxgReferenceRejected = true; }
    Check("NXG MESH 0xAF reader rejects missing and forward vertex-list references",
        missingNxgReferenceRejected);

    byte[] nxgRelativeMeshAf = BuildNxgMeshAf(
        includeReferencePart: false, out _, includeRelativePositionList: true);
    TtGamesNxgMeshAfSummary nxgRelativeSummary =
        new TtGamesNxgMeshAfReader().Read(nxgRelativeMeshAf, 0);
    Check("NXG MESH 0xAF reader traverses its distinct bounded relative-position record layout",
        nxgRelativeSummary.Parts.Single().RelativePositionListCount == 1 &&
        nxgRelativeSummary.Parts.Single().RelativePositionLength > 0 &&
        nxgRelativeSummary.FinalReferenceCounter == 10 &&
        nxgRelativeSummary.ParsedEndOffset == nxgRelativeMeshAf.Length);

    bool nxgMeshCancelled = false;
    try { _ = new TtGamesNxgMeshAfReader().Read(nxgMeshAf, 0,
        cancellationToken: new CancellationToken(true)); }
    catch (OperationCanceledException) { nxgMeshCancelled = true; }
    Check("NXG MESH 0xAF reader honors pre-cancellation", nxgMeshCancelled);

    byte[] nxgNonEmptyRelativeMeshAf = BuildNxgMeshAf(
        includeReferencePart: false, out _, includeRelativePositionList: true,
        includeNonEmptyRelativePositionRecord: true);
    TtGamesNxgMeshAfSummary nxgNonEmptyRelativeSummary =
        new TtGamesNxgMeshAfReader().Read(nxgNonEmptyRelativeMeshAf, 0);
    Check("NXG MESH 0xAF reader traverses non-empty relative-position vector records and their 12-byte trailer",
        nxgNonEmptyRelativeSummary.Parts.Single().RelativePositionListCount == 1 &&
        nxgNonEmptyRelativeSummary.Parts.Single().RelativePositionLength > 0 &&
        nxgNonEmptyRelativeSummary.FinalReferenceCounter == 10 &&
        nxgNonEmptyRelativeSummary.ParsedEndOffset == nxgNonEmptyRelativeMeshAf.Length);


    byte[] nuMeshInventoryBytes = new byte[8 + nuMeshBlock.Length];
    Encoding.ASCII.GetBytes("02UN").CopyTo(nuMeshInventoryBytes, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nuMeshInventoryBytes.AsSpan(4, 4), 1);
    nuMeshBlock.CopyTo(nuMeshInventoryBytes, 8);
    string nuMeshInventoryPath = Path.Combine(temp, "nu-render-mesh-af.GHG");
    File.WriteAllBytes(nuMeshInventoryPath, nuMeshInventoryBytes);
    TtGamesGhGChunkInventory defaultNuMeshInventory =
        new TtGamesGhGChunkInventoryReader().Read(nuMeshInventoryPath);
    Check("GHG inventory does not auto-select NuRenderMesh for ambiguous MESH 0xAF",
        defaultNuMeshInventory.NuRenderMeshBlocks.Count == 0);
    TtGamesGhGChunkInventory optInNuMeshInventory =
        new TtGamesGhGChunkInventoryReader().Read(
            nuMeshInventoryPath, includeNuRenderMeshAf: true);
    Check("GHG inventory invokes the NuRenderMesh MESH 0xAF reader only when explicitly requested",
        optInNuMeshInventory.NuRenderMeshBlocks.Count == 1 &&
        optInNuMeshInventory.NuRenderMeshBlocks.Single().Version == 0xAF);

    byte[] nuMeshAdBlock = nuMeshBlock.ToArray();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nuMeshAdBlock.AsSpan(nuMeshMarkerOffset + 4, 4), 0xAD);
    byte[] nuMeshAdInventoryBytes = new byte[8 + nuMeshAdBlock.Length];
    Encoding.ASCII.GetBytes("02UN").CopyTo(nuMeshAdInventoryBytes, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nuMeshAdInventoryBytes.AsSpan(4, 4), 1);
    nuMeshAdBlock.CopyTo(nuMeshAdInventoryBytes, 8);
    string nuMeshAdInventoryPath = Path.Combine(temp, "nu-render-mesh-ad.GHG");
    File.WriteAllBytes(nuMeshAdInventoryPath, nuMeshAdInventoryBytes);
    TtGamesGhGChunkInventory automaticNuMeshAdInventory =
        new TtGamesGhGChunkInventoryReader().Read(nuMeshAdInventoryPath);
    Check("GHG inventory retains automatic NuRenderMesh parsing for unambiguous MESH versions >= 0xAD other than 0xAF",
        automaticNuMeshAdInventory.NuRenderMeshBlocks.Count == 1 &&
        automaticNuMeshAdInventory.NuRenderMeshBlocks.Single().Version == 0xAD);


    byte[] legacyMeshInventoryBytes = new byte[8 + legacyDx11MeshAf.Length];
    Encoding.ASCII.GetBytes("02UN").CopyTo(legacyMeshInventoryBytes, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        legacyMeshInventoryBytes.AsSpan(4, 4), 1);
    legacyDx11MeshAf.CopyTo(legacyMeshInventoryBytes, 8);
    string legacyMeshInventoryPath = Path.Combine(temp, "legacy-dx11-mesh-af.GHG");
    File.WriteAllBytes(legacyMeshInventoryPath, legacyMeshInventoryBytes);
    TtGamesGhGChunkInventory defaultLegacyInventory =
        new TtGamesGhGChunkInventoryReader().Read(legacyMeshInventoryPath);
    Check("GHG inventory leaves the ambiguous legacy DX11 MESH 0xAF parser disabled by default",
        defaultLegacyInventory.LegacyDx11MeshAfBlocks.Count == 0);
    TtGamesGhGChunkInventory optInLegacyInventory =
        new TtGamesGhGChunkInventoryReader().Read(
            legacyMeshInventoryPath, includeLegacyDx11MeshAf: true);
    Check("GHG inventory invokes the legacy DX11 MESH 0xAF reader only when explicitly requested",
        optInLegacyInventory.LegacyDx11MeshAfBlocks.Count == 1 &&
        optInLegacyInventory.LegacyDx11MeshAfBlocks.Single().Summary?.Parts.Count == 2 &&
        optInLegacyInventory.LegacyDx11MeshAfBlocks.Single().Warning is null);

    byte[] nxgMeshInventoryBytes = new byte[8 + nxgMeshAf.Length];
    Encoding.ASCII.GetBytes("02UN").CopyTo(nxgMeshInventoryBytes, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
        nxgMeshInventoryBytes.AsSpan(4, 4), 1);
    nxgMeshAf.CopyTo(nxgMeshInventoryBytes, 8);
    string nxgMeshInventoryPath = Path.Combine(temp, "nxg-mesh-af.GHG");
    File.WriteAllBytes(nxgMeshInventoryPath, nxgMeshInventoryBytes);
    TtGamesGhGChunkInventory defaultNxgInventory =
        new TtGamesGhGChunkInventoryReader().Read(nxgMeshInventoryPath);
    Check("GHG inventory leaves the NXG MESH 0xAF parser disabled by default",
        defaultNxgInventory.NxgMeshAfBlocks.Count == 0);
    TtGamesGhGChunkInventory optInNxgInventory =
        new TtGamesGhGChunkInventoryReader().Read(
            nxgMeshInventoryPath, includeNxgMeshAf: true);
    Check("GHG inventory invokes the NXG MESH 0xAF reader only when explicitly requested",
        optInNxgInventory.NxgMeshAfBlocks.Count == 1 &&
        optInNxgInventory.NxgMeshAfBlocks.Single().Summary?.Parts.Count == 2 &&
        optInNxgInventory.NxgMeshAfBlocks.Single().Warning is null);

}
finally { Directory.Delete(temp, true); }

Console.WriteLine($"ObjAssetScene.Tests: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
