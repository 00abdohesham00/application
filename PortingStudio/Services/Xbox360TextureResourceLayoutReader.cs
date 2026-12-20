using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public enum Xbox360TextureResourceDimension
{
    Texture1D,
    Texture2D,
    Texture3D,
    Cube
}

public enum Xbox360TextureResourceFormat
{
    R8,
    RGBA8,
    BC1,
    BC2,
    BC3,
    BC5
}

public sealed record Xbox360TextureResourceSubresource(
    int MipLevel,
    int ArraySlice,
    long DataOffset,
    long DataLength,
    int WidthInBlocks,
    int HeightInBlocks,
    int DepthInBlocks,
    int PitchInBlocks);

public sealed record Xbox360TextureResourceLayout(
    int SchemaVersion,
    Xbox360TextureResourceDimension Dimension,
    int Width,
    int Height,
    int Depth,
    int ArraySize,
    Xbox360TextureResourceFormat Format,
    Xbox360TextureEndianMode EndianMode,
    bool IsTiled,
    bool PackedMipTail,
    int MinimumMipLevel,
    int MaximumMipLevel,
    long BaseDataOffset,
    long BaseDataLength,
    long MipDataOffset,
    long MipDataLength,
    IReadOnlyList<Xbox360TextureResourceSubresource> Subresources,
    string? PackageSha256 = null);

public sealed record Xbox360TextureResourceFormatGeometry(
    int BlockWidth,
    int BlockHeight,
    int BytesPerBlock);

public sealed record Xbox360TextureResourceLayoutValidation(
    bool IsValid,
    long DeclaredPackageEnd,
    IReadOnlyList<string> Errors);

/// <summary>
/// Strict reader and structural validator for an explicit Xenos resource-layout
/// description. It validates metadata and byte-range bookkeeping only; it does
/// not calculate certified GPU allocations, packed mip-tail offsets, XPR/XG
/// headers, fetch constants, or game-specific runtime bindings.
/// </summary>
public sealed class Xbox360TextureResourceLayoutReader
{
    public const int MaximumLayoutBytes = 256 * 1024;
    public const int MaximumMipLevels = 32;
    public const long MaximumPackageBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public Xbox360TextureResourceLayout Read(
        string layoutPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(layoutPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Xenos resource layout");
        using var stream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            16 * 1024, FileOptions.SequentialScan);
        if (stream.Length <= 0 || stream.Length > MaximumLayoutBytes)
            throw new InvalidDataException("Xenos resource layout must be between 1 byte and 256 KiB.");

        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.Length != bytes.LongLength)
            throw new IOException("Xenos resource layout length changed while it was being read.");

