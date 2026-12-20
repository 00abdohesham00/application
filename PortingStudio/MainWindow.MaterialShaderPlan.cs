using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void CreateMaterialShaderPlan_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath) || !Directory.Exists(_selectedPath))
        {
            MessageBox.Show(this, "Choose and analyze a game project folder first.",
                "No project selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile ||
            !string.Equals(selectedFile.Extension, ".mtl", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Select an MTL material library in the asset table first.",
                "No material library selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string sourcePath = Path.GetFullPath(Path.Combine(_selectedPath, selectedFile.RelativePath));
        string sourceRoot = Path.GetFullPath(_selectedPath);
        string relativeSource = Path.GetRelativePath(sourceRoot, sourcePath);
        if (Path.IsPathRooted(relativeSource) ||
            relativeSource == ".." ||
            relativeSource.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !File.Exists(sourcePath))
        {
            MessageBox.Show(this, "The selected MTL is outside the scanned project or no longer exists.",
                "Invalid material source", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveFileDialog dialog = new()
        {
            Title = "Save material shader translation plan",
            FileName = Path.GetFileNameWithoutExtension(sourcePath) + ".shader-plan.json",
            DefaultExt = ".json",
            AddExtension = true,
            Filter = "Material shader plan (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string outputPath = Path.GetFullPath(dialog.FileName);
        string outputDirectory = Path.GetDirectoryName(outputPath)!;
        if (PathsOverlap(sourceRoot, outputDirectory))
        {
            MessageBox.Show(this,
                "Choose an output folder completely separate from the source project. The source project must remain unchanged.",
                "Choose a separate output folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (sender is System.Windows.Controls.Button button)
            button.IsEnabled = false;

        try
        {
            StatusText.Text = "Inspecting MTL materials and preparing shader plan...";
            FooterText.Text = "Resolving material texture references and documenting target fallbacks. No source files will be modified.";

            MaterialShaderTranslationPlanResult result = await Task.Run(() =>
            {
                MaterialConversionResult inspected =
                    new MtlMaterialConversionService().Inspect(sourcePath, sourceRoot);
                IReadOnlyList<ConvertedMaterialDescription> materials =
                    inspected.MaterialDescriptions ?? Array.Empty<ConvertedMaterialDescription>();
                if (materials.Count == 0)
                    throw new InvalidDataException("The selected MTL contains no usable material definitions.");

                return new MaterialShaderTranslationPlanner().CreateAndWrite(
                    materials, outputPath, allowedTextureRootDirectory: sourceRoot);
            });

            MaterialShaderTranslationPlan plan = result.Plan;
            StatusText.Text = "Material shader translation plan created";
            FooterText.Text = $"Planned {plan.MaterialsPlanned:N0} materials; {plan.MaterialsRequiringManualReview:N0} need manual review.";

            MessageBox.Show(this,
                "MATERIAL SHADER PLAN CREATED\n\n" +
                $"Source: {Path.GetFileName(sourcePath)}\n" +
                $"Materials planned: {plan.MaterialsPlanned:N0}\n" +
                $"Materials requiring manual review: {plan.MaterialsRequiringManualReview:N0}\n" +
                $"Output: {result.OutputPath}\n\n" +
                "The plan records material slots, feature estimates, unresolved dependencies and fallback guidance. It is not Xbox 360 shader bytecode or a native material resource.",
                "Material shader plan",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = "Material shader plan creation failed";
            MessageBox.Show(this, ex.Message, "Material shader planning error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (sender is System.Windows.Controls.Button actionButton)
                actionButton.IsEnabled = true;
        }
    }

    private static bool PathsOverlap(string first, string second)
    {
        string a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        string b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(a, b, comparison) ||
            b.StartsWith(a + Path.DirectorySeparatorChar, comparison) ||
            a.StartsWith(b + Path.DirectorySeparatorChar, comparison);
    }
}
