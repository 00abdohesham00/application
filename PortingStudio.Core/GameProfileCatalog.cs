using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Core;

/// <summary>Versioned on-disk envelope for an extensible engine/game profile.</summary>
public sealed record GameProfileDocument(string Schema, GameProfile Profile);

/// <summary>
/// Deterministic, validated catalog of built-in and user-supplied game profiles.
/// External profiles are descriptive evidence records; loading one never enables
/// an unsupported decoder or promotes a hypothesis to verified support.
/// </summary>
public sealed class GameProfileCatalog
{
    public const string DocumentSchema = "gameprofile.v1";
    public const int MaximumProfileFiles = 512;
    public const int MaximumProfileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly IReadOnlyDictionary<string, GameProfile> _byId;

    private GameProfileCatalog(IEnumerable<GameProfile> profiles)
    {
        var map = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (GameProfile profile in profiles)
        {
            ValidateProfile(profile, profile.Id);
            if (!map.TryAdd(profile.Id, profile))
                throw new InvalidDataException($"Duplicate game profile id '{profile.Id}'. Profile ids are case-insensitive.");
        }

        _byId = map;
        Profiles = map.Values.OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<GameProfile> Profiles { get; }

    public static GameProfileCatalog CreateBuiltIn() => new(PortingStudio.Core.Profiles.All);

    public GameProfile? Find(string id) =>
        _byId.TryGetValue(id, out GameProfile? profile) ? profile : null;

    /// <summary>
    /// Loads top-level *.json profiles from a user-controlled directory and
    /// merges them with built-ins. Any invalid file rejects the catalog rather
    /// than silently dropping a profile the user expected to be active.
    /// </summary>
    public static GameProfileCatalog LoadDirectory(
        string directory,
        IEnumerable<GameProfile>? builtIns = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Game profile directory does not exist: {root}");
        SafeIo.ThrowIfReparseInChain(root);

        string[] files = Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (files.Length > MaximumProfileFiles)
            throw new InvalidDataException($"Game profile directory exceeds the {MaximumProfileFiles} file limit.");

        var profiles = (builtIns ?? PortingStudio.Core.Profiles.All).ToList();
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SafeIo.ThrowIfReparseInChain(file);

            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length <= 0 || stream.Length > MaximumProfileBytes)
                    throw new InvalidDataException($"Profile file size must be between 1 and {MaximumProfileBytes:N0} bytes.");

                byte[] bytes = new byte[checked((int)stream.Length)];
                stream.ReadExactly(bytes);
                cancellationToken.ThrowIfCancellationRequested();

                using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 32
                });
                RejectDuplicateProperties(document.RootElement, file);

                GameProfileDocument? envelope = JsonSerializer.Deserialize<GameProfileDocument>(bytes, JsonOptions);
                if (envelope is null || !string.Equals(envelope.Schema, DocumentSchema, StringComparison.Ordinal))
                    throw new InvalidDataException($"Expected schema '{DocumentSchema}'.");
                if (envelope.Profile is null)
                    throw new InvalidDataException("Profile document has no profile object.");

                ValidateProfile(envelope.Profile, file);
                profiles.Add(envelope.Profile);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException)
            {
                throw new InvalidDataException($"Invalid game profile file '{Path.GetFileName(file)}': {ex.Message}", ex);
            }
        }

        return new GameProfileCatalog(profiles);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 32
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    private static void ValidateProfile(GameProfile? profile, string source)
    {
        if (profile is null)
            throw new InvalidDataException($"Profile in '{source}' is null.");

        static bool ValidText(string? value, int max) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= max && value == value.Trim();

        if (!ValidText(profile.Id, 128) ||
            profile.Id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            throw new InvalidDataException($"Profile id in '{source}' must contain 1-128 ASCII letters, digits, dots, underscores or hyphens.");
        if (!ValidText(profile.Title, 256) || !ValidText(profile.Platform, 64) ||
            !ValidText(profile.EngineFamily, 128) || !ValidText(profile.EngineVariant, 128) ||
            !ValidText(profile.Endianness, 16))
            throw new InvalidDataException($"Profile '{profile.Id}' has a missing, untrimmed or oversized identity field.");
        if (profile.Endianness is not ("unknown" or "little" or "big" or "mixed"))
            throw new InvalidDataException($"Profile '{profile.Id}' has unsupported endianness '{profile.Endianness}'.");
        if (!Enum.IsDefined(profile.Confidence))
            throw new InvalidDataException($"Profile '{profile.Id}' has an unknown confidence level.");
        if (profile.Notes is null || profile.Notes.Count > 128 ||
            profile.Notes.Any(note => !ValidText(note, 2048)))
            throw new InvalidDataException($"Profile '{profile.Id}' notes must contain at most 128 non-empty entries of at most 2,048 characters.");
        if (profile.AssetFamilies is null || profile.AssetFamilies.Count > 128)
            throw new InvalidDataException($"Profile '{profile.Id}' asset-family list is missing or exceeds 128 entries.");

        var assetKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GameAssetFamilyProfile? family in profile.AssetFamilies)
        {
            if (family is null || !ValidText(family.AssetKind, 64) ||
                !ValidText(family.FormatFamily, 256) || !ValidText(family.Endianness, 16) ||
                family.Endianness is not ("unknown" or "little" or "big" or "mixed") ||
                !Enum.IsDefined(family.Confidence) || !ValidText(family.Evidence, 4096))
                throw new InvalidDataException($"Profile '{profile.Id}' contains an invalid asset-family declaration.");
            if (!assetKinds.Add(family.AssetKind))
                throw new InvalidDataException($"Profile '{profile.Id}' repeats asset kind '{family.AssetKind}'.");
        }
    }

    private static void RejectDuplicateProperties(JsonElement element, string source)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Duplicate JSON property '{property.Name}' in '{Path.GetFileName(source)}'.");
                RejectDuplicateProperties(property.Value, source);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, source);
        }
    }
}
