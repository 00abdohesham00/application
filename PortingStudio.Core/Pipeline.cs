using System.Diagnostics;
using System.Text.Json;

namespace PortingStudio.Core;

public enum StageStatus { Succeeded, SucceededWithWarnings, Skipped, Failed, Cancelled }

public sealed record StageOutcome(StageStatus Status, string Message, IReadOnlyList<string>? Warnings = null)
{
    public static StageOutcome Ok(string message = "ok") => new(StageStatus.Succeeded, message);
    public static StageOutcome Fail(string message) => new(StageStatus.Failed, message);
}

public sealed record StageResult(string Stage, StageStatus Status, string Message, double Seconds, IReadOnlyList<string> Warnings);
public sealed record PipelineProgress(int StageIndex, int StageCount, string Stage, string State);

public sealed class PipelineContext
{
    public PipelineContext(string stagingDirectory, IReadOnlyDictionary<string, string> settings)
    { StagingDirectory = stagingDirectory; Settings = settings; }
    /// <summary>Sibling of the final output folder; everything is written here and published atomically on success.</summary>
    public string StagingDirectory { get; }
    public IReadOnlyDictionary<string, string> Settings { get; }
    public AssetScene? Scene { get; set; }
    public ValidationReport Validation { get; } = new();
    public Dictionary<string, string> OutputHashes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, object> Items { get; } = new(StringComparer.Ordinal);
}

public interface IPipelineStage
{
    string Name { get; }
    StageOutcome Run(PipelineContext ctx, CancellationToken ct);
}

public sealed record RunRecord(string Schema, string ToolVersion, DateTime StartedUtc, DateTime FinishedUtc, bool Success,
    IReadOnlyDictionary<string, string> Settings, IReadOnlyList<StageResult> Stages, IReadOnlyDictionary<string, string> OutputHashes);

public sealed record PipelineResult(bool Success, bool Cancelled, string? PublishedDirectory, IReadOnlyList<StageResult> Stages, RunRecord? Record);

/// <summary>Runs stages in order with staging, cancellation, failure cleanup and atomic publication.</summary>
public sealed class PipelineRunner
{
    public const string ToolVersion = "core-0.1";
    private readonly IReadOnlyList<IPipelineStage> _stages;
    public PipelineRunner(IEnumerable<IPipelineStage> stages) { _stages = stages.ToList(); }

