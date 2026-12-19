namespace PortingStudio.Core;

public sealed record SceneValidationIssue(string Code, string Path, string Message);

public sealed record SceneValidationReport(IReadOnlyList<SceneValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

public static class SceneValidator
{
    public static SceneValidationReport Validate(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var issues = new List<SceneValidationIssue>();
        void Add(string code, string path, string message) => issues.Add(new(code, path, message));

        if (scene.SchemaVersion != 1) Add("SCHEMA_VERSION", "schemaVersion", "Only scene schema version 1 is supported.");
        if (string.IsNullOrWhiteSpace(scene.SourceGame)) Add("SOURCE_GAME", "sourceGame", "Source game is required.");
        if (string.IsNullOrWhiteSpace(scene.SourceAsset)) Add("SOURCE_ASSET", "sourceAsset", "Source asset identity is required.");

        var materialIds = UniqueIds(scene.Materials.Select(x => x.Id), "materials", Add);
        var textureIds = UniqueIds(scene.Textures.Select(x => x.Id), "textures", Add);
        var skeletonIds = UniqueIds(scene.Skeletons.Select(x => x.Id), "skeletons", Add);
        var meshIds = UniqueIds(scene.Meshes.Select(x => x.Id), "meshes", Add);
        var animationIds = UniqueIds(scene.Animations.Select(x => x.Id), "animations", Add);

        foreach (var material in scene.Materials)
            foreach (var slot in material.TextureSlots)
                if (!textureIds.Contains(slot.Value))
                    Add("TEXTURE_REFERENCE", $"materials[{material.Id}].textureSlots[{slot.Key}]", $"Texture '{slot.Value}' does not exist.");

        foreach (var texture in scene.Textures)
        {
            if (texture.Width <= 0 || texture.Height <= 0)
                Add("TEXTURE_DIMENSIONS", $"textures[{texture.Id}]", "Texture dimensions must be positive.");
            if (!string.IsNullOrEmpty(texture.ContentSha256) &&
                (texture.ContentSha256.Length != 64 || texture.ContentSha256.Any(c => !Uri.IsHexDigit(c))))
                Add("TEXTURE_HASH", $"textures[{texture.Id}].contentSha256", "SHA-256 must contain exactly 64 hexadecimal characters.");
        }

        foreach (var mesh in scene.Meshes)
        {
            string path = $"meshes[{mesh.Id}]";
            if (mesh.VertexCount < 0 || mesh.IndexCount < 0 || mesh.VertexStride <= 0)
                Add("MESH_COUNTS", path, "Counts must be non-negative and vertex stride must be positive.");
            if (mesh.VertexCount > 0 && mesh.VertexStride > 0 &&
                !RangeFits(mesh.VertexOffset, checked((long)mesh.VertexCount * mesh.VertexStride), mesh.VertexBufferLength))
                Add("VERTEX_RANGE", path, "Vertex data range exceeds its declared buffer.");
            if (!RangeFits(mesh.IndexOffset, checked((long)mesh.IndexCount * sizeof(uint)), mesh.IndexBufferLength))
                Add("INDEX_RANGE", path, "Index data range exceeds its declared buffer.");
            if (mesh.MaterialId is not null && !materialIds.Contains(mesh.MaterialId))
                Add("MATERIAL_REFERENCE", path, $"Material '{mesh.MaterialId}' does not exist.");
            if (mesh.SkeletonId is not null && !skeletonIds.Contains(mesh.SkeletonId))
                Add("SKELETON_REFERENCE", path, $"Skeleton '{mesh.SkeletonId}' does not exist.");
        }

        var bonesBySkeleton = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var skeleton in scene.Skeletons)
        {
            var ids = UniqueIds(skeleton.Bones.Select(x => x.Id), $"skeletons[{skeleton.Id}].bones", Add);
            bonesBySkeleton[skeleton.Id] = ids;
            for (int i = 0; i < skeleton.Bones.Count; i++)
            {
                int parent = skeleton.Bones[i].ParentIndex;
                if (parent < -1 || parent >= skeleton.Bones.Count || parent == i)
                    Add("BONE_PARENT", $"skeletons[{skeleton.Id}].bones[{i}]", "Bone parent index is outside the skeleton or self-referential.");
            }
            for (int i = 0; i < skeleton.Bones.Count; i++)
            {
                var visited = new HashSet<int>();
                int current = i;
                while (current >= 0 && current < skeleton.Bones.Count)
                {
                    if (!visited.Add(current))
                    {
                        Add("BONE_CYCLE", $"skeletons[{skeleton.Id}].bones[{i}]", "Bone hierarchy contains a parent cycle.");
                        break;
                    }
                    current = skeleton.Bones[current].ParentIndex;
                }
            }
        }

        foreach (var animation in scene.Animations)
        {
            string path = $"animations[{animation.Id}]";
            if (!skeletonIds.Contains(animation.SkeletonId))
            {
                Add("ANIMATION_SKELETON", path, $"Skeleton '{animation.SkeletonId}' does not exist.");
                continue;
            }
            if (!double.IsFinite(animation.DurationSeconds) || animation.DurationSeconds < 0)
                Add("ANIMATION_DURATION", path, "Duration must be finite and non-negative.");
            if (!bonesBySkeleton.TryGetValue(animation.SkeletonId, out var boneIds)) continue;
            foreach (var track in animation.Tracks)
            {
                if (!boneIds.Contains(track.BoneId))
                    Add("ANIMATION_BONE", path, $"Bone '{track.BoneId}' does not exist in the referenced skeleton.");
                double previous = -1;
                foreach (double time in track.KeyTimesSeconds)
                {
                    if (!double.IsFinite(time) || time < 0 || time < previous || time > animation.DurationSeconds)
                        Add("ANIMATION_KEY_TIME", path, "Key times must be finite, ordered, non-negative and within the animation duration.");
                    previous = time;
                }
            }
        }

        foreach (var provenance in scene.Provenance)
        {
            if (string.IsNullOrWhiteSpace(provenance.AssetId) || string.IsNullOrWhiteSpace(provenance.SourcePath) ||
                string.IsNullOrWhiteSpace(provenance.Decoder))
                Add("PROVENANCE_REQUIRED", "provenance", "Asset id, source path and decoder are required.");
            if (provenance.Confidence is not ("high" or "medium" or "low" or "unknown"))
                Add("PROVENANCE_CONFIDENCE", "provenance", "Confidence must be high, medium, low or unknown.");
        }

        return new(issues);
    }

    private static HashSet<string> UniqueIds(IEnumerable<string> values, string path,
        Action<string, string, string> add)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (string id in values)
        {
            if (string.IsNullOrWhiteSpace(id))
                add("ID_REQUIRED", $"{path}[{index}]", "Stable non-empty id is required.");
            else if (!result.Add(id))
                add("ID_DUPLICATE", $"{path}[{index}]", $"Duplicate id '{id}'.");
            index++;
        }
        return result;
    }

    private static bool RangeFits(long offset, long length, long bufferLength) =>
        offset >= 0 && length >= 0 && bufferLength >= 0 && offset <= bufferLength && length <= bufferLength - offset;
}
