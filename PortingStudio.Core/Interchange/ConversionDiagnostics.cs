namespace PortingStudio.Core;

/// <summary>What happened to a piece of information during conversion. Nothing is ever dropped without one of these.</summary>
public enum DiagnosticKind
{
    /// <summary>Value was converted to an equivalent representation (e.g. 16-bit indices widened to 32-bit).</summary>
    Transformed,
    /// <summary>Value is an estimate or default; the true value was not available.</summary>
    Approximated,
    /// <summary>The target representation cannot express this concept.</summary>
    Unsupported,
    /// <summary>Required input was absent, so the dependent asset could not be produced.</summary>
    Missing,
    /// <summary>Information (or a whole asset) is not present in any output.</summary>
    Discarded,
    /// <summary>The target view cannot hold it; it is preserved in the sidecar/buffer set instead.</summary>
    Relocated,
    /// <summary>Input is inconsistent or fails validation.</summary>
    Invalid,
}

public sealed record ConversionDiagnostic(DiagnosticKind Kind, Severity Severity, string Code, string AssetId, string Message);

public sealed class ConversionReport
{
    private readonly List<ConversionDiagnostic> _items = new();
    public IReadOnlyList<ConversionDiagnostic> Items => _items;
    public bool HasErrors => _items.Any(d => d.Severity == Severity.Error);
    public int Count(DiagnosticKind k) => _items.Count(d => d.Kind == k);
    public bool Has(string code) => _items.Any(d => d.Code == code);
    public IEnumerable<ConversionDiagnostic> For(string assetId) => _items.Where(d => d.AssetId == assetId);

    public void Add(DiagnosticKind kind, Severity severity, string code, string assetId, string message)
    {
        // identical repeats (same code+asset+message) are collapsed to keep reports readable and deterministic
        var d = new ConversionDiagnostic(kind, severity, code, assetId, message);
        if (!_items.Contains(d)) _items.Add(d);
    }
    public void Info(DiagnosticKind k, string code, string id, string msg) => Add(k, Severity.Info, code, id, msg);
    public void Warn(DiagnosticKind k, string code, string id, string msg) => Add(k, Severity.Warning, code, id, msg);
    public void Error(DiagnosticKind k, string code, string id, string msg) => Add(k, Severity.Error, code, id, msg);
}

public sealed record ConversionOptions
{
    /// <summary>Overrides SceneModel.SourceGame; defaults to the AssetScene game profile id, else "unknown".</summary>
    public string? SourceGame { get; init; }
    /// <summary>Overrides SceneModel.SourceAsset; defaults to the AssetScene name.</summary>
    public string? SourceAsset { get; init; }
    /// <summary>
    /// When false (default) assets whose true data is not available are skipped with an error.
    /// When true, documented defaults may be used (identity bind pose, default material state) and are reported as Approximated.
    /// </summary>
    public bool AllowApproximation { get; init; }
}
