using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class SemanticValidationWindow : Window
{
    private readonly string _packageRoot;
    private readonly PreparedPackageSemanticValidator _validator = new();
    private readonly PreparedPackageSemanticValidationReportExporter _exporter = new();
    private CancellationTokenSource? _cancellation;
    private PreparedPackageSemanticValidationResult? _lastResult;

    public SemanticValidationWindow(string packageRoot)
    {
        InitializeComponent();
        _packageRoot = Path.GetFullPath(packageRoot);
        PackagePathText.Text = _packageRoot;
        Loaded += async (_, _) => await ValidateAsync();
    }

    private async void Validate_Click(object sender, RoutedEventArgs e) =>
        await ValidateAsync();

    private async Task ValidateAsync()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _lastResult = null;
        _cancellation = new CancellationTokenSource();
        CancellationToken token = _cancellation.Token;
        ValidateButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        IssuesList.Items.Clear();
        StatusText.Text = "Validating OBJ, MTL and texture references...";

        try
        {
            PreparedPackageSemanticValidationResult result =
                await Task.Run(() => _validator.Validate(_packageRoot, token), token);
            _lastResult = result;
            foreach (string issue in result.Issues)
                IssuesList.Items.Add(issue);

            if (result.IsValid)
                IssuesList.Items.Add("No semantic dependency issues were found.");
            StatusText.Text = $"{(result.IsValid ? "VALID" : "ISSUES FOUND")} — " +
                $"{result.ObjFilesChecked:N0} OBJ, {result.MaterialLibrariesChecked:N0} MTL, " +
                $"{result.ReferencesChecked:N0} references, {result.Issues.Count:N0} issue(s).";
            ExportButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Validation cancelled.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Validation failed: " + ex.Message;
            IssuesList.Items.Add(ex.ToString());
        }
        finally
        {
            ValidateButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) =>
        _cancellation?.Cancel();

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null)
            return;

        SaveFileDialog dialog = new()
        {
            Title = "Export semantic validation report outside the prepared package",
            Filter = "JSON report (*.json)|*.json",
            FileName = $"PortingStudio-Semantic-Validation-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            AddExtension = true,
            DefaultExt = ".json"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string path = _exporter.WriteToFile(dialog.FileName, _packageRoot, _lastResult);
            StatusText.Text = "Report exported outside the package: " + path;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Report export failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        base.OnClosed(e);
    }
}
