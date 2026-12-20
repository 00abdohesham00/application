using PortingStudio.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace PortingStudio;

public partial class MainWindow
{
    private const int MaximumHighlightedDegenerateTriangles = 5000;
    private const int DiagnosticTubeSides = 6;
    private const double DegenerateAreaSquaredThreshold = 1e-20;

    private Button? _meshDiagnosticsButton;
    private ModelVisual3D? _meshDefectVisual;
    private bool _meshDefectsVisible;
    private int _meshDiagnosticsInitializationAttempts;

    private void InitializeMeshDiagnosticsFeature()
    {
        if (_meshDiagnosticsButton != null || !IsLoaded)
            return;

        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);
        if (toolbar == null)
        {
            if (_meshDiagnosticsInitializationAttempts++ < 12)
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(InitializeMeshDiagnosticsFeature));
            }
            return;
        }

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Defect Highlight", StringComparison.OrdinalIgnoreCase))
            {
                _meshDiagnosticsButton = existing;
                _meshDiagnosticsButton.Click -= MeshDiagnosticsButton_Click;
                _meshDiagnosticsButton.Click += MeshDiagnosticsButton_Click;
                return;
            }
        }

        _meshDiagnosticsButton = new Button
        {
            Content = "Defect Highlight: Off",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Highlight degenerate triangles in the loaded OBJ mesh. The source model is never modified."
        };
        _meshDiagnosticsButton.Click += MeshDiagnosticsButton_Click;
        toolbar.Children.Add(_meshDiagnosticsButton);
    }

    private void MeshDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
        {
            MessageBox.Show(
                this,
                "Load an OBJ model before using defect highlighting.",
                "No model loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_meshDefectsVisible)
        {
            RemoveMeshDefectOverlay();
            StatusText.Text = "Mesh defect highlighting disabled";
            return;
        }

        try
        {
            int highlightedTriangles = CreateMeshDefectOverlay(_currentObjMesh);
            if (highlightedTriangles == 0)
            {
                MessageBox.Show(
                    this,
                    "No degenerate triangles were found in the loaded mesh. This check does not prove that the model is fully error-free.",
                    "No degenerate triangles",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            _meshDefectsVisible = true;
            if (_meshDiagnosticsButton != null)
                _meshDiagnosticsButton.Content = "Defect Highlight: On";

            StatusText.Text = $"Highlighted {highlightedTriangles:N0} degenerate triangle(s) in red";
            ModelDetailsText.Text +=
                $"\n\nVISUAL MESH DIAGNOSTICS\nDegenerate triangles highlighted: {highlightedTriangles:N0}" +
                (highlightedTriangles >= MaximumHighlightedDegenerateTriangles
                    ? $"\nDisplay capped at {MaximumHighlightedDegenerateTriangles:N0} triangles for viewport performance."
                    : string.Empty) +
                "\nThe overlay is visual only; the original OBJ file was not changed.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Could not create the mesh defect overlay:\n\n" + ex.Message,
                "Mesh diagnostics error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private int CreateMeshDefectOverlay(ObjMeshData meshData)
    {
        RemoveMeshDefectOverlay();

        MeshGeometry3D diagnosticMesh = new();
        HashSet<string> uniqueEdges = new(StringComparer.Ordinal);
        int degenerateTriangles = 0;
        double radius = Math.Max(_modelRadius * 0.003, 0.00002);

        foreach (ObjMeshPart part in meshData.Parts)
        {
            MeshGeometry3D source = part.Mesh;
            for (int i = 0; i + 2 < source.TriangleIndices.Count; i += 3)
            {
                Point3D a = source.Positions[source.TriangleIndices[i]];
                Point3D b = source.Positions[source.TriangleIndices[i + 1]];
                Point3D c = source.Positions[source.TriangleIndices[i + 2]];

                Vector3D cross = Vector3D.CrossProduct(b - a, c - a);
                double areaSquared = cross.LengthSquared;
                if (double.IsFinite(areaSquared) && areaSquared > DegenerateAreaSquaredThreshold)
                    continue;

                degenerateTriangles++;
                AddDiagnosticEdge(diagnosticMesh, a, b, uniqueEdges, radius);
                AddDiagnosticEdge(diagnosticMesh, b, c, uniqueEdges, radius);
                AddDiagnosticEdge(diagnosticMesh, c, a, uniqueEdges, radius);

                if (degenerateTriangles >= MaximumHighlightedDegenerateTriangles)
                    break;
            }

            if (degenerateTriangles >= MaximumHighlightedDegenerateTriangles)
                break;
        }

        if (degenerateTriangles == 0 || diagnosticMesh.TriangleIndices.Count == 0)
            return 0;

        diagnosticMesh.Freeze();
        SolidColorBrush red = new(Color.FromRgb(255, 45, 65));
        red.Freeze();
        EmissiveMaterial material = new(red);
        material.Freeze();

        GeometryModel3D geometry = new()
        {
            Geometry = diagnosticMesh,
            Material = material,
            BackMaterial = material
        };
        geometry.Freeze();

        _meshDefectVisual = new ModelVisual3D
        {
            Content = geometry,
            Transform = _objectTransform ?? Transform3D.Identity
        };
        ModelViewport.Children.Add(_meshDefectVisual);
        return degenerateTriangles;
    }

    private static void AddDiagnosticEdge(
        MeshGeometry3D target,
        Point3D start,
        Point3D end,
        HashSet<string> uniqueEdges,
        double radius)
    {
        string startKey = DiagnosticPointKey(start);
        string endKey = DiagnosticPointKey(end);
        if (startKey == endKey)
            return;

        string key = string.CompareOrdinal(startKey, endKey) < 0
            ? startKey + "|" + endKey
            : endKey + "|" + startKey;
        if (!uniqueEdges.Add(key))
            return;

        Vector3D direction = end - start;
        double length = direction.Length;
        if (!double.IsFinite(length) || length < 1e-10)
            return;
        direction /= length;

        Vector3D helper = Math.Abs(Vector3D.DotProduct(direction, new Vector3D(0, 1, 0))) < 0.9
            ? new Vector3D(0, 1, 0)
            : new Vector3D(1, 0, 0);
        Vector3D u = Vector3D.CrossProduct(direction, helper);
        if (u.LengthSquared < 1e-20)
            return;
        u.Normalize();
        Vector3D v = Vector3D.CrossProduct(direction, u);
        v.Normalize();

        int first = target.Positions.Count;
        for (int ring = 0; ring < 2; ring++)
        {
            Point3D center = ring == 0 ? start : end;
            for (int side = 0; side < DiagnosticTubeSides; side++)
            {
                double angle = 2.0 * Math.PI * side / DiagnosticTubeSides;
                Vector3D offset = (u * Math.Cos(angle) + v * Math.Sin(angle)) * radius;
                target.Positions.Add(center + offset);
            }
        }

        for (int side = 0; side < DiagnosticTubeSides; side++)
        {
            int next = (side + 1) % DiagnosticTubeSides;
            int a = first + side;
            int b = first + next;
            int c = first + DiagnosticTubeSides + side;
            int d = first + DiagnosticTubeSides + next;
            target.TriangleIndices.Add(a);
            target.TriangleIndices.Add(b);
            target.TriangleIndices.Add(c);
            target.TriangleIndices.Add(b);
            target.TriangleIndices.Add(d);
            target.TriangleIndices.Add(c);
        }
    }

    private static string DiagnosticPointKey(Point3D point) =>
        point.X.ToString("F6", CultureInfo.InvariantCulture) + "," +
        point.Y.ToString("F6", CultureInfo.InvariantCulture) + "," +
        point.Z.ToString("F6", CultureInfo.InvariantCulture);

    private void RemoveMeshDefectOverlay()
    {
        if (_meshDefectVisual != null && ModelViewport.Children.Contains(_meshDefectVisual))
            ModelViewport.Children.Remove(_meshDefectVisual);

        _meshDefectVisual = null;
        _meshDefectsVisible = false;
        if (_meshDiagnosticsButton != null)
            _meshDiagnosticsButton.Content = "Defect Highlight: Off";
    }
}
