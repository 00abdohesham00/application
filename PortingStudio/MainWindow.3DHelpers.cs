
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private ModelVisual3D? _gridVisual;
    private ModelVisual3D? _axesVisual;
    private ModelVisual3D? _boundsVisual;

    private ObjMeshData? _overlayMeshData;

    private bool _gridVisible;
    private bool _axesVisible;
    private bool _boundsVisible;

    // ============================================================
    // GRID, AXES AND BOUNDS CONTROLS
    // ============================================================

    private void ToggleGrid_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        PrepareOverlayState();

        _gridVisible = !_gridVisible;

        if (_gridVisible)
        {
            _gridVisual ??= CreateGridVisual();

            if (_gridVisual != null &&
                !ModelViewport.Children.Contains(_gridVisual))
            {
                ModelViewport.Children.Add(_gridVisual);
            }
        }
        else if (_gridVisual != null &&
                 ModelViewport.Children.Contains(_gridVisual))
        {
            ModelViewport.Children.Remove(_gridVisual);
        }

        GridToggleButton.Content =
            _gridVisible ? "Grid: On" : "Grid: Off";

        StatusText.Text =
            _gridVisible ? "3D reference grid enabled." :
            "3D reference grid disabled.";
    }

    private void ToggleAxes_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        PrepareOverlayState();

        _axesVisible = !_axesVisible;

        if (_axesVisible)
        {
            _axesVisual ??= CreateAxesVisual();

            if (_axesVisual != null &&
                !ModelViewport.Children.Contains(_axesVisual))
            {
                ModelViewport.Children.Add(_axesVisual);
            }
        }
        else if (_axesVisual != null &&
                 ModelViewport.Children.Contains(_axesVisual))
        {
            ModelViewport.Children.Remove(_axesVisual);
        }

        AxesToggleButton.Content =
            _axesVisible ? "Axes: On" : "Axes: Off";

        StatusText.Text =
            _axesVisible ? "3D coordinate axes enabled." :
            "3D coordinate axes disabled.";
    }

    private void ToggleBounds_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        PrepareOverlayState();

        _boundsVisible = !_boundsVisible;

        if (_boundsVisible)
        {
            _boundsVisual ??= CreateBoundsVisual();

            if (_boundsVisual != null &&
                !ModelViewport.Children.Contains(_boundsVisual))
            {
                ModelViewport.Children.Add(_boundsVisual);
            }
        }
        else if (_boundsVisual != null &&
                 ModelViewport.Children.Contains(_boundsVisual))
        {
            ModelViewport.Children.Remove(_boundsVisual);
        }

        BoundsToggleButton.Content =
            _boundsVisible ? "Bounds: On" : "Bounds: Off";

        StatusText.Text =
            _boundsVisible ? "Model bounding box enabled." :
            "Model bounding box disabled.";
    }

    // ============================================================
    // OVERLAY STATE
    // ============================================================

    private void PrepareOverlayState()
    {
        if (ReferenceEquals(_overlayMeshData, _currentObjMesh))
            return;

        _overlayMeshData = _currentObjMesh;

        _gridVisual = null;
        _axesVisual = null;
        _boundsVisual = null;

        _gridVisible = false;
        _axesVisible = false;
        _boundsVisible = false;

        // A newly loaded model starts with its own transform state.
        _objectTransform = null;
        _transformationMesh = null;

        GridToggleButton.Content = "Grid: Off";
        AxesToggleButton.Content = "Axes: Off";
        BoundsToggleButton.Content = "Bounds: Off";
    }

    private bool TryGetOverlayBounds(
        out Point3D minimum,
        out Point3D maximum)
    {
        minimum = new Point3D(
            double.PositiveInfinity,
            double.PositiveInfinity,
            double.PositiveInfinity);

        maximum = new Point3D(
            double.NegativeInfinity,
            double.NegativeInfinity,
            double.NegativeInfinity);

        if (_currentObjMesh == null)
            return false;

        bool foundPoint = false;

        foreach (ObjMeshPart part in _currentObjMesh.Parts)
        {
            foreach (Point3D point in part.Mesh.Positions)
            {
                if (!double.IsFinite(point.X) ||
                    !double.IsFinite(point.Y) ||
                    !double.IsFinite(point.Z))
                {
                    continue;
                }

                minimum = new Point3D(
                    Math.Min(minimum.X, point.X),
                    Math.Min(minimum.Y, point.Y),
                    Math.Min(minimum.Z, point.Z));

                maximum = new Point3D(
                    Math.Max(maximum.X, point.X),
                    Math.Max(maximum.Y, point.Y),
                    Math.Max(maximum.Z, point.Z));

                foundPoint = true;
            }
        }

        return foundPoint;
    }

    // ============================================================
    // CURRENT MODEL TRANSFORM
    // ============================================================

    private void ApplyCurrentTransformToOverlay(
        ModelVisual3D visual)
    {
        visual.Transform =
            _objectTransform ?? Transform3D.Identity;
    }

    // ============================================================
    // GRID
    // ============================================================

    private ModelVisual3D? CreateGridVisual()
    {
        if (!TryGetOverlayBounds(
                out Point3D minimum,
                out Point3D maximum))
        {
            return null;
        }

        double width = maximum.X - minimum.X;
        double depth = maximum.Z - minimum.Z;

        double size = Math.Max(
            Math.Max(width, depth),
            0.1);

        double margin = size * 0.08;

        double minX = minimum.X - margin;
        double maxX = maximum.X + margin;
        double minZ = minimum.Z - margin;
        double maxZ = maximum.Z + margin;

        double floorY = minimum.Y - size * 0.015;
        double radius = size * 0.0009;

        MeshGeometry3D gridMesh = new();

        const int divisions = 10;

        for (int i = 0; i <= divisions; i++)
        {
            double x = minX +
                (maxX - minX) * i / divisions;

            AddCylinder(
                gridMesh,
                new Point3D(x, floorY, minZ),
                new Point3D(x, floorY, maxZ),
                radius);
        }

        for (int i = 0; i <= divisions; i++)
        {
            double z = minZ +
                (maxZ - minZ) * i / divisions;

            AddCylinder(
                gridMesh,
                new Point3D(minX, floorY, z),
                new Point3D(maxX, floorY, z),
                radius);
        }

        return CreateOverlayVisual(
            gridMesh,
            Color.FromRgb(105, 115, 130));
    }

    // ============================================================
    // COORDINATE AXES
    // ============================================================

    private ModelVisual3D? CreateAxesVisual()
    {
        if (!TryGetOverlayBounds(
                out Point3D minimum,
                out Point3D maximum))
        {
            return null;
        }

        Point3D center = new(
            (minimum.X + maximum.X) / 2.0,
            (minimum.Y + maximum.Y) / 2.0,
            (minimum.Z + maximum.Z) / 2.0);

        double size = Math.Max(
            Math.Max(
                maximum.X - minimum.X,
                maximum.Y - minimum.Y),
            Math.Max(
                maximum.Z - minimum.Z,
                0.1));

        double length = size * 0.7;
        double radius = size * 0.004;

        Model3DGroup group = new();

        MeshGeometry3D xMesh = new();
        MeshGeometry3D yMesh = new();
        MeshGeometry3D zMesh = new();

        AddCylinder(
            xMesh,
            center,
            center + new Vector3D(length, 0, 0),
            radius);

        AddCylinder(
            yMesh,
            center,
            center + new Vector3D(0, length, 0),
            radius);

        AddCylinder(
            zMesh,
            center,
            center + new Vector3D(0, 0, length),
            radius);

        group.Children.Add(
            CreateOverlayGeometry(
                xMesh,
                Color.FromRgb(235, 65, 65)));

        group.Children.Add(
            CreateOverlayGeometry(
                yMesh,
                Color.FromRgb(75, 210, 110)));

        group.Children.Add(
            CreateOverlayGeometry(
                zMesh,
                Color.FromRgb(75, 145, 245)));

        ModelVisual3D visual = new()
        {
            Content = group
        };

        ApplyCurrentTransformToOverlay(visual);

        return visual;
    }

    // ============================================================
    // BOUNDING BOX
    // ============================================================

    private ModelVisual3D? CreateBoundsVisual()
    {
        if (!TryGetOverlayBounds(
                out Point3D minimum,
                out Point3D maximum))
        {
            return null;
        }

        double size = Math.Max(
            Math.Max(
                maximum.X - minimum.X,
                maximum.Y - minimum.Y),
            Math.Max(
                maximum.Z - minimum.Z,
                0.1));

        double radius = size * 0.002;

        Point3D p000 = new(
            minimum.X, minimum.Y, minimum.Z);

        Point3D p001 = new(
            minimum.X, minimum.Y, maximum.Z);

        Point3D p010 = new(
            minimum.X, maximum.Y, minimum.Z);

        Point3D p011 = new(
            minimum.X, maximum.Y, maximum.Z);

        Point3D p100 = new(
            maximum.X, minimum.Y, minimum.Z);

        Point3D p101 = new(
            maximum.X, minimum.Y, maximum.Z);

        Point3D p110 = new(
            maximum.X, maximum.Y, minimum.Z);

        Point3D p111 = new(
            maximum.X, maximum.Y, maximum.Z);

        MeshGeometry3D mesh = new();

        // Bottom rectangle.
        AddCylinder(mesh, p000, p001, radius);
        AddCylinder(mesh, p001, p101, radius);
        AddCylinder(mesh, p101, p100, radius);
        AddCylinder(mesh, p100, p000, radius);

        // Top rectangle.
        AddCylinder(mesh, p010, p011, radius);
        AddCylinder(mesh, p011, p111, radius);
        AddCylinder(mesh, p111, p110, radius);
        AddCylinder(mesh, p110, p010, radius);

        // Vertical edges.
        AddCylinder(mesh, p000, p010, radius);
        AddCylinder(mesh, p001, p011, radius);
        AddCylinder(mesh, p100, p110, radius);
        AddCylinder(mesh, p101, p111, radius);

        return CreateOverlayVisual(
            mesh,
            Color.FromRgb(255, 190, 65));
    }

    // ============================================================
    // OVERLAY VISUAL CREATION
    // ============================================================

    private ModelVisual3D CreateOverlayVisual(
        MeshGeometry3D mesh,
        Color color)
    {
        Model3DGroup group = new();

        group.Children.Add(
            CreateOverlayGeometry(mesh, color));

        ModelVisual3D visual = new()
        {
            Content = group
        };

        ApplyCurrentTransformToOverlay(visual);

        return visual;
    }

    private static GeometryModel3D CreateOverlayGeometry(
        MeshGeometry3D mesh,
        Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();

        DiffuseMaterial material = new(brush);
        material.Freeze();

        if (mesh.CanFreeze)
            mesh.Freeze();

        return new GeometryModel3D
        {
            Geometry = mesh,
            Material = material,
            BackMaterial = material
        };
    }
}
