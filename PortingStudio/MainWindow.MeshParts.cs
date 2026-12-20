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
    private Button? _meshPartsButton;
    private int _meshPartsInitializationAttempts;
    private GeometryModel3D? _currentlyHighlightedPart;
    private Material? _highlightedPartOriginalMaterial;
    private Material? _highlightedPartOriginalBackMaterial;

    private void InitializeMeshPartsFeature()
    {
        if (_meshPartsButton != null || !IsLoaded)
            return;

        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);
        if (toolbar == null)
        {
            if (_meshPartsInitializationAttempts++ < 12)
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    new Action(InitializeMeshPartsFeature));
            return;
        }

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Mesh Parts", StringComparison.OrdinalIgnoreCase))
            {
                _meshPartsButton = existing;
                _meshPartsButton.Click -= MeshPartsButton_Click;
                _meshPartsButton.Click += MeshPartsButton_Click;
                return;
            }
        }

        _meshPartsButton = new Button
        {
            Content = "Mesh Parts",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Inspect individual OBJ mesh sections, their geometry, and assigned materials."
        };
        _meshPartsButton.Click += MeshPartsButton_Click;
        toolbar.Children.Add(_meshPartsButton);
    }

    private void MeshPartsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null || _currentGeometryModels.Count == 0)
        {
            MessageBox.Show(this, "Load an OBJ model before inspecting its mesh parts.",
                "No model loaded", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenMeshPartsWindow();
    }

    private void OpenMeshPartsWindow()
    {
        var window = new Window
        {
            Title = "Mesh Part Inspector",
            Owner = this,
            Width = 920,
            Height = 620,
            MinWidth = 700,
            MinHeight = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(27, 31, 39))
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = $"{_currentObjMesh!.Parts.Count:N0} mesh section(s) · Select a section to inspect and highlight it in the viewport.",
            Foreground = Brushes.White,
            FontSize = 15,
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(heading, 0);
        Grid.SetColumnSpan(heading, 2);
        root.Children.Add(heading);

        var list = new ListBox
        {
            Margin = new Thickness(0, 0, 12, 12),
            Background = new SolidColorBrush(Color.FromRgb(38, 44, 54)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(75, 84, 98))
        };
        for (int i = 0; i < _currentObjMesh.Parts.Count; i++)
        {
            ObjMeshPart part = _currentObjMesh.Parts[i];
            int triangles = part.Mesh.TriangleIndices.Count / 3;
            string material = string.IsNullOrWhiteSpace(part.MaterialName) ? "(default)" : part.MaterialName;
            list.Items.Add($"{i + 1:00}  {material}  ·  {triangles:N0} triangles");
        }
        Grid.SetRow(list, 1);
        Grid.SetColumn(list, 0);
        root.Children.Add(list);

        var details = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(34, 39, 48)),
            Foreground = new SolidColorBrush(Color.FromRgb(225, 231, 239)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(75, 84, 98)),
            Padding = new Thickness(14),
            FontFamily = new FontFamily("Consolas"),
            Text = "Select a mesh section from the list."
        };
        Grid.SetRow(details, 1);
        Grid.SetColumn(details, 1);
        root.Children.Add(details);

        list.SelectionChanged += (_, _) =>
        {
            RestoreHighlightedMeshPart();
            if (list.SelectedIndex < 0 || list.SelectedIndex >= _currentObjMesh.Parts.Count ||
                list.SelectedIndex >= _currentGeometryModels.Count)
                return;

            int index = list.SelectedIndex;
            ObjMeshPart part = _currentObjMesh.Parts[index];
            MeshGeometry3D mesh = part.Mesh;
            GeometryModel3D model = _currentGeometryModels[index];
            HighlightMeshPart(model);
            details.Text = BuildMeshPartDetails(index, part);
            StatusText.Text = $"Inspecting mesh section {index + 1} of {_currentObjMesh.Parts.Count}";
        };

        var close = new Button
        {
            Content = "Close",
            MinWidth = 100,
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        close.Click += (_, _) => window.Close();
        Grid.SetRow(close, 2);
        Grid.SetColumn(close, 1);
        root.Children.Add(close);

        window.Content = root;
        window.Closed += (_, _) =>
        {
            RestoreHighlightedMeshPart();
            StatusText.Text = "Mesh part inspection closed";
        };
        if (list.Items.Count > 0)
            list.SelectedIndex = 0;
        window.ShowDialog();
    }

    private string BuildMeshPartDetails(int index, ObjMeshPart part)
    {
        MeshGeometry3D mesh = part.Mesh;
        int triangleCount = mesh.TriangleIndices.Count / 3;
        int uniqueIndices = mesh.TriangleIndices.Distinct().Count();
        string materialName = string.IsNullOrWhiteSpace(part.MaterialName) ? "(default)" : part.MaterialName;
        bool materialFound = _currentObjMesh!.Materials.ContainsKey(part.MaterialName);

        if (mesh.Positions.Count == 0)
            return $"MESH SECTION {index + 1}\n\nMaterial: {materialName}\nGeometry: Empty\nTriangles: 0";

        double minX = mesh.Positions.Min(p => p.X);
        double minY = mesh.Positions.Min(p => p.Y);
        double minZ = mesh.Positions.Min(p => p.Z);
        double maxX = mesh.Positions.Max(p => p.X);
        double maxY = mesh.Positions.Max(p => p.Y);
        double maxZ = mesh.Positions.Max(p => p.Z);

        return string.Join(Environment.NewLine,
            $"MESH SECTION {index + 1}",
            new string('=', 34),
            $"Material name:       {materialName}",
            $"Material definition: {(materialFound ? "Loaded" : "Not found / default material")}",
            $"Vertices:            {mesh.Positions.Count:N0}",
            $"Unique referenced:   {uniqueIndices:N0}",
            $"Triangle indices:    {mesh.TriangleIndices.Count:N0}",
            $"Triangles:           {triangleCount:N0}",
            $"Texture coordinates: {mesh.TextureCoordinates.Count:N0}",
            $"Normals:             {mesh.Normals.Count:N0}",
            "",
            "BOUNDING BOX",
            $"X: {minX.ToString("0.######", CultureInfo.InvariantCulture)} to {maxX.ToString("0.######", CultureInfo.InvariantCulture)}  (Δ {(maxX - minX).ToString("0.######", CultureInfo.InvariantCulture)})",
            $"Y: {minY.ToString("0.######", CultureInfo.InvariantCulture)} to {maxY.ToString("0.######", CultureInfo.InvariantCulture)}  (Δ {(maxY - minY).ToString("0.######", CultureInfo.InvariantCulture)})",
            $"Z: {minZ.ToString("0.######", CultureInfo.InvariantCulture)} to {maxZ.ToString("0.######", CultureInfo.InvariantCulture)}  (Δ {(maxZ - minZ).ToString("0.######", CultureInfo.InvariantCulture)})",
            "",
            "The selected section is highlighted in yellow in the 3D viewport.",
            "Highlighting is temporary and does not modify the source OBJ or material files.");
    }

    private void HighlightMeshPart(GeometryModel3D model)
    {
        _currentlyHighlightedPart = model;
        _highlightedPartOriginalMaterial = model.Material;
        _highlightedPartOriginalBackMaterial = model.BackMaterial;

        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255, 205, 45))));
        group.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(105, 68, 0))));
        group.Freeze();
        model.Material = group;
        model.BackMaterial = group;
    }

    private void RestoreHighlightedMeshPart()
    {
        if (_currentlyHighlightedPart != null)
        {
            _currentlyHighlightedPart.Material = _highlightedPartOriginalMaterial;
            _currentlyHighlightedPart.BackMaterial = _highlightedPartOriginalBackMaterial;
        }
        _currentlyHighlightedPart = null;
        _highlightedPartOriginalMaterial = null;
        _highlightedPartOriginalBackMaterial = null;
    }
}
