using System.Text;
using System.Text.Json;

namespace PortingStudio.Core;

/// <summary>One-way, loss-aware projection from rich assetscene.v1 to the structural SceneModel v1 contract.</summary>
public static class AssetSceneProjection
{
    public static SceneProjectionResult ToSceneModel(AssetScene source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        var validation = AssetSceneValidator.Validate(source, ct);
        if (!validation.IsValid)
            throw new InvalidDataException("Cannot project invalid AssetScene: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));

        var losses = new List<SceneProjectionLoss>();
        var warnings = new List<string>();
        var meshes = new List<SceneMesh>();
        var materials = new List<SceneMaterial>();
        var textures = new List<SceneTexture>();
        var skeletons = new List<SceneSkeleton>();
        var animations = new List<SceneAnimation>();
        var provenance = new List<AssetProvenance>();
        long vertexBytes = 0, indexBytes = 0;

        foreach (var mesh in source.Meshes)
        {
            ct.ThrowIfCancellationRequested();
            var primary = mesh.Streams[0];
            long vb = checked((long)primary.Stride * primary.VertexCount);
            long ib = checked((long)mesh.Indices.Count * sizeof(uint));
            var materialIds = mesh.SubMeshes.Select(x => x.MaterialId).Where(x => x is not null)
                .Distinct(StringComparer.Ordinal).ToArray();
            meshes.Add(new SceneMesh
            {
                Id = mesh.Id, Name = mesh.Name, VertexCount = primary.VertexCount,
                IndexCount = mesh.Indices.Count, VertexStride = primary.Stride,
                VertexOffset = vertexBytes, VertexBufferLength = checked(vertexBytes + vb),
                IndexOffset = indexBytes, IndexBufferLength = checked(indexBytes + ib),
                MaterialId = materialIds.FirstOrDefault(), SkeletonId = mesh.SkeletonId
            });
            vertexBytes = checked(vertexBytes + vb);
            indexBytes = checked(indexBytes + ib);
            if (mesh.Streams.Count > 1)
                losses.Add(new(mesh.Id, "VertexStreams", $"Retained stream {primary.Index}; omitted {mesh.Streams.Count - 1} additional stream(s)."));
            if (primary.Elements.Count > 0)
                losses.Add(new(mesh.Id, "VertexElements", "Semantic names, formats, offsets and semantic indices are not represented."));
            if (mesh.Indices.Format != IndexFormat.UInt32)
                losses.Add(new(mesh.Id, "IndexFormat", "Destination has no index-format field; index ranges are projected using normalized 32-bit sizing."));
            if (mesh.Indices.Primitive != PrimitiveType.TriangleList)
                losses.Add(new(mesh.Id, "PrimitiveType", $"Primitive type {mesh.Indices.Primitive} is not represented."));
            if (materialIds.Length > 1)
                losses.Add(new(mesh.Id, "SubMeshMaterials", $"Retained '{materialIds[0]}'; omitted {materialIds.Length - 1} other material assignment(s)."));
            if (mesh.SubMeshes.Any(x => x.FirstIndex != 0 || x.IndexCount != mesh.Indices.Count || x.BaseVertex != 0 || x.JointPalette is not null))
                losses.Add(new(mesh.Id, "SubMeshRangesAndPalettes", "Submesh ranges, base-vertex adjustments and joint palettes are not represented."));
            losses.Add(new(mesh.Id, "CoordinateSystem", "SceneModel has no coordinate-system or unit-scale field; the source convention is not preserved."));
            AddProvenance(mesh.Id, mesh.Provenance, provenance, warnings);
        }

        foreach (var material in source.Materials)
        {
            ct.ThrowIfCancellationRequested();
            materials.Add(new SceneMaterial { Id = material.Id, Name = material.Name,
                TextureSlots = material.TextureSlots.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal) });
            if (material.Parameters.Count > 0 || material.SourceFeatures.Count > 0 ||
                material.Alpha != AlphaMode.None || material.TwoSided)
                losses.Add(new(material.Id, "MaterialProperties", "Shader parameters, source features, alpha mode and two-sided state are not fully represented."));
            AddProvenance(material.Id, material.Provenance, provenance, warnings);
        }

        foreach (var texture in source.Textures)
        {
            ct.ThrowIfCancellationRequested();
            textures.Add(new SceneTexture { Id = texture.Id, Name = texture.Name, Format = texture.Format.ToString(),
                Width = texture.Width, Height = texture.Height, SourcePath = texture.Provenance.Source?.LogicalPath,
                ContentSha256 = texture.Provenance.Source?.Sha256 });
            if (texture.Kind != SurfaceKind.Texture2D || texture.Depth != 1 || texture.ArraySize != 1 ||
                texture.Mips.Count > 1 || texture.ColorSpace != ColorSpace.Linear ||
                texture.Alpha != AlphaMode.None || texture.Layout != MemoryLayout.Linear)
                losses.Add(new(texture.Id, "TextureDescriptor", "Texture shape, mip layout, color space, alpha and memory layout are reduced to format and 2D dimensions."));
            losses.Add(new(texture.Id, "TexturePayload", "SceneModel does not embed decoded texel or mip payload bytes."));
            AddProvenance(texture.Id, texture.Provenance, provenance, warnings);
        }

        var boneIds = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var skeleton in source.Skeletons)
        {
            ct.ThrowIfCancellationRequested();
            var ids = skeleton.Joints.Select((_, i) => $"{skeleton.Id}:joint:{i}").ToArray();
            boneIds.Add(skeleton.Id, ids);
            skeletons.Add(new SceneSkeleton { Id = skeleton.Id, Bones = skeleton.Joints.Select((j, i) =>
                new SceneBone { Id = ids[i], Name = j.Name, ParentIndex = j.ParentIndex }).ToList() });
            losses.Add(new(skeleton.Id, "JointTransforms", "Local transforms and inverse-bind matrices are not represented."));
            losses.Add(new(skeleton.Id, "SkeletonName", "SceneModel skeleton records do not contain a skeleton name."));
            losses.Add(new(skeleton.Id, "CoordinateSystem", "SceneModel has no coordinate-system or unit-scale field; the source convention is not preserved."));
            AddProvenance(skeleton.Id, skeleton.Provenance, provenance, warnings);
        }

