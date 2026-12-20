using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Core;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _assetSceneDependencyAuditButton;
    private Button? _cancelAssetSceneDependencyAuditButton;
    private CancellationTokenSource? _assetSceneDependencyAuditCancellation;

    private sealed record AssetSceneDependencyAuditReport(
        string Schema,
        DateTimeOffset GeneratedUtc,
        string SourceFileName,
        string SourceSha256,
        bool AssetSceneValid,
        int ValidationErrors,
        int ValidationWarnings,
        AssetSceneDependencyGraph DependencyGraph,
        IReadOnlyList<ValidationFinding> ValidationFindings);

    private void AddAssetSceneDependencyAuditButton(WrapPanel toolbar)
    {
        if (_assetSceneDependencyAuditButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Audit AssetScene Dependencies", StringComparison.OrdinalIgnoreCase))
            {
                _assetSceneDependencyAuditButton = existing;
                _assetSceneDependencyAuditButton.Click -= AuditAssetSceneDependencies_Click;
                _assetSceneDependencyAuditButton.Click += AuditAssetSceneDependencies_Click;
                AddCancelAssetSceneDependencyAuditButton(toolbar);
                return;
            }
        }

        _assetSceneDependencyAuditButton = new Button
        {
            Content = "Audit AssetScene Dependencies",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Validate a typed AssetScene, resolve every mesh/material/texture/skeleton/animation dependency, and export a SHA-256-provenanced JSON report. This does not create native Xbox 360 output."
        };
        _assetSceneDependencyAuditButton.Click += AuditAssetSceneDependencies_Click;
        toolbar.Children.Add(_assetSceneDependencyAuditButton);
        AddCancelAssetSceneDependencyAuditButton(toolbar);
    }

    private void AddCancelAssetSceneDependencyAuditButton(WrapPanel toolbar)
    {
        if (_cancelAssetSceneDependencyAuditButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel AssetScene Audit", StringComparison.OrdinalIgnoreCase))
            {
                _cancelAssetSceneDependencyAuditButton = existing;
                _cancelAssetSceneDependencyAuditButton.Click -= CancelAssetSceneDependencyAudit_Click;
                _cancelAssetSceneDependencyAuditButton.Click += CancelAssetSceneDependencyAudit_Click;
                _cancelAssetSceneDependencyAuditButton.IsEnabled = false;
                return;
            }
        }

        _cancelAssetSceneDependencyAuditButton = new Button
        {
            Content = "Cancel AssetScene Audit",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            IsEnabled = false,
            ToolTip = "Cancel AssetScene dependency analysis and discard its temporary JSON report."
        };
        _cancelAssetSceneDependencyAuditButton.Click += CancelAssetSceneDependencyAudit_Click;
        toolbar.Children.Add(_cancelAssetSceneDependencyAuditButton);
    }

    private async void AuditAssetSceneDependencies_Click(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Select an AssetScene v1 JSON file",
            Filter = "AssetScene v1 (*.assetscene.v1.json)|*.assetscene.v1.json|JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (open.ShowDialog(this) != true) return;

        var save = new SaveFileDialog
        {
            Title = "Save AssetScene dependency audit report",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + ".dependencies.json"
        };
        if (save.ShowDialog(this) != true) return;

        string source = Path.GetFullPath(open.FileName);
        string destination = Path.GetFullPath(save.FileName);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(destination) || Directory.Exists(destination))
        {
            MessageBox.Show(this, "Choose a new report path. The audit never overwrites its source or an existing report.",
                "Invalid report path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _assetSceneDependencyAuditCancellation = cancellation;
        if (_assetSceneDependencyAuditButton is not null) _assetSceneDependencyAuditButton.IsEnabled = false;
        if (_cancelAssetSceneDependencyAuditButton is not null) _cancelAssetSceneDependencyAuditButton.IsEnabled = true;
        StatusText.Text = "Validating AssetScene and resolving dependencies…";
        string? temporary = null;
        try
        {
            AssetSceneDependencyAuditReport report = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var info = new FileInfo(source);
                if (info.Length is <= 0 or > 512L * 1024 * 1024)
                    throw new InvalidDataException("AssetScene file is empty or exceeds the 512 MiB desktop audit limit.");
                FileSystemPathSafety.RejectReparsePoints(source, "AssetScene dependency audit source");
                AssetScene scene = AssetSceneJson.Read(source);
                ValidationReport validation = AssetSceneValidator.Validate(scene, cancellation.Token);
                AssetSceneDependencyGraph graph = AssetSceneDependencyGraphBuilder.Build(scene);
                cancellation.Token.ThrowIfCancellationRequested();
                string hash;
                using (var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    hash = Convert.ToHexString(SHA256.HashData(stream));
                return new AssetSceneDependencyAuditReport(
                    "PortingStudio.AssetSceneDependencyAudit.v1",
                    DateTimeOffset.UtcNow,
                    Path.GetFileName(source),
                    hash,
                    validation.IsValid,
                    validation.ErrorCount,
                    validation.WarningCount,
                    graph,
                    validation.Findings);
            }, cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            string parent = Path.GetDirectoryName(destination)
                ?? throw new IOException("The report destination directory could not be determined.");
            Directory.CreateDirectory(parent);
            FileSystemPathSafety.RejectReparsePoints(parent, "AssetScene dependency report directory");
            temporary = Path.Combine(parent, "." + Path.GetFileName(destination) + "." +
                Guid.NewGuid().ToString("N") + ".tmp");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report,
                new JsonSerializerOptions { WriteIndented = true });
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, false);
            temporary = null;

            string summary =
                "ASSETSCENE DEPENDENCY AUDIT COMPLETE\n\n" +
                $"Source: {report.SourceFileName}\n" +
                $"Source SHA-256: {report.SourceSha256}\n" +
                $"AssetScene validation: {(report.AssetSceneValid ? "PASSED" : "FAILED")}\n" +
                $"Validation errors / warnings: {report.ValidationErrors:N0} / {report.ValidationWarnings:N0}\n" +
                $"Assets inventoried: {report.DependencyGraph.Nodes.Count:N0}\n" +
                $"Dependencies: {report.DependencyGraph.Edges.Count:N0}\n" +
                $"Resolved / unresolved: {report.DependencyGraph.Edges.Count - report.DependencyGraph.UnresolvedReferenceCount:N0} / {report.DependencyGraph.UnresolvedReferenceCount:N0}\n" +
                $"Dependency closed: {(report.DependencyGraph.IsDependencyClosed ? "YES" : "NO")}\n\n" +
                $"Report: {destination}\n\n" +
                "This is a typed intermediate-data audit, not Xbox 360 native-build or game-playability certification.";
            InspectionText.Text = summary;
            StatusText.Text = report.AssetSceneValid && report.DependencyGraph.IsDependencyClosed
                ? "AssetScene dependency audit passed"
                : "AssetScene dependency audit found issues";
            MessageBox.Show(this, summary, "AssetScene dependency audit",
                MessageBoxButton.OK, report.AssetSceneValid && report.DependencyGraph.IsDependencyClosed
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "AssetScene dependency audit cancelled";
            FooterText.Text = "Temporary report data was discarded; the source AssetScene was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "AssetScene dependency audit failed";
            MessageBox.Show(this, "The AssetScene dependency audit could not be completed:\n\n" + ex.Message,
                "AssetScene dependency audit error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary))
            {
                try { File.Delete(temporary); } catch (IOException) { }
            }
            _assetSceneDependencyAuditCancellation = null;
            if (_assetSceneDependencyAuditButton is not null) _assetSceneDependencyAuditButton.IsEnabled = true;
            if (_cancelAssetSceneDependencyAuditButton is not null) _cancelAssetSceneDependencyAuditButton.IsEnabled = false;
        }
    }

    private void CancelAssetSceneDependencyAudit_Click(object sender, RoutedEventArgs e)
    {
        _assetSceneDependencyAuditCancellation?.Cancel();
        if (_cancelAssetSceneDependencyAuditButton is not null)
            _cancelAssetSceneDependencyAuditButton.IsEnabled = false;
        StatusText.Text = "Cancelling AssetScene dependency audit…";
    }
}
