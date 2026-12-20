using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record Xbox360TextureMipPackagePlan(
    int SchemaVersion,
    IReadOnlyList<Xbox360TextureMipPackagePlanLevel> Levels);

public sealed record Xbox360TextureMipPackagePlanLevel(
    long DataOffset,
    int DataLength,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode);

/// <summary>Loads a bounded, explicit JSON layout for one Xenos 2D mip package.</summary>
public sealed class Xbox360TextureMipPackagePlanReader
{
    public const int MaximumPlanBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    private static void RejectDuplicateProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Xenos mip layout JSON contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, $"{path}[{index++}]");
        }
    }

    public IReadOnlyList<Xbox360TextureMipLevelDescriptor> Read(
        string planPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planPath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(planPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Xenos mip layout JSON was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Xenos mip layout JSON");

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 16 * 1024, FileOptions.SequentialScan);
        if (stream.Length <= 0 || stream.Length > MaximumPlanBytes)
            throw new InvalidDataException("Xenos mip layout JSON must be between 1 byte and 64 KiB.");

        byte[] planBytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(planBytes);
        using (JsonDocument document = JsonDocument.Parse(planBytes))
            RejectDuplicateProperties(document.RootElement, "$");

        Xbox360TextureMipPackagePlan plan =
            JsonSerializer.Deserialize<Xbox360TextureMipPackagePlan>(planBytes, Options)
            ?? throw new InvalidDataException("Xenos mip layout JSON is empty or invalid.");
        cancellationToken.ThrowIfCancellationRequested();

        if (plan.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported Xenos mip layout schema version {plan.SchemaVersion}.");
        if (plan.Levels is null || plan.Levels.Count is < 1 or > 32)
            throw new InvalidDataException("The layout must define between 1 and 32 mip levels.");

        var result = new List<Xbox360TextureMipLevelDescriptor>(plan.Levels.Count);
        var ranges = new (long Start, long End)[plan.Levels.Count];
        for (int i = 0; i < plan.Levels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureMipPackagePlanLevel level = plan.Levels[i]
                ?? throw new InvalidDataException($"Mip level {i} is null.");
            if (level.DataOffset < 0 || level.DataLength <= 0)
                throw new InvalidDataException($"Mip level {i} has an invalid source range.");
            if (level.WidthInBlocks is < 1 or > 8192 ||
                level.HeightInBlocks is < 1 or > 8192)
                throw new InvalidDataException($"Mip level {i} dimensions must be between 1 and 8192 blocks.");
            if (level.PitchInBlocks < level.WidthInBlocks ||
                level.PitchInBlocks > 8192 || level.PitchInBlocks % 32 != 0)
                throw new InvalidDataException($"Mip level {i} pitch must cover its width and be aligned to 32 blocks.");
            if (level.BytesPerBlock is not (1 or 2 or 4 or 8 or 16))
                throw new InvalidDataException($"Mip level {i} has an unsupported bytes-per-block value.");
            if (!Enum.IsDefined(level.EndianMode))
                throw new InvalidDataException($"Mip level {i} has an unsupported endian mode.");

            ranges[i] = (level.DataOffset, checked(level.DataOffset + level.DataLength));
            result.Add(new Xbox360TextureMipLevelDescriptor(
                level.DataOffset, level.DataLength, level.WidthInBlocks,
                level.HeightInBlocks, level.PitchInBlocks,
                level.BytesPerBlock, level.EndianMode));
        }

        for (int i = 0; i < ranges.Length; i++)
        for (int j = i + 1; j < ranges.Length; j++)
            if (ranges[i].Start < ranges[j].End && ranges[j].Start < ranges[i].End)
                throw new InvalidDataException($"Mip source ranges {i} and {j} overlap.");

        return result.AsReadOnly();
    }
}