        foreach (var clip in source.Clips)
        {
            ct.ThrowIfCancellationRequested();
            var ids = boneIds[clip.SkeletonId];
            animations.Add(new SceneAnimation { Id = clip.Id, SkeletonId = clip.SkeletonId,
                DurationSeconds = clip.DurationSeconds, Tracks = clip.Channels.Select(ch =>
                    new SceneAnimationTrack { BoneId = ids[ch.JointIndex], KeyTimesSeconds = ch.Times.Select(t => (double)t).ToList() }).ToList() });
            losses.Add(new(clip.Id, "AnimationName", "SceneModel animation records do not contain an animation name."));
            losses.Add(new(clip.Id, "AnimationChannelData", "Channel path, interpolation and key values/tangents are not represented; only joint key times are retained."));
            AddProvenance(clip.Id, clip.Provenance, provenance, warnings);
        }

        if (source.GameProfileId is not null)
            losses.Add(new(source.Name, "GameProfileId", "SceneModel stores a display-name source game, not the stable game-profile identifier."));
        var profile = source.GameProfileId is null ? null : Profiles.Find(source.GameProfileId);
        var projected = new SceneModel
        {
            SourceGame = profile?.Title ?? source.GameProfileId ?? "unspecified",
            SourceAsset = string.IsNullOrWhiteSpace(source.Name) ? "unnamed-scene" : source.Name,
            Meshes = meshes, Materials = materials, Textures = textures, Skeletons = skeletons,
            Animations = animations, Provenance = provenance
        };
        var projectedValidation = SceneValidator.Validate(projected);
        if (!projectedValidation.IsValid)
            throw new InvalidDataException("Projected SceneModel failed validation: " +
                string.Join("; ", projectedValidation.Issues.Select(x => $"{x.Code} at {x.Path}: {x.Message}")));
        return new SceneProjectionResult(projected, losses, warnings);
    }

    private static void AddProvenance(string id, Provenance source, List<AssetProvenance> destination, List<string> warnings)
    {
        if (source.Source is null) { warnings.Add($"Asset '{id}' has no source reference; no legacy provenance row was emitted."); return; }
        string confidence = source.Decoder?.Confidence switch
        {
            ConfidenceLevel.RuntimeVerified or ConfidenceLevel.MultiSampleVerified => "high",
            ConfidenceLevel.SampleVerified => "medium",
            ConfidenceLevel.SyntheticVerified or ConfidenceLevel.Hypothesis => "low",
            _ => "unknown"
        };
        destination.Add(new AssetProvenance { AssetId = id, SourcePath = source.Source.LogicalPath,
            Decoder = source.Decoder?.Name ?? "unknown", Confidence = confidence,
            Evidence = source.IsSynthetic ? "Synthetic source; not evidence of real-game decoding." : $"Source SHA-256: {source.Source.Sha256}" });
        if (source.Source.Offset != 0 || source.Source.Length != 0 || !string.IsNullOrEmpty(source.Source.ContainerId) ||
            source.GameProfileId is not null || source.Steps.Count > 0 || source.Warnings.Count > 0 || source.Losses.Count > 0)
            warnings.Add($"Asset '{id}' provenance was reduced: container identity/range, profile id, conversion steps, warnings and prior loss records are not fully represented by SceneModel provenance.");
    }
}

