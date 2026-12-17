using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record Xbox360Texture3DMipPackagePlan(
    int SchemaVersion,
    IReadOnlyList<Xbox360Texture3DMipPackagePlanLevel> Levels);

public sealed record Xbox360Texture3DMipPackagePlanLevel(
    long DataOffset,
    int DataLength,
    int WidthInBlocks,
    int HeightInBlocks,
    int DepthInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode);

/// <summary>
/// Reads a bounded, explicit JSON layout for independently described Xenos
/// 3D volume mip subresources. No title-specific layout is inferred.
/// </summary>
public sealed class Xbox360Texture3DMipPackagePlanReader
{
    public const int MaximumPlanBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> Read(
        string planPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planPath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(planPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Xenos 3D mip layout JSON was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Xenos 3D mip layout JSON");

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 16 * 1024, FileOptions.SequentialScan);
        if (stream.Length <= 0 || stream.Length > MaximumPlanBytes)
            throw new InvalidDataException("Xenos 3D mip layout JSON must be between 1 byte and 64 KiB.");

        byte[] planBytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(planBytes);
        using (JsonDocument document = JsonDocument.Parse(
            planBytes, new JsonDocumentOptions { MaxDepth = 32 }))
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        Xbox360Texture3DMipPackagePlan plan =
            JsonSerializer.Deserialize<Xbox360Texture3DMipPackagePlan>(planBytes, Options)
            ?? throw new InvalidDataException("Xenos 3D mip layout JSON is empty or invalid.");
        if (plan.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported Xenos 3D mip layout schema version {plan.SchemaVersion}.");
        if (plan.Levels is null || plan.Levels.Count is < 1 or > 32)
            throw new InvalidDataException("The 3D layout must define between 1 and 32 mip levels.");

        var result = new List<Xbox360Texture3DMipLevelDescriptor>(plan.Levels.Count);
        var ranges = new (long Start, long End)[plan.Levels.Count];
        for (int i = 0; i < plan.Levels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360Texture3DMipPackagePlanLevel level = plan.Levels[i]
                ?? throw new InvalidDataException($"3D mip level {i} is null.");
            if (level.DataOffset < 0 || level.DataLength <= 0)
                throw new InvalidDataException($"3D mip level {i} has an invalid source range.");
            if (level.WidthInBlocks is < 1 or > 2048 ||
                level.HeightInBlocks is < 1 or > 2048 ||
                level.DepthInBlocks is < 1 or > 1024)
                throw new InvalidDataException($"3D mip level {i} dimensions must be within 2048x2048x1024 blocks.");
            if (level.PitchInBlocks < level.WidthInBlocks ||
                level.PitchInBlocks > 2048 || level.PitchInBlocks % 32 != 0)
                throw new InvalidDataException($"3D mip level {i} pitch must cover its width and be aligned to 32 blocks.");
            if (level.BytesPerBlock is not (1 or 2 or 4 or 8 or 16))
                throw new InvalidDataException($"3D mip level {i} has an unsupported bytes-per-block value.");
            if (!Enum.IsDefined(level.EndianMode))
                throw new InvalidDataException($"3D mip level {i} has an unsupported endian mode.");

            long end;
            try { end = checked(level.DataOffset + level.DataLength); }
            catch (OverflowException)
            {
                throw new InvalidDataException($"3D mip level {i} source range overflows.");
            }
            ranges[i] = (level.DataOffset, end);
            result.Add(new Xbox360Texture3DMipLevelDescriptor(
                level.DataOffset, level.DataLength, level.WidthInBlocks,
                level.HeightInBlocks, level.DepthInBlocks, level.PitchInBlocks,
                level.BytesPerBlock, level.EndianMode));
        }

        for (int i = 0; i < ranges.Length; i++)
        for (int j = i + 1; j < ranges.Length; j++)
            if (ranges[i].Start < ranges[j].End && ranges[j].Start < ranges[i].End)
                throw new InvalidDataException($"3D mip source ranges {i} and {j} overlap.");

        cancellationToken.ThrowIfCancellationRequested();
        return result.AsReadOnly();
    }

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException(
                        $"Xenos 3D mip layout JSON contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
            }
        }
    }
}