    public PipelineResult Run(string outputDirectory, IReadOnlyDictionary<string, string>? settings = null,
        IProgress<PipelineProgress>? progress = null, CancellationToken ct = default)
    {
        settings ??= new Dictionary<string, string>();
        var finalDir = Path.GetFullPath(outputDirectory);
        SafeIo.ThrowIfReparseInChain(finalDir);
        if (Directory.Exists(finalDir) || File.Exists(finalDir)) throw new IOException("Output already exists; refusing to overwrite: " + finalDir);
        var parent = Path.GetDirectoryName(finalDir) ?? throw new IOException("Invalid output path.");
        Directory.CreateDirectory(parent);
        SafeIo.ThrowIfReparseInChain(parent);

        var staging = finalDir + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        var ctx = new PipelineContext(staging, settings);
        var results = new List<StageResult>();
        var started = DateTime.UtcNow;
        bool ok = true, cancelled = false;
        try
        {
            for (int i = 0; i < _stages.Count; i++)
            {
                var st = _stages[i];
                progress?.Report(new PipelineProgress(i, _stages.Count, st.Name, "running"));
                var sw = Stopwatch.StartNew();
                StageOutcome o;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    o = st.Run(ctx, ct);
                }
                catch (OperationCanceledException) { o = new StageOutcome(StageStatus.Cancelled, "Cancelled."); }
                catch (Exception ex) { o = StageOutcome.Fail($"{ex.GetType().Name}: {ex.Message}"); }
                results.Add(new StageResult(st.Name, o.Status, o.Message, sw.Elapsed.TotalSeconds, o.Warnings ?? Array.Empty<string>()));
                progress?.Report(new PipelineProgress(i, _stages.Count, st.Name, o.Status.ToString()));
                if (o.Status == StageStatus.Cancelled) { cancelled = true; ok = false; break; }
                if (o.Status == StageStatus.Failed) { ok = false; break; }
            }
            if (!ok) { TryDelete(staging); return new PipelineResult(false, cancelled, null, results, null); }

            var record = new RunRecord("runrecord.v1", ToolVersion, started, DateTime.UtcNow, true, settings, results, ctx.OutputHashes);
            File.WriteAllBytes(Path.Combine(staging, "run-record.json"),
                JsonSerializer.SerializeToUtf8Bytes(record, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
            if (Directory.Exists(finalDir)) throw new IOException("Output appeared during processing; refusing to overwrite.");
            Directory.Move(staging, finalDir);
            return new PipelineResult(true, false, finalDir, results, record);
        }
        catch { TryDelete(staging); throw; }
    }

    private static void TryDelete(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

/// <summary>Runs the AssetSceneValidator; fails the pipeline on errors and surfaces warnings.</summary>
public sealed class ValidateSceneStage : IPipelineStage
{
    public string Name => "validate-scene";
    public StageOutcome Run(PipelineContext ctx, CancellationToken ct)
    {
        if (ctx.Scene == null) return StageOutcome.Fail("No scene was produced by earlier stages.");
        var r = AssetSceneValidator.Validate(ctx.Scene, ct);
        ctx.Validation.Merge(r);
        if (!r.IsValid) return StageOutcome.Fail($"{r.ErrorCount} validation error(s): " + string.Join("; ", r.Findings.Where(f => f.Severity == Severity.Error).Take(5).Select(f => f.RuleId + " " + f.Location)));
        var w = r.Findings.Where(f => f.Severity == Severity.Warning).Select(f => f.RuleId + ": " + f.Message).ToList();
        return w.Count > 0 ? new StageOutcome(StageStatus.SucceededWithWarnings, "valid with warnings", w) : StageOutcome.Ok("valid");
    }
}

/// <summary>Writes assetscene.v1.json and records its SHA-256, then re-reads it to prove the round trip.</summary>
public sealed class WriteSceneStage : IPipelineStage
{
    public string Name => "write-scene";
    public StageOutcome Run(PipelineContext ctx, CancellationToken ct)
    {
        if (ctx.Scene == null) return StageOutcome.Fail("No scene to write.");
        var bytes = AssetSceneJson.Serialize(ctx.Scene, indented: true);
        var path = Path.Combine(ctx.StagingDirectory, "assetscene.v1.json");
        File.WriteAllBytes(path, bytes);
        var back = AssetSceneJson.Read(path);
        if (!AssetSceneJson.Serialize(back, true).AsSpan().SequenceEqual(bytes)) return StageOutcome.Fail("Read-back of assetscene.v1.json differs from what was written.");
        string sceneHash = SafeIo.Sha256Hex(bytes);
        var graph = AssetSceneDependencyGraphBuilder.Build(back);
        if (!graph.IsDependencyClosed)
            return StageOutcome.Fail($"Dependency graph contains {graph.UnresolvedReferenceCount} unresolved reference(s) after validation.");
        var manifest = new AssetSceneDependencyManifest("assetscene.dependencies.v1", sceneHash, graph);
        var manifestOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, manifestOptions);
        string manifestPath = Path.Combine(ctx.StagingDirectory, "assetscene.dependencies.v1.json");
        File.WriteAllBytes(manifestPath, manifestBytes);
        var manifestBack = JsonSerializer.Deserialize<AssetSceneDependencyManifest>(manifestBytes, manifestOptions);
        if (manifestBack is null ||
            !JsonSerializer.SerializeToUtf8Bytes(manifestBack, manifestOptions).AsSpan().SequenceEqual(manifestBytes) ||
            manifestBack.AssetSceneSha256 != sceneHash ||
            !manifestBack.Graph.IsDependencyClosed ||
            manifestBack.Graph.Edges.Count != graph.Edges.Count)
            return StageOutcome.Fail("Dependency manifest read-back or source-hash linkage failed.");
        ctx.OutputHashes["assetscene.v1.json"] = sceneHash;
        ctx.OutputHashes["assetscene.dependencies.v1.json"] = SafeIo.Sha256Hex(manifestBytes);
        return StageOutcome.Ok($"AssetScene and {graph.Edges.Count} typed dependency edge(s) written and read back.");
    }
}

public sealed record AssetSceneDependencyManifest(
    string Schema,
    string AssetSceneSha256,
    AssetSceneDependencyGraph Graph);
