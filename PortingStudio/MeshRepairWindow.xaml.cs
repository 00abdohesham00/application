using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MeshRepairWindow : Window
{
    private readonly string _source;
    private readonly MeshRepairOptimizationService _service = new();
    public MeshRepairWindow(string source)
    {
        InitializeComponent();
        _source = Path.GetFullPath(source);
        SourcePathBox.Text = _source;
        string directory = Path.GetDirectoryName(_source)!;
        OutputPathBox.Text = Path.Combine(directory, Path.GetFileNameWithoutExtension(_source) + ".repaired.obj");
    }

    private void ChooseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj", FileName = Path.GetFileName(OutputPathBox.Text), InitialDirectory = Path.GetDirectoryName(OutputPathBox.Text) };
        if (dialog.ShowDialog(this) == true) OutputPathBox.Text = dialog.FileName;
    }

    private void PresetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (QualitySlider == null || PresetCombo.SelectedIndex < 0) return;
        QualitySlider.Value = PresetCombo.SelectedIndex switch { 1 => 98, 2 => 95, 3 => 90, _ => 100 };
    }

    private void QualitySlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityValueText != null) QualityValueText.Text = QualitySlider.Value >= 100 ? "100% (no clustering)" : $"{QualitySlider.Value:0}% (approximate clustering)";
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        string output = OutputPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(output)) { MessageBox.Show(this, "Choose an output OBJ path.", "Output required", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        RunButton.IsEnabled = false; Progress.IsIndeterminate = true; StatusText.Text = "Processing mesh…";
        try
        {
            var options = new MeshRepairOptions(
                DuplicateTolerance: MergeDuplicatesCheck.IsChecked == true ? 0.000001 : 0,
                RemoveUnusedVertices: RemoveUnusedCheck.IsChecked == true,
                RemoveDegenerateTriangles: RemoveDegenerateCheck.IsChecked == true,
                RepairFaceWinding: RepairWindingCheck.IsChecked == true,
                TriangulatePolygons: TriangulateCheck.IsChecked == true,
                QualityPercent: MergeDuplicatesCheck.IsChecked == true ? (int)QualitySlider.Value : 100);
            MeshRepairResult r = await _service.RepairAsync(_source, output, options);
            ResultText.Text = $"SOURCE: {_source}\nOUTPUT: {r.OutputPath}\n\nVERTICES\nBefore: {r.InputVertices:N0}\nAfter:  {r.OutputVertices:N0}\nMerged: {r.DuplicateVerticesMerged:N0}\nUnused removed: {r.UnusedVerticesRemoved:N0}\nReduction: {r.VertexReductionPercent:0.##}%\n\nTRIANGLES\nBefore: {r.InputTriangles:N0}\nAfter:  {r.OutputTriangles:N0}\nDegenerate removed: {r.DegenerateTrianglesRemoved:N0}\nReduction: {r.TriangleReductionPercent:0.##}%\nFaces reoriented: {r.FacesReoriented:N0}\nInvalid faces commented: {r.InvalidFacesPreservedAsComments:N0}\n\nTOPOLOGY AFTER REPAIR\nBoundary edges (open borders/holes): {r.BoundaryEdgeCount:N0}\nNon-manifold edges (>2 adjacent triangles): {r.NonManifoldEdgeCount:N0}\nContradictory winding constraints: {r.WindingConflictCount:N0}\nDuplicate triangles: {r.DuplicateFaceCount:N0}\n\nWARNINGS\n{(r.Warnings.Count == 0 ? "None" : string.Join("\n• ", r.Warnings))}\n\nThe OBJ was written to a new file. UV and normal declarations and material/group/object directives are retained. Material/texture dependency copying is not performed by this operation; keep the source dependencies alongside the output or use the separate preparation pipeline.";
            StatusText.Text = "Completed. Review output before using it in a target build.";
            MessageBox.Show(this, $"Mesh processing completed.\nVertices: {r.InputVertices:N0} → {r.OutputVertices:N0}\nTriangles: {r.InputTriangles:N0} → {r.OutputTriangles:N0}\n\nOutput: {r.OutputPath}", "Mesh processing complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { StatusText.Text = "Processing failed."; MessageBox.Show(this, ex.Message, "Mesh processing failed", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { Progress.IsIndeterminate = false; RunButton.IsEnabled = true; }
    }
}