        using (JsonDocument document = JsonDocument.Parse(
            bytes, new JsonDocumentOptions { MaxDepth = 32 }))
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        Xbox360TextureResourceLayout layout =
            JsonSerializer.Deserialize<Xbox360TextureResourceLayout>(bytes, Options)
            ?? throw new InvalidDataException("Xenos resource layout is empty or invalid.");
        Xbox360TextureResourceLayoutValidation validation = Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Xenos resource layout is invalid: " + string.Join(" ", validation.Errors));
        return layout;
    }

    public Xbox360TextureResourceLayoutValidation Validate(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken = default) =>
        ValidateCore(layout, cancellationToken, allowLinearStorage: false);

    /// <summary>
    /// Validates the shared resource descriptor for guest-layout planning.
    /// Linear storage is permitted here because the guest planner explicitly
    /// models its row alignment; the strict package reader remains tiled-only.
    /// </summary>
    public Xbox360TextureResourceLayoutValidation ValidateForGuestLayout(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken = default) =>
        ValidateCore(layout, cancellationToken, allowLinearStorage: true);

    private static Xbox360TextureResourceLayoutValidation ValidateCore(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken,
        bool allowLinearStorage)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var errors = new List<string>();
        cancellationToken.ThrowIfCancellationRequested();

        if (layout.SchemaVersion != 1)
            errors.Add($"Unsupported resource-layout schema version {layout.SchemaVersion}.");
        if (layout.PackageSha256 is not null &&
            (layout.PackageSha256.Length != 64 || !layout.PackageSha256.All(Uri.IsHexDigit)))
            errors.Add("Resource package SHA-256 identity must be exactly 64 hexadecimal characters when present.");
        if (!Enum.IsDefined(layout.Dimension) || !Enum.IsDefined(layout.Format) ||
            !Enum.IsDefined(layout.EndianMode))
            errors.Add("Resource dimension, format, or endian mode is unsupported.");
        if (!layout.IsTiled && !allowLinearStorage)
            errors.Add("This package schema currently describes tiled Xenos surfaces only; linear layouts are accepted only for guest-layout assessment.");
        if (layout.PackedMipTail)
            errors.Add("Packed mip tails are declared but not supported by this explicit-subresource schema.");

        if (layout.Width is < 1 or > 8192 || layout.Height is < 1 or > 8192 ||
            layout.Depth is < 1 or > 2048 || layout.ArraySize is < 1 or > 2048)
            errors.Add("Resource dimensions or array size are outside supported bounds.");
        if (layout.Dimension == Xbox360TextureResourceDimension.Texture3D &&
            (layout.Width > 2048 || layout.Height > 2048 || layout.Depth > 1024))
            errors.Add("3D volume dimensions exceed the supported 2048x2048x1024 block-addressing bounds.");
        if (layout.Dimension == Xbox360TextureResourceDimension.Texture1D &&
            (layout.Height != 1 || layout.Depth != 1 || layout.ArraySize < 1))
            errors.Add("A 1D texture must have height and depth equal to one.");
        if (layout.Dimension == Xbox360TextureResourceDimension.Texture2D && layout.Depth != 1)
            errors.Add("A 2D texture must have depth equal to one.");
        if (layout.Dimension == Xbox360TextureResourceDimension.Texture3D && layout.ArraySize != 1)
            errors.Add("A 3D volume cannot also declare array layers.");
        if (layout.Dimension == Xbox360TextureResourceDimension.Cube &&
            (layout.Width != layout.Height || layout.Depth != 1 || layout.ArraySize < 6 || layout.ArraySize % 6 != 0))
            errors.Add("A cube resource must be square, depth one, and contain a multiple of six faces.");

        if (layout.MinimumMipLevel != 0 || layout.MaximumMipLevel < layout.MinimumMipLevel ||
            layout.MaximumMipLevel >= MaximumMipLevels)
            errors.Add("Mip range must start at level zero and contain no more than 32 levels.");
        if (layout.Width > 0 && layout.Height > 0 && layout.Depth > 0 &&
            layout.Dimension != Xbox360TextureResourceDimension.Texture1D &&
            layout.Dimension != Xbox360TextureResourceDimension.Texture3D)
        {
            int largest2DDimension = Math.Max(layout.Width, layout.Height);
            if (layout.MaximumMipLevel > MaximumMipLevelForDimension(largest2DDimension))
                errors.Add("Declared mip range exceeds the complete 2D/cube mip chain.");
        }
        else if (layout.Width > 0 && layout.Dimension == Xbox360TextureResourceDimension.Texture1D &&
            layout.MaximumMipLevel > MaximumMipLevelForDimension(layout.Width))
        {
            errors.Add("Declared mip range exceeds the complete 1D mip chain.");
        }
        else if (layout.Dimension == Xbox360TextureResourceDimension.Texture3D &&
            layout.Width > 0 && layout.Height > 0 && layout.Depth > 0 &&
            layout.MaximumMipLevel > MaximumMipLevelForDimension(
                Math.Max(layout.Width, Math.Max(layout.Height, layout.Depth))))
        {
            errors.Add("Declared mip range exceeds the complete 3D mip chain.");
        }

        Xbox360TextureResourceFormatGeometry geometry = new(1, 1, 1);
        if (Enum.IsDefined(layout.Format))
            geometry = GetGeometry(layout.Format);
        else
            errors.Add("Resource format is unsupported.");
        if (layout.BaseDataOffset < 0 || layout.BaseDataLength <= 0 ||
            layout.MipDataOffset < 0 || layout.MipDataLength < 0)
            errors.Add("Base and mip data regions must have non-negative offsets and valid lengths.");

        long baseEnd = 0, mipEnd = 0, packageEnd = 0;
        try
        {
            baseEnd = checked(layout.BaseDataOffset + layout.BaseDataLength);
            mipEnd = checked(layout.MipDataOffset + layout.MipDataLength);
            packageEnd = Math.Max(baseEnd, mipEnd);
            if (packageEnd > MaximumPackageBytes)
                errors.Add("Declared package regions exceed the 512 MiB safety limit.");
            if (layout.MaximumMipLevel == 0 && layout.MipDataLength != 0)
                errors.Add("A single-level resource must not declare a mip-data region.");
            if (layout.MaximumMipLevel > 0 && layout.MipDataLength <= 0)
                errors.Add("A multi-level resource must declare a mip-data region.");
            if (layout.MipDataLength > 0 &&
                layout.BaseDataOffset < mipEnd && layout.MipDataOffset < baseEnd)
                errors.Add("Base and mip data regions overlap.");
        }
        catch (OverflowException)
        {
            errors.Add("Declared package region offsets overflow.");
        }

        if (layout.Subresources is null || layout.Subresources.Count is < 1 or > 4096)
        {
            errors.Add("Resource layout must contain between 1 and 4096 subresources.");
            return new(false, packageEnd, errors.AsReadOnly());
        }

        int expectedSlices = layout.Dimension switch
        {
            Xbox360TextureResourceDimension.Texture3D => 1,
            Xbox360TextureResourceDimension.Cube => layout.ArraySize,
            _ => layout.ArraySize
        };
        long totalDeclaredBytes = 0;
        var identities = new HashSet<(int Mip, int Slice)>();
        var ranges = new List<(long Start, long End)>(layout.Subresources.Count);

        for (int i = 0; i < layout.Subresources.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureResourceSubresource? item = layout.Subresources[i];
            if (item is null)
            {
                errors.Add($"Subresource {i} is null.");
                continue;
            }
            if (item.MipLevel < 0 || item.MipLevel >= MaximumMipLevels ||
                item.MipLevel > layout.MaximumMipLevel ||
                item.ArraySlice < 0 || item.ArraySlice >= expectedSlices)
            {
                errors.Add($"Subresource {i} has an invalid mip level or array slice.");
                continue;
            }
            if (!identities.Add((item.MipLevel, item.ArraySlice)))
                errors.Add($"Subresource {i} duplicates mip {item.MipLevel}, slice {item.ArraySlice}.");

            int mipWidth = Math.Max(1, layout.Width >> item.MipLevel);
            int mipHeight = layout.Dimension == Xbox360TextureResourceDimension.Texture1D
                ? 1 : Math.Max(1, layout.Height >> item.MipLevel);
            int mipDepth = layout.Dimension == Xbox360TextureResourceDimension.Texture3D
                ? Math.Max(1, layout.Depth >> item.MipLevel) : 1;
            int expectedWidthBlocks = checked((mipWidth + geometry.BlockWidth - 1) / geometry.BlockWidth);
            int expectedHeightBlocks = checked((mipHeight + geometry.BlockHeight - 1) / geometry.BlockHeight);
            int expectedDepthBlocks = layout.Dimension == Xbox360TextureResourceDimension.Texture3D
                ? mipDepth : 1;
            if (item.WidthInBlocks != expectedWidthBlocks ||
                item.HeightInBlocks != expectedHeightBlocks ||
                item.DepthInBlocks != expectedDepthBlocks)
                errors.Add($"Subresource {i} block dimensions do not match its format and mip level.");
            if (item.PitchInBlocks < item.WidthInBlocks ||
                item.PitchInBlocks > 8192 || item.PitchInBlocks % 32 != 0)
                errors.Add($"Subresource {i} pitch must cover its width and be aligned to 32 blocks.");
            if (item.DataOffset < 0 || item.DataLength <= 0)
            {
                errors.Add($"Subresource {i} has an invalid data range.");
                continue;
            }

            long end;
            long minimumBytes;
            try
            {
                end = checked(item.DataOffset + item.DataLength);
                minimumBytes = checked((long)item.PitchInBlocks * item.HeightInBlocks *
                    item.DepthInBlocks * geometry.BytesPerBlock);
                totalDeclaredBytes = checked(totalDeclaredBytes + item.DataLength);
            }
            catch (OverflowException)
            {
                errors.Add($"Subresource {i} byte range or size overflows.");
                continue;
            }
            if (item.DataLength < minimumBytes)
                errors.Add($"Subresource {i} length is smaller than its declared padded-pitch tiled payload.");
            if (end > MaximumPackageBytes)
                errors.Add($"Subresource {i} exceeds the 512 MiB package limit.");

            long regionStart = item.MipLevel == 0 ? layout.BaseDataOffset : layout.MipDataOffset;
            long regionEnd = item.MipLevel == 0 ? baseEnd : mipEnd;
            if (item.DataOffset < regionStart || end > regionEnd)
                errors.Add($"Subresource {i} lies outside its declared base/mip data region.");
            ranges.Add((item.DataOffset, end));
        }

        int expectedMipCount = layout.MaximumMipLevel is >= 0 and < MaximumMipLevels
            ? layout.MaximumMipLevel - layout.MinimumMipLevel + 1 : 0;
        if (expectedMipCount > 0)
        {
            long expectedSubresources = checked((long)expectedMipCount * expectedSlices);
            if (expectedSubresources != layout.Subresources.Count)
                errors.Add("Subresource count does not cover every declared mip and array slice.");
            for (int mip = layout.MinimumMipLevel; mip <= layout.MaximumMipLevel; mip++)
            for (int slice = 0; slice < expectedSlices; slice++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!identities.Contains((mip, slice)))
                    errors.Add($"Missing subresource for mip {mip}, slice {slice}.");
            }
        }

        ranges.Sort(static (a, b) =>
            a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        long furthestRangeEnd = ranges.Count == 0 ? 0 : ranges[0].End;
        for (int i = 1; i < ranges.Count; i++)
        {
            // Compare with the furthest end seen so far, not only the immediately
            // preceding range. A short range nested inside a long range must not
            // hide a later range that still overlaps the long range.
            if (ranges[i].Start < furthestRangeEnd)
                errors.Add("Subresource data ranges overlap.");
            if (ranges[i].End > furthestRangeEnd)
                furthestRangeEnd = ranges[i].End;
        }

        if (totalDeclaredBytes > MaximumPackageBytes)
            errors.Add("Combined subresource lengths exceed the 512 MiB safety limit.");
        return new(errors.Count == 0, packageEnd, errors.AsReadOnly());
    }

    private static int MaximumMipLevelForDimension(int dimension)
    {
        int level = 0;
        while (dimension > 1)
        {
            dimension >>= 1;
            level++;
        }
        return level;
    }

    public static Xbox360TextureResourceFormatGeometry GetGeometry(
        Xbox360TextureResourceFormat format) => format switch
    {
        Xbox360TextureResourceFormat.R8 => new(1, 1, 1),
        Xbox360TextureResourceFormat.RGBA8 => new(1, 1, 4),
        Xbox360TextureResourceFormat.BC1 => new(4, 4, 8),
        Xbox360TextureResourceFormat.BC2 => new(4, 4, 16),
        Xbox360TextureResourceFormat.BC3 => new(4, 4, 16),
        Xbox360TextureResourceFormat.BC5 => new(4, 4, 16),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException(
                        $"Xenos resource layout contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
        }
    }
}
