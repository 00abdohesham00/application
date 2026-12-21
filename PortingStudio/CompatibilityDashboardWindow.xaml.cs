using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class CompatibilityDashboardWindow : Window
{
    private readonly CompatibilityReport _report;

    public CompatibilityDashboardWindow(CompatibilityReport report)
    {
        InitializeComponent();

        _report = report ?? throw new ArgumentNullException(nameof(report));

        PopulateDashboard();
    }

    private void PopulateDashboard()
    {
        ScoreText.Text = _report.ReadinessScore.ToString();
        RatingText.Text = _report.Rating;
        ReadinessProgress.Value = _report.ReadinessScore;

        ProjectPathText.Text = _report.RootPath;

        IssueSummaryText.Text =
            $"{_report.CriticalCount} critical issue(s)   |   " +
            $"{_report.WarningCount} warning(s)   |   " +
            $"{_report.InfoCount} informational finding(s)";

        ModelCountText.Text = _report.ObjModelCount.ToString("N0");
        ValidModelCountText.Text = _report.ValidObjModelCount.ToString("N0");
        VertexCountText.Text = _report.TotalVertices.ToString("N0");
        FaceCountText.Text = _report.TotalFaces.ToString("N0");
        TriangleCountText.Text = _report.TotalTriangles.ToString("N0");
        InvalidFaceCountText.Text = _report.InvalidFaces.ToString("N0");
        PpmTextureCountText.Text = _report.PpmTextureCount.ToString("N0");
        OtherTextureCountText.Text = _report.UnsupportedTextureCount.ToString("N0");

        MaterialSummaryText.Text =
            $"Material libraries referenced: {_report.MaterialLibraryCount:N0}   |   " +
            $"Missing libraries: {_report.MissingMaterialLibraries:N0}   |   " +
            $"Missing material definitions: {_report.MissingMaterialDefinitions:N0}   |   " +
            $"Missing material textures: {_report.MissingMaterialTextures:N0}";

        MemorySummaryText.Text =
            $"PPM RGBA base: {FormatBytes(_report.EstimatedPpmRgbaBytes)}   |   " +
            $"PPM RGBA mip chain: {FormatBytes(_report.EstimatedPpmRgbaWithMipmapsBytes)}" +
            Environment.NewLine +
            $"All inspected textures — alternative logical mip-chain estimates: " +
            $"RGBA {FormatBytes(_report.EstimatedTextureMipChainBytes)}   |   " +
            $"BC1 {FormatBytes(_report.EstimatedTextureBc1MipChainBytes)}   |   " +
            $"BC2 {FormatBytes(_report.EstimatedTextureBc2MipChainBytes)}   |   " +
            $"BC3 {FormatBytes(_report.EstimatedTextureBc3MipChainBytes)}   |   " +
            $"BC4 {FormatBytes(_report.EstimatedTextureBc4MipChainBytes)}   |   " +
            $"BC5 {FormatBytes(_report.EstimatedTextureBc5MipChainBytes)}" +
            Environment.NewLine +
            "Compressed-format figures are alternatives, not simultaneous allocations or confirmed console-compatible layouts.";

        IssueCountText.Text = $"{_report.Issues.Count:N0} finding(s)";
        IssueGrid.ItemsSource = _report.Issues
            .OrderByDescending(issue => SeverityRank(issue.Severity))
            .ThenBy(issue => issue.Category)
            .ToList();
    }

    private static int SeverityRank(string severity)
    {
        return severity switch
        {
            "Critical" => 3,
            "Warning" => 2,
            "Info" => 1,
            _ => 0
        };
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = Math.Max(0, bytes);
        int index = 0;

        while (size >= 1024 && index < units.Length - 1)
        {
            size /= 1024;
            index++;
        }

        return $"{size:0.##} {units[index]}";
    }

    private void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new()
        {
            Title = "Export Compatibility Report",
            Filter = "HTML report (*.html)|*.html",
            FileName = $"PortingStudio-Compatibility-{DateTime.Now:yyyyMMdd-HHmmss}.html",
            DefaultExt = ".html",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            File.WriteAllText(
                dialog.FileName,
                BuildHtmlReport(),
                new UTF8Encoding(true));

            MessageBox.Show(
                $"HTML report exported successfully:\n{dialog.FileName}",
                "Report exported",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "HTML export failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new()
        {
            Title = "Export Compatibility Issues",
            Filter = "CSV spreadsheet (*.csv)|*.csv",
            FileName = $"PortingStudio-Issues-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            CompatibilityReportExporter.ExportIssuesCsv(_report, dialog.FileName);
            MessageBox.Show(
                $"CSV issues exported successfully:\\n{dialog.FileName}",
                "CSV exported",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "CSV export failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private string BuildHtmlReport()
    {
        StringBuilder html = new();

        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine("<title>Porting Studio Compatibility Report</title>");
        html.AppendLine("""
<style>
body{font-family:Segoe UI,Arial,sans-serif;background:#10141d;color:#edf1fa;margin:0;padding:32px}
main{max-width:1200px;margin:auto}
h1,h2{color:#a9bcff}
.card{background:#1b2330;border:1px solid #344158;border-radius:12px;padding:18px;margin:14px 0}
.score{font-size:48px;font-weight:700;color:#8be0b0}
.muted{color:#a6b0c2}
.metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:12px}
.metric{background:#202b3b;padding:14px;border-radius:8px}
.metric strong{display:block;font-size:24px;margin-top:8px}
table{width:100%;border-collapse:collapse;background:#1b2330}
th,td{text-align:left;padding:10px;border-bottom:1px solid #344158;vertical-align:top}
th{background:#29364a}
.Critical{color:#ff8585}.Warning{color:#ffd27d}.Info{color:#91b5ff}
</style></head><body><main>
""");

        html.AppendLine("<h1>PS4-to-Xbox 360 Porting Studio</h1>");
        html.AppendLine("<p class=\"muted\">Structural asset-readiness report</p>");

        html.AppendLine("<section class=\"card\">");
        html.AppendLine($"<div class=\"score\">{_report.ReadinessScore}/100</div>");
        html.AppendLine($"<h2>{WebUtility.HtmlEncode(_report.Rating)}</h2>");
        html.AppendLine($"<p>Project: {WebUtility.HtmlEncode(_report.RootPath)}</p>");
        html.AppendLine($"<p class=\"muted\">Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}</p>");
        html.AppendLine("</section>");

        html.AppendLine("<section class=\"card\"><h2>Asset Metrics</h2><div class=\"metrics\">");

        AddMetric(html, "OBJ models", _report.ObjModelCount);
        AddMetric(html, "Valid models", _report.ValidObjModelCount);
        AddMetric(html, "Vertices", _report.TotalVertices);
        AddMetric(html, "Faces", _report.TotalFaces);
        AddMetric(html, "Triangles", _report.TotalTriangles);
        AddMetric(html, "Invalid faces", _report.InvalidFaces);
        AddMetric(html, "PPM textures", _report.PpmTextureCount);
        AddMetric(html, "Other texture formats", _report.UnsupportedTextureCount);

        html.AppendLine("</div></section>");

        html.AppendLine("<section class=\"card\"><h2>Material Dependencies</h2>");
        html.AppendLine($"<p>Material libraries referenced: {_report.MaterialLibraryCount:N0}</p>");
        html.AppendLine($"<p>Missing material libraries: {_report.MissingMaterialLibraries:N0}</p>");
        html.AppendLine($"<p>Missing material definitions: {_report.MissingMaterialDefinitions:N0}</p>");
        html.AppendLine($"<p>Missing material textures: {_report.MissingMaterialTextures:N0}</p>");
        html.AppendLine("</section>");

        html.AppendLine("<section class=\"card\"><h2>Estimated Texture Memory</h2>");
        html.AppendLine($"<p>RGBA base-level estimate: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedPpmRgbaBytes))}</p>");
        html.AppendLine($"<p>PPM RGBA estimate with mipmaps: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedPpmRgbaWithMipmapsBytes))}</p>");
        html.AppendLine($"<p>All inspected textures — alternative logical mip-chain estimates:</p>");
        html.AppendLine($"<ul><li>RGBA: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureMipChainBytes))}</li>");
        html.AppendLine($"<li>BC1: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureBc1MipChainBytes))}</li>");
        html.AppendLine($"<li>BC2: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureBc2MipChainBytes))}</li>");
        html.AppendLine($"<li>BC3: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureBc3MipChainBytes))}</li>");
        html.AppendLine($"<li>BC4: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureBc4MipChainBytes))}</li>");
        html.AppendLine($"<li>BC5: {WebUtility.HtmlEncode(FormatBytes(_report.EstimatedTextureBc5MipChainBytes))}</li></ul>");
        html.AppendLine("<p class=\"muted\">Compressed-format figures are alternatives, not simultaneous allocations or confirmed console-compatible layouts. Actual memory depends on destination formats, Xenos layout, alignment, mip policy and runtime allocation.</p>");
        html.AppendLine("</section>");

        html.AppendLine("<section class=\"card\"><h2>Issues and Recommendations</h2>");
        html.AppendLine("<table><thead><tr><th>Severity</th><th>Category</th><th>Asset</th><th>Finding</th><th>Recommendation</th></tr></thead><tbody>");

        foreach (CompatibilityIssue issue in _report.Issues)
        {
            html.Append("<tr>");
            html.Append($"<td class=\"{WebUtility.HtmlEncode(issue.Severity)}\">{WebUtility.HtmlEncode(issue.Severity)}</td>");
            html.Append($"<td>{WebUtility.HtmlEncode(issue.Category)}</td>");
            html.Append($"<td>{WebUtility.HtmlEncode(issue.Asset)}</td>");
            html.Append($"<td>{WebUtility.HtmlEncode(issue.Message)}</td>");
            html.Append($"<td>{WebUtility.HtmlEncode(issue.Recommendation)}</td>");
            html.AppendLine("</tr>");
        }

        html.AppendLine("</tbody></table></section>");
        html.AppendLine("<p class=\"muted\">This report evaluates structural asset readiness only. It does not certify actual Xbox 360 compatibility or replace testing in the target engine and hardware environment.</p>");
        html.AppendLine("</main></body></html>");

        return html.ToString();
    }

    private static void AddMetric(StringBuilder html, string label, int value)
    {
        html.AppendLine(
            $"<div class=\"metric\"><span>{WebUtility.HtmlEncode(label)}</span>" +
            $"<strong>{value:N0}</strong></div>");
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
