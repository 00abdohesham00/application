using PortingStudio.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _meshTopologyButton;
    private Button? _meshTopologyCancelButton;
    private CancellationTokenSource? _meshTopologyCancellation;
    private string? _currentTopologyObjPath;
    private int _meshTopologyInitializationAttempts;

    private void SetCurrentTopologyObjPath(string path)
    {
        _currentTopologyObjPath = Path.GetFullPath(path);
    }

    private void InitializeMeshTopologyFeature()
    {
        if (!IsLoaded ||
            (_meshTopologyButton != null && _meshTopologyCancelButton != null))
            return;

        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);

        if (toolbar == null)
        {
            if (_meshTopologyInitializationAttempts++ < 12)
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(InitializeMeshTopologyFeature));
            }

            return;
        }

        foreach (UIElement child in toolbar.Children)
        {
            if (child is not Button existing)
                continue;

            string label = existing.Content?.ToString() ?? string.Empty;
            if (string.Equals(label, "Mesh Topology", StringComparison.OrdinalIgnoreCase))
            {
                _meshTopologyButton = existing;
                _meshTopologyButton.Click -= MeshTopologyButton_Click;
                _meshTopologyButton.Click += MeshTopologyButton_Click;
            }
            else if (string.Equals(label, "Cancel Topology", StringComparison.OrdinalIgnoreCase))
            {
                _meshTopologyCancelButton = existing;
                _meshTopologyCancelButton.Click -= MeshTopologyCancelButton_Click;
                _meshTopologyCancelButton.Click += MeshTopologyCancelButton_Click;
            }
        }

        if (_meshTopologyButton == null)
        {
            _meshTopologyButton = new Button
            {
                Content = "Mesh Topology",
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(3),
                ToolTip = "Analyze OBJ mesh connectivity, boundary edges, non-manifold edges, duplicate faces, isolated vertices, and zero-length edges."
            };
            _meshTopologyButton.Click += MeshTopologyButton_Click;
            toolbar.Children.Add(_meshTopologyButton);
        }

        if (_meshTopologyCancelButton == null)
        {
            _meshTopologyCancelButton = new Button
            {
                Content = "Cancel Topology",
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(3),
                IsEnabled = false,
                ToolTip = "Cancel the current mesh topology analysis."
            };
            _meshTopologyCancelButton.Click += MeshTopologyCancelButton_Click;
            toolbar.Children.Add(_meshTopologyCancelButton);
        }
    }

    private async void MeshTopologyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null ||
            string.IsNullOrWhiteSpace(_currentTopologyObjPath) ||
            !File.Exists(_currentTopologyObjPath))
        {
            MessageBox.Show(
                this,
                "Load an OBJ model before running topology analysis.",
                "No OBJ model loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_meshTopologyButton != null)
            _meshTopologyButton.IsEnabled = false;
        if (_meshTopologyCancelButton != null)
            _meshTopologyCancelButton.IsEnabled = true;

        using var cancellation = new CancellationTokenSource();
        _meshTopologyCancellation = cancellation;

        try
        {
            StatusText.Text = "Analyzing mesh topology...";

            string path = _currentTopologyObjPath;
            MeshTopologyResult result = await Task.Run(
                () => new MeshTopologyAnalyzer().Analyze(path, cancellation.Token),
                cancellation.Token);

            ShowMeshTopologyReport(result, path);

            StatusText.Text =
                $"Topology analysis complete: {result.Issues.Count} issue category/categories reported.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "Mesh topology analysis cancelled.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Topology analysis could not be completed:\n\n" + ex.Message,
                "Mesh topology error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);

            StatusText.Text = "Mesh topology analysis failed";
        }
        finally
        {
            if (ReferenceEquals(_meshTopologyCancellation, cancellation))
                _meshTopologyCancellation = null;
            if (_meshTopologyCancelButton != null)
                _meshTopologyCancelButton.IsEnabled = false;
            if (_meshTopologyButton != null)
                _meshTopologyButton.IsEnabled = true;
        }
    }

    private void MeshTopologyCancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_meshTopologyCancellation is { IsCancellationRequested: false } cancellation)
        {
            cancellation.Cancel();
            if (_meshTopologyCancelButton != null)
                _meshTopologyCancelButton.IsEnabled = false;
            StatusText.Text = "Cancelling mesh topology analysis...";
        }
    }

    private void ShowMeshTopologyReport(MeshTopologyResult result, string path)
    {
        var window = new Window
        {
            Title = "Mesh Topology Analysis",
            Owner = this,
            Width = 900,
            Height = 690,
            MinWidth = 680,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(24, 28, 36))
        };

        var root = new Grid
        {
            Margin = new Thickness(18)
        };

        root.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = "MESH TOPOLOGY REPORT",
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 5)
        };

        Grid.SetRow(heading, 0);
        root.Children.Add(heading);

        var subtitle = new TextBlock
        {
            Text = Path.GetFileName(path) +
                   "  |  OBJ connectivity and structural checks",
            FontSize = 12,
            Foreground = Brushes.LightGray,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        };

        Grid.SetRow(subtitle, 1);
        root.Children.Add(subtitle);

        var content = new StackPanel();

        AddTopologyMetric(
            content, "Vertices", result.VertexCount.ToString("N0"));

        AddTopologyMetric(
            content, "Triangles", result.TriangleCount.ToString("N0"));

        AddTopologyMetric(
            content, "Boundary edges", result.BoundaryEdgeCount.ToString("N0"));

        AddTopologyMetric(
            content, "Non-manifold edges", result.NonManifoldEdgeCount.ToString("N0"));

        AddTopologyMetric(
            content, "Duplicate faces", result.DuplicateFaceCount.ToString("N0"));

        AddTopologyMetric(
            content, "Isolated vertices", result.IsolatedVertexCount.ToString("N0"));

        AddTopologyMetric(
            content, "Zero-length edges", result.ZeroLengthEdgeCount.ToString("N0"));

        var sectionHeading = new TextBlock
        {
            Text = "DETAILED FINDINGS",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 18, 0, 10)
        };

        content.Children.Add(sectionHeading);

        if (result.Issues.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "No topology issues were reported by the analyzer.",
                Foreground = Brushes.LightGreen,
                FontSize = 14,
                Margin = new Thickness(0, 5, 0, 12)
            });
        }
        else
        {
            foreach (MeshTopologyIssue issue in result.Issues)
            {
                Color severityColor =
                    issue.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase)
                        ? Color.FromRgb(255, 105, 105)
                        : issue.Severity.Equals("Warning", StringComparison.OrdinalIgnoreCase)
                            ? Color.FromRgb(255, 195, 85)
                            : Color.FromRgb(120, 205, 255);

                var card = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(38, 44, 55)),
                    BorderBrush = new SolidColorBrush(severityColor),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(12),
                    Margin = new Thickness(0, 0, 0, 9)
                };

                var details = new StackPanel();

                var title = new TextBlock
                {
                    Text = $"{issue.Name}  |  {issue.Severity}  |  {issue.Count:N0}",
                    Foreground = new SolidColorBrush(severityColor),
                    FontWeight = FontWeights.Bold,
                    FontSize = 14
                };

                var description = new TextBlock
                {
                    Text = issue.Description,
                    Foreground = Brushes.WhiteSmoke,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 0, 0)
                };

                details.Children.Add(title);
                details.Children.Add(description);
                card.Child = details;
                content.Children.Add(card);
            }
        }

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var footer = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var footerNote = new TextBlock
        {
            Text = "Analysis is read-only. The original OBJ file is not modified.",
            Foreground = Brushes.LightGray,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 10)
        };

        footer.Children.Add(footerNote);

        var exportButtons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var txtButton = new Button
        {
            Content = "Save TXT",
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(4)
        };
        txtButton.Click += (_, _) => SaveTopologyReport(
            BuildTopologyReportText(result, path),
            "Topology_Report.txt",
            "Text report (*.txt)|*.txt");

        var csvButton = new Button
        {
            Content = "Save CSV",
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(4)
        };
        csvButton.Click += (_, _) => SaveTopologyCsv(result);

        var copyButton = new Button
        {
            Content = "Copy Report",
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(4)
        };
        copyButton.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(BuildTopologyReportText(result, path));
                MessageBox.Show(
                    window,
                    "Topology report copied to the clipboard.",
                    "Report copied",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    window,
                    "Could not copy the report:\n\n" + ex.Message,
                    "Clipboard error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        };

        exportButtons.Children.Add(txtButton);
        exportButtons.Children.Add(csvButton);
        exportButtons.Children.Add(copyButton);
        footer.Children.Add(exportButtons);

        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        window.Content = root;
        window.ShowDialog();
    }

    private static string BuildTopologyReportText(
        MeshTopologyResult result,
        string path)
    {
        var lines = new List<string>
        {
            "PS4-TO-XBOX 360 PORTING STUDIO",
            "MESH TOPOLOGY ANALYSIS REPORT",
            new string('=', 55),
            "File: " + Path.GetFileName(path),
            "Path: " + path,
            "Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            "",
            "SUMMARY",
            new string('-', 55),
            $"Vertices: {result.VertexCount:N0}",
            $"Triangles: {result.TriangleCount:N0}",
            $"Boundary edges: {result.BoundaryEdgeCount:N0}",
            $"Non-manifold edges: {result.NonManifoldEdgeCount:N0}",
            $"Duplicate faces: {result.DuplicateFaceCount:N0}",
            $"Isolated vertices: {result.IsolatedVertexCount:N0}",
            $"Zero-length edges: {result.ZeroLengthEdgeCount:N0}",
            "",
            "DETAILED FINDINGS",
            new string('-', 55)
        };

        if (result.Issues.Count == 0)
        {
            lines.Add("No topology issues were reported.");
        }
        else
        {
            foreach (MeshTopologyIssue issue in result.Issues)
            {
                lines.Add($"[{issue.Severity}] {issue.Name}");
                lines.Add($"Count: {issue.Count:N0}");
                lines.Add(issue.Description);
                lines.Add("");
            }
        }

        lines.Add("The analysis is read-only. The original OBJ was not modified.");
        return string.Join(Environment.NewLine, lines);
    }

    private static void SaveTopologyReport(
        string report,
        string defaultName,
        string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            Filter = filter,
            AddExtension = true,
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(
                dialog.FileName,
                report,
                new System.Text.UTF8Encoding(true));

            MessageBox.Show(
                "Report saved successfully:\n" + dialog.FileName,
                "Export complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Could not save the report:\n\n" + ex.Message,
                "Export error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static void SaveTopologyCsv(MeshTopologyResult result)
    {
        var lines = new List<string>
        {
            "Metric,Value",
            $"Vertices,{result.VertexCount}",
            $"Triangles,{result.TriangleCount}",
            $"Boundary Edges,{result.BoundaryEdgeCount}",
            $"Non-Manifold Edges,{result.NonManifoldEdgeCount}",
            $"Duplicate Faces,{result.DuplicateFaceCount}",
            $"Isolated Vertices,{result.IsolatedVertexCount}",
            $"Zero-Length Edges,{result.ZeroLengthEdgeCount}",
            "",
            "Issue,Severity,Count,Description"
        };

        foreach (MeshTopologyIssue issue in result.Issues)
        {
            lines.Add(string.Join(",",
                CsvEscape(issue.Name),
                CsvEscape(issue.Severity),
                issue.Count.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                CsvEscape(issue.Description)));
        }

        SaveTopologyReport(
            string.Join(Environment.NewLine, lines),
            "Topology_Report.csv",
            "CSV report (*.csv)|*.csv");
    }

    private static string CsvEscape(string value)
    {
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
    private static void AddTopologyMetric(
        Panel panel,
        string label,
        string value)
    {
        var row = new Grid
        {
            Margin = new Thickness(0, 2, 0, 2)
        };

        row.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.ColumnDefinitions.Add(
            new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            Text = label,
            Foreground = Brushes.Gainsboro,
            FontSize = 13,
            Margin = new Thickness(0, 4, 12, 4)
        };

        var number = new TextBlock
        {
            Text = value,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            Margin = new Thickness(8, 4, 4, 4)
        };

        Grid.SetColumn(number, 1);
        row.Children.Add(name);
        row.Children.Add(number);
        panel.Children.Add(row);
    }
}

