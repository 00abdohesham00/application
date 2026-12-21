using System.Text.Json;

namespace PortingStudio.Services;

public sealed record SkeletalInterchangeDocument(
    string Schema,
    SkeletalMeshData Mesh,
    SkeletalAnimationClip? Animation);

public sealed record SkeletalInterchangeLoadResult(
    SkeletalInterchangeDocument Document,
    SkeletalMeshValidationReport MeshReport,
    SkeletalAnimationValidationReport? AnimationReport);

/// <summary>
/// Reads and writes a bounded, engine-neutral JSON interchange for skeletal
/// meshes and optional local-space animation. This is not a proprietary game
/// asset decoder or an Xbox 360-native skinning format.
/// </summary>
public sealed class SkeletalInterchangeFileService
{
    public const string LegacySchema = "PortingStudio.SkeletalInterchange.v1";
    public const string CurrentSchema = "PortingStudio.SkeletalInterchange.v2";
    public const long MaximumFileBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        IncludeFields = true,
        MaxDepth = 64
    };

    private readonly SkeletalMeshDataValidator _meshValidator = new();
    private readonly SkeletalAnimationDataValidator _animationValidator = new();

    public void Save(
        string path,
        SkeletalMeshData mesh,
        SkeletalAnimationClip? animation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(mesh);
        cancellationToken.ThrowIfCancellationRequested();

        _meshValidator.Validate(mesh, cancellationToken);
        if (animation is not null)
            _animationValidator.Validate(animation, mesh.Joints.Count, cancellationToken);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("The skeletal interchange output directory does not exist.");

        FileSystemPathSafety.RejectReparsePoints(directory, "Skeletal interchange output directory");
        if (File.Exists(fullPath))
            FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal interchange output file");

        var document = new SkeletalInterchangeDocument(CurrentSchema, mesh, animation);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        if (payload.Length == 0 || payload.LongLength > MaximumFileBytes)
            throw new InvalidDataException($"Skeletal interchange output exceeds the {MaximumFileBytes / (1024 * 1024)} MiB file limit.");

        string temporaryPath = Path.Combine(directory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public SkeletalInterchangeLoadResult Load(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Skeletal interchange file was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal interchange input file");

        byte[] payload;
        try
        {
            using var stream = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > MaximumFileBytes)
                throw new InvalidDataException(
                    $"Skeletal interchange file must be between 1 byte and {MaximumFileBytes / (1024 * 1024)} MiB.");

            payload = new byte[checked((int)stream.Length)];
            int offset = 0;
            while (offset < payload.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = stream.Read(payload, offset,
                    Math.Min(128 * 1024, payload.Length - offset));
                if (read == 0)
                    throw new EndOfStreamException("Skeletal interchange file ended before its declared length.");
                offset += read;
            }
            if (stream.ReadByte() != -1 || stream.Length != payload.LongLength)
                throw new IOException("Skeletal interchange file changed while it was being read.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        SkeletalInterchangeDocument? document;
        try
        {
            using JsonDocument json = JsonDocument.Parse(
                payload, new JsonDocumentOptions { MaxDepth = 64 });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                HasDuplicateProperties(json.RootElement))
                throw new InvalidDataException(
                    "Skeletal interchange JSON must be an object without duplicate property names.");
            document = json.RootElement.Deserialize<SkeletalInterchangeDocument>(JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Skeletal interchange JSON is malformed or incompatible.", ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (document is null ||
            (document.Schema != CurrentSchema && document.Schema != LegacySchema) ||
            document.Mesh is null)
            throw new InvalidDataException("Skeletal interchange schema or required mesh data is missing or unsupported.");

        SkeletalMeshValidationReport meshReport =
            _meshValidator.Validate(document.Mesh, cancellationToken);
        SkeletalAnimationValidationReport? animationReport = document.Animation is null
            ? null
            : _animationValidator.Validate(
                document.Animation, document.Mesh.Joints.Count, cancellationToken);

        return new SkeletalInterchangeLoadResult(document, meshReport, animationReport);
    }

    private static bool HasDuplicateProperties(JsonElement root)
    {
        var pending = new Stack<JsonElement>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            JsonElement current = pending.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in current.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                        return true;
                    pending.Push(property.Value);
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in current.EnumerateArray())
                    pending.Push(item);
            }
        }
        return false;
    }
}
