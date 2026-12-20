using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Core;

public static class SceneJson
{
    public const int SchemaVersion = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static string Serialize(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        SceneValidationReport report = SceneValidator.Validate(scene);
        if (!report.IsValid)
            throw new InvalidDataException("Scene validation failed: " +
                string.Join("; ", report.Issues.Select(x => $"{x.Code} at {x.Path}: {x.Message}")));
        return JsonSerializer.Serialize(scene, Options);
    }

    public static SceneModel Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 64
        });
        RejectDuplicateProperties(document.RootElement, "$");
        SceneModel scene = JsonSerializer.Deserialize<SceneModel>(json, Options)
            ?? throw new InvalidDataException("Scene document was empty.");
        SceneValidationReport report = SceneValidator.Validate(scene);
        if (!report.IsValid)
            throw new InvalidDataException("Scene validation failed: " +
                string.Join("; ", report.Issues.Select(x => $"{x.Code} at {x.Path}: {x.Message}")));
        return scene;
    }

    private static void RejectDuplicateProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Duplicate JSON property '{property.Name}' at {path}.");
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
}