public sealed record SceneProjectionLoss(string AssetId, string Field, string Reason);
public sealed record SceneProjectionResult(SceneModel Scene, IReadOnlyList<SceneProjectionLoss> Losses, IReadOnlyList<string> Warnings)
{
    public bool IsLossless => Losses.Count == 0 && Warnings.Count == 0;
}


/// <summary>Writes the reduced SceneModel and a machine-readable report of every known projection loss.</summary>
public sealed class ProjectSceneModelStage : IPipelineStage
{
    public string Name => "project-scene-model";

    public StageOutcome Run(PipelineContext ctx, CancellationToken ct)
    {
        var scene = ctx.Scene;
        if (scene is null) return StageOutcome.Fail("No AssetScene was produced by earlier stages.");
        ct.ThrowIfCancellationRequested();

        var projection = AssetSceneProjection.ToSceneModel(scene, ct);
        var sourceBytes = AssetSceneJson.Serialize(scene);
        var sceneBytes = Encoding.UTF8.GetBytes(SceneJson.Serialize(projection.Scene));
        var report = new SceneProjectionReport("sceneprojectionreport.v1",
            SafeIo.Sha256Hex(sourceBytes), projection.Losses.Count, projection.Warnings.Count,
            projection.Losses, projection.Warnings);
        var reportBytes = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });

        ct.ThrowIfCancellationRequested();
        string scenePath = Path.Combine(ctx.StagingDirectory, "scene-model.v1.json");
        string reportPath = Path.Combine(ctx.StagingDirectory, "scene-projection-report.v1.json");
        File.WriteAllBytes(scenePath, sceneBytes);
        File.WriteAllBytes(reportPath, reportBytes);
        if (SceneJson.Serialize(SceneJson.Deserialize(File.ReadAllText(scenePath))) !=
            SceneJson.Serialize(projection.Scene))
            return StageOutcome.Fail("Read-back of scene-model.v1.json differs from the projected scene.");

        ctx.OutputHashes["scene-model.v1.json"] = SafeIo.Sha256Hex(sceneBytes);
        ctx.OutputHashes["scene-projection-report.v1.json"] = SafeIo.Sha256Hex(reportBytes);
        ctx.Items["scene-projection"] = projection;

        var messages = projection.Losses.Take(8)
            .Select(x => $"{x.AssetId}/{x.Field}: {x.Reason}")
            .Concat(projection.Warnings.Take(8)).ToArray();
        if (projection.Losses.Count > 0 || projection.Warnings.Count > 0)
            return new StageOutcome(StageStatus.SucceededWithWarnings,
                $"Projected SceneModel with {projection.Losses.Count} known loss(es) and {projection.Warnings.Count} warning(s).",
                messages);
        return StageOutcome.Ok("SceneModel projection written and read back.");
    }
}

public sealed record SceneProjectionReport(
    string Schema,
    string SourceAssetSceneSha256,
    int LossCount,
    int WarningCount,
    IReadOnlyList<SceneProjectionLoss> Losses,
    IReadOnlyList<string> Warnings);
