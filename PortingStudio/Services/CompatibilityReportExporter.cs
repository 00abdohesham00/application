
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortingStudio.Models;

namespace PortingStudio.Services;

public static class CompatibilityReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly UTF8Encoding Utf8WithBom = new(true);

    public static void ExportJson(CompatibilityReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidatePath(path);

        string json = JsonSerializer.Serialize(report, JsonOptions);
        WriteAtomically(path, json);
    }

    /// <summary>
    /// Exports issue rows as spreadsheet-friendly CSV. Text cells are quoted and
    /// formula-leading characters are neutralized to reduce CSV injection risk.
    /// </summary>
    public static void ExportIssuesCsv(CompatibilityReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidatePath(path);

        var csv = new StringBuilder();
        csv.AppendLine("Severity,Category,Asset,Finding,Recommendation,CheckStatus");
        foreach (CompatibilityIssue issue in report.Issues ?? [])
        {
            csv.Append(CsvCell(issue.Severity)).Append(',')
                .Append(CsvCell(issue.Category)).Append(',')
                .Append(CsvCell(issue.Asset)).Append(',')
                .Append(CsvCell(issue.Message)).Append(',')
                .Append(CsvCell(issue.Recommendation)).Append(',')
                .Append(CsvCell(issue.CheckStatus)).AppendLine();
        }

        WriteAtomically(path, csv.ToString());
    }

    private static string CsvCell(string? value)
    {
        string safe = value ?? string.Empty;
        if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@' or '\\t' or '\\r')
            safe = "'" + safe;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static void ExportHtml(CompatibilityReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidatePath(path);

        var h = new StringBuilder();

        h.AppendLine("""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>Porting Studio Validation Report</title>
            """);

        h.AppendLine("""
            <style>
            *{box-sizing:border-box}
            body{font:14px "Segoe UI",Arial,sans-serif;background:#10141d;color:#edf1fa;margin:0;padding:28px;line-height:1.55}
            main{max-width:1400px;margin:auto}
            section{background:#1b2330;border:1px solid #344158;border-radius:10px;padding:20px;margin:16px 0;overflow-wrap:anywhere}
            h1,h2{color:#a9bcff}
            h1{font-size:27px}
            h2{font-size:19px;margin-top:0}
            table{width:100%;border-collapse:collapse}
            td,th{text-align:left;padding:10px;border-bottom:1px solid #344158;vertical-align:top}
            th{color:#a9bcff;background:#202b3b}
            tr:last-child td{border-bottom:0}
            .Critical{color:#ff8585;font-weight:600}
            .Warning{color:#ffd27d;font-weight:600}
            .Info{color:#91b5ff}
            .Unknown{color:#c5a7ff}
            .Other{color:#d5dbea}
            .muted{color:#a6b0c2}
            .score{font-size:30px;font-weight:700;margin:12px 0}
            .stats{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:12px;margin-top:18px}
            .stat{background:#202b3b;border:1px solid #344158;border-radius:8px;padding:14px}
            .stat strong{display:block;font-size:22px;color:#a9bcff}
            .stat span{color:#a6b0c2}
            .notice{border-left:4px solid #ffd27d;padding:10px 14px;background:#252b35}
            ul{padding-left:22px}
            li{margin:6px 0}
            footer{color:#8995a9;text-align:center;padding:18px}
            @media(max-width:700px){body{padding:12px}section{padding:14px}table{font-size:12px}td,th{padding:7px}}
            </style>
            </head>
            <body>
            <main>
            """);

        h.AppendLine("<h1>PS4-to-Xbox 360 Porting Studio</h1>");
        h.AppendLine("<p class=\"muted\">Structural asset validation report — not console certification</p>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Validation summary</h2>");

        h.AppendLine($"<p><strong>Profile:</strong> {E(report.ProfileName)}</p>");
        h.AppendLine($"<p><strong>Target platform:</strong> {E(report.TargetPlatform)}</p>");
        h.AppendLine($"<p><strong>Project:</strong> {E(report.RootPath)}</p>");
        h.AppendLine($"<p><strong>Scanned:</strong> {E(report.ScannedAtUtc.ToString("O"))}</p>");
        h.AppendLine($"<p><strong>Validation generated:</strong> {E(report.AnalyzedAtUtc.ToString("O"))}</p>");

        h.AppendLine($"<div class=\"score\">{report.ReadinessScore}/100 — {E(report.Rating)}</div>");
        h.AppendLine($"<p>{E(report.ProfileAssumptions)}</p>");

        h.AppendLine("<div class=\"stats\">");
        AppendStat(h, report.VerifiedCheckCount, "Verified checks");
        AppendStat(h, report.UnknownCheckCount, "Unknown checks");
        AppendStat(h, report.CriticalCount, "Critical findings");
        AppendStat(h, report.WarningCount, "Warnings");
        AppendStat(h, report.Assets?.Count ?? 0, "Assets inspected");
        AppendStat(h, report.Issues?.Count ?? 0, "Total findings");
        AppendStat(h, report.TotalDuplicatePositions, "Duplicate positions");
        AppendStat(h, report.TotalDegenerateTriangles, "Degenerate triangles");
        AppendStat(h, report.TotalInconsistentWindingEdges, "Inconsistent winding edges");
        h.AppendLine("</div>");

        h.AppendLine("<h2>Profile recommendations</h2>");
        h.AppendLine($"<p>Maximum texture edge: {report.RecommendedMaxTextureDimension:N0}px</p>");
        h.AppendLine($"<p>Texture memory budget: {report.RecommendedTextureMemoryBudgetBytes:N0} bytes</p>");
        h.AppendLine($"<p>Recommended triangles per model: {report.RecommendedMaxTrianglesPerModel:N0}</p>");

        h.AppendLine("<p><strong>Preparation outputs:</strong> ");
        h.Append(E(string.Join(", ", report.SupportedPreparationOutputs ?? [])));
        h.AppendLine("</p>");
        h.AppendLine("</section>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Asset inventory and validation</h2>");
        h.AppendLine("<table><thead><tr><th>Asset</th><th>Type</th><th>Structural status</th><th>Platform status</th><th>Details</th></tr></thead><tbody>");

        foreach (var asset in report.Assets ?? [])
        {
            h.AppendLine(
                $"<tr><td>{E(asset.Asset)}</td>" +
                $"<td>{E(asset.AssetType)}</td>" +
                $"<td>{E(asset.StructuralStatus)}</td>" +
                $"<td>{E(asset.PlatformStatus)}</td>" +
                $"<td>{E(AssetDetails(asset))}</td></tr>");
        }

        h.AppendLine("</tbody></table>");
        h.AppendLine("</section>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Issues and recommendations</h2>");
        h.AppendLine("<table><thead><tr><th>Severity</th><th>Category</th><th>Asset</th><th>Finding</th><th>Recommendation</th></tr></thead><tbody>");

        foreach (var issue in report.Issues ?? [])
        {
            string severityClass = SeverityClass(issue.Severity);

            h.AppendLine(
                $"<tr><td class=\"{severityClass}\">{E(issue.Severity)}</td>" +
                $"<td>{E(issue.Category)}</td>" +
                $"<td>{E(issue.Asset)}</td>" +
                $"<td>{E(issue.Message)}</td>" +
                $"<td>{E(issue.Recommendation)}</td></tr>");
        }

        h.AppendLine("</tbody></table>");
        h.AppendLine("</section>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Conversion recommendations</h2>");
        AppendList(h, report.ConversionRecommendations);
        h.AppendLine("</section>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Memory estimates</h2>");
        h.AppendLine($"<p>Decoded texture RGBA base: {report.EstimatedTextureRgbaBytes:N0} bytes</p>");
        h.AppendLine($"<p>Decoded texture full mip chains: {report.EstimatedTextureMipChainBytes:N0} bytes</p>");
        h.AppendLine("<h3>Alternative block-compressed planning totals</h3>");
        h.AppendLine($"<p>BC1: {report.EstimatedTextureBc1MipChainBytes:N0} bytes</p>");
        h.AppendLine($"<p>BC2/DXT3: {report.EstimatedTextureBc2MipChainBytes:N0} bytes</p>");
        h.AppendLine($"<p>BC3: {report.EstimatedTextureBc3MipChainBytes:N0} bytes</p>");
        h.AppendLine($"<p>BC4: {report.EstimatedTextureBc4MipChainBytes:N0} bytes</p>");
        h.AppendLine($"<p>BC5: {report.EstimatedTextureBc5MipChainBytes:N0} bytes</p>");
        h.AppendLine("<p class=\"muted\">RGBA estimates assume uncompressed RGBA8. BC1/BC2/BC3/BC4/BC5 values are logical block-compressed mip-chain comparisons; they do not model Xbox 360 Xenos tiling/swizzling, pitch, alignment, metadata or runtime allocation. Actual platform allocation is unverified.</p>");
        h.AppendLine("</section>");

        h.AppendLine("<section>");
        h.AppendLine("<h2>Checks not performed</h2>");
        AppendList(h, report.ChecksNotPerformed);

        h.AppendLine("<h2>Limitations</h2>");
        AppendList(h, report.Limitations);
        h.AppendLine("</section>");

        h.AppendLine("""
            <footer>
            Generated by PS4-to-Xbox 360 Porting Studio.
            Structural validation does not establish Xbox 360 runtime or hardware compatibility.
            </footer>
            </main>
            </body>
            </html>
            """);

        WriteAtomically(path, h.ToString());
    }

    private static void AppendStat(StringBuilder builder, int value, string label)
    {
        builder.AppendLine(
            $"<div class=\"stat\"><strong>{value:N0}</strong><span>{E(label)}</span></div>");
    }

    private static void AppendList(StringBuilder builder, IEnumerable<string>? items)
    {
        builder.AppendLine("<ul>");

        if (items is not null)
        {
            foreach (string item in items)
            {
                builder.AppendLine($"<li>{E(item)}</li>");
            }
        }

        builder.AppendLine("</ul>");
    }

    private static string AssetDetails(AssetValidationResult asset)
    {
        var details = new List<string>();

        if (asset.Width.HasValue && asset.Height.HasValue)
        {
            details.Add($"Dimensions: {asset.Width} × {asset.Height}");
        }

        if (asset.BitsPerPixel.HasValue)
        {
            details.Add($"Bits per pixel: {asset.BitsPerPixel}");
        }

        if (asset.VertexCount.HasValue)
        {
            details.Add(
                $"Vertices/faces/triangles: {asset.VertexCount}/{asset.FaceCount}/{asset.TriangleCount}");
        }

        if (asset.UniquePositionCount.HasValue)
        {
            details.Add($"Unique positions: {asset.UniquePositionCount:N0}");
        }

        if (asset.DuplicatePositionCount.HasValue)
        {
            details.Add($"Duplicate positions: {asset.DuplicatePositionCount:N0}");
        }

        if (asset.DegenerateTriangleCount.HasValue)
        {
            details.Add($"Degenerate triangles: {asset.DegenerateTriangleCount:N0}");
        }

        if (asset.InconsistentWindingEdgeCount.HasValue)
        {
            details.Add($"Inconsistent winding edges: {asset.InconsistentWindingEdgeCount:N0}");
        }

        if (asset.EstimatedRgbaBytes.HasValue)
        {
            details.Add($"RGBA estimate: {asset.EstimatedRgbaBytes:N0} bytes");
        }

        if (asset.EstimatedMipChainBytes.HasValue)
        {
            details.Add($"Mip-chain estimate: {asset.EstimatedMipChainBytes:N0} bytes");
        }
        if (asset.EstimatedBc1MipChainBytes.HasValue)
        {
            details.Add($"BC1 alternative mip-chain estimate: {asset.EstimatedBc1MipChainBytes:N0} bytes");
        }

        if (asset.EstimatedBc2MipChainBytes.HasValue)
        {
            details.Add($"BC2/DXT3 alternative mip-chain estimate: {asset.EstimatedBc2MipChainBytes:N0} bytes");
        }

        if (asset.EstimatedBc3MipChainBytes.HasValue)
        {
            details.Add($"BC3 alternative mip-chain estimate: {asset.EstimatedBc3MipChainBytes:N0} bytes");
        }

        if (asset.EstimatedBc4MipChainBytes.HasValue)
        {
            details.Add($"BC4 alternative mip-chain estimate: {asset.EstimatedBc4MipChainBytes:N0} bytes");
        }

        if (asset.EstimatedBc5MipChainBytes.HasValue)
        {
            details.Add($"BC5 alternative mip-chain estimate: {asset.EstimatedBc5MipChainBytes:N0} bytes");
        }

        if (asset.Notes is not null)
        {
            details.AddRange(asset.Notes);
        }

        return string.Join("; ", details);
    }

    private static string SeverityClass(string? severity)
    {
        return severity?.Trim().ToLowerInvariant() switch
        {
            "critical" => "Critical",
            "warning" => "Warning",
            "info" => "Info",
            "unknown" => "Unknown",
            _ => "Other"
        };
    }

    private static string E(string? value)
    {
        return WebUtility.HtmlEncode(value ?? string.Empty);
    }

    private static void ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);

        if (string.IsNullOrWhiteSpace(Path.GetFileName(fullPath)))
        {
            throw new ArgumentException(
                "The export path must include a file name.",
                nameof(path));
        }

        if (HasReparsePointInPath(fullPath))
        {
            throw new IOException(
                "The report export path cannot pass through a symbolic link or reparse point.");
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);

        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("The export directory is invalid.", nameof(path));
        }

        if (HasReparsePointInPath(directory))
            throw new IOException("The report export directory cannot pass through a symbolic link or reparse point.");

        Directory.CreateDirectory(directory);
        if (HasReparsePointInPath(directory) || HasReparsePointInPath(fullPath))
            throw new IOException("The report export path changed to a symbolic link or reparse point.");

        string temporaryPath =
            Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8WithBom))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (HasReparsePointInPath(temporaryPath) || HasReparsePointInPath(directory))
                throw new IOException("The report export path changed during writing.");

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;
        if (PathExists(current) && IsReparsePoint(current))
            return true;

        foreach (string segment in fullPath[root.Length..].Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (PathExists(current) && IsReparsePoint(current))
                return true;
        }

        return false;
    }

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}