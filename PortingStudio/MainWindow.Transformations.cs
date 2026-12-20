
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private ObjMeshData? _transformationMesh;
    private Transform3DGroup? _objectTransform;

    private TextBox? _positionX;
    private TextBox? _positionY;
    private TextBox? _positionZ;

    private TextBox? _rotationX;
    private TextBox? _rotationY;
    private TextBox? _rotationZ;

    private TextBox? _scaleX;
    private TextBox? _scaleY;
    private TextBox? _scaleZ;

    private CheckBox? _uniformScale;

    private bool _transformControlsInitialized;
    private int _transformInitializationAttempts;

    static MainWindow()
    {
        EventManager.RegisterClassHandler(
            typeof(MainWindow),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(MainWindow_Loaded));
    }

    private static void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is MainWindow window)
        {
            window.Dispatcher.BeginInvoke(
                new Action(window.InitializeTransformationFeature),
                DispatcherPriority.Loaded);
        }
    }

    private void InitializeTransformationFeature()
    {
        if (_transformControlsInitialized)
            return;

        if (!IsLoaded)
            return;

        _transformInitializationAttempts++;

        // Search directly for the toolbar inside the model preview.
        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);

        if (toolbar == null)
        {
            // Retry a few times while WPF finishes constructing the visual tree.
            if (_transformInitializationAttempts < 10)
            {
                Dispatcher.BeginInvoke(
                    new Action(InitializeTransformationFeature),
                    DispatcherPriority.ApplicationIdle);
            }
            else
            {
                MessageBox.Show(
                    this,
                    "The Transform button could not locate the preview toolbar. Please send a screenshot of the application window.",
                    "Transformation initialization",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return;
        }

        // Avoid adding the button twice.
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existingButton &&
                string.Equals(
                    existingButton.Content?.ToString(),
                    "Transform",
                    StringComparison.OrdinalIgnoreCase))
            {
                _transformControlsInitialized = true;
                return;
            }
        }

        var transformButton = new Button
        {
            Content = "Transform",
            Margin = new Thickness(4),
            Padding = new Thickness(10, 5, 10, 5),
            MinWidth = 85,
            ToolTip = "Open model transformation controls"
        };

        transformButton.Click += (_, _) => ShowTransformationWindow();

        toolbar.Children.Add(transformButton);

        _transformControlsInitialized = true;
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        if (parent is T matchingParent)
            return matchingParent;

        int count;

        try
        {
            count = VisualTreeHelper.GetChildrenCount(parent);
        }
        catch
        {
            return null;
        }

        for (int i = 0; i < count; i++)
        {
            DependencyObject child;

            try
            {
                child = VisualTreeHelper.GetChild(parent, i);
            }
            catch
            {
                continue;
            }

            if (child is T result)
                return result;

            T? nested = FindVisualChild<T>(child);

            if (nested != null)
                return nested;
        }

        return null;
    }

    private void ShowTransformationWindow()
    {
        if (_currentObjMesh == null || _currentGeometryModels.Count == 0)
        {
            MessageBox.Show(
                this,
                "Load an OBJ model before applying transformations.",
                "No model loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        if (!ReferenceEquals(_transformationMesh, _currentObjMesh))
        {
            _transformationMesh = _currentObjMesh;
            ResetTransformationValues();
            ApplyObjectTransformation();
        }

        var window = new Window
        {
            Title = "Model Transformations",
            Width = 430,
            Height = 570,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.CanResize,
            Content = CreateTransformationPanel()
        };

        window.ShowDialog();
    }

    private UIElement CreateTransformationPanel()
    {
        var root = new StackPanel
        {
            Margin = new Thickness(16)
        };

        root.Children.Add(new TextBlock
        {
            Text = "Position",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        AddTransformRow(root, "X", out _positionX, "0");
        AddTransformRow(root, "Y", out _positionY, "0");
        AddTransformRow(root, "Z", out _positionZ, "0");

        root.Children.Add(new Separator
        {
            Margin = new Thickness(0, 12, 0, 12)
        });

        root.Children.Add(new TextBlock
        {
            Text = "Rotation (degrees)",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        AddTransformRow(root, "X", out _rotationX, "0");
        AddTransformRow(root, "Y", out _rotationY, "0");
        AddTransformRow(root, "Z", out _rotationZ, "0");

        root.Children.Add(new Separator
        {
            Margin = new Thickness(0, 12, 0, 12)
        });

        root.Children.Add(new TextBlock
        {
            Text = "Scale",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        AddTransformRow(root, "X", out _scaleX, "1");
        AddTransformRow(root, "Y", out _scaleY, "1");
        AddTransformRow(root, "Z", out _scaleZ, "1");

        _uniformScale = new CheckBox
        {
            Content = "Uniform scaling",
            IsChecked = true,
            Margin = new Thickness(55, 8, 0, 8)
        };

        root.Children.Add(_uniformScale);

        var applyButton = new Button
        {
            Content = "Apply Transform",
            Height = 36,
            Margin = new Thickness(0, 12, 0, 6)
        };

        applyButton.Click += (_, _) => ApplyTransformationFromControls();

        root.Children.Add(applyButton);

        var centerButton = new Button
        {
            Content = "Center Model",
            Height = 32,
            Margin = new Thickness(0, 4, 0, 4)
        };

        centerButton.Click += (_, _) =>
        {
            SetPositionValues(0, 0, 0);
            ApplyTransformationFromControls();
        };

        root.Children.Add(centerButton);

        var resetButton = new Button
        {
            Content = "Reset Transform",
            Height = 32,
            Margin = new Thickness(0, 4, 0, 4)
        };

        resetButton.Click += (_, _) =>
        {
            ResetTransformationValues();
            ApplyObjectTransformation();
        };

        root.Children.Add(resetButton);

        root.Children.Add(new TextBlock
        {
            Text = "Transformations affect the preview only. Original asset files are not modified.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(0, 12, 0, 0)
        });

        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };
    }

    private static void AddTransformRow(
        Panel parent,
        string label,
        out TextBox textBox,
        string initialValue)
    {
        var row = new Grid
        {
            Margin = new Thickness(0, 3, 0, 3)
        };

        row.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width = new GridLength(55)
            });

        row.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });

        row.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 12, 0)
        });

        textBox = new TextBox
        {
            Text = initialValue,
            Height = 27,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(textBox, 1);
        row.Children.Add(textBox);

        parent.Children.Add(row);
    }

    private void ApplyTransformationFromControls()
    {
        if (!TryReadValue(_positionX, out double px) ||
            !TryReadValue(_positionY, out double py) ||
            !TryReadValue(_positionZ, out double pz) ||
            !TryReadValue(_rotationX, out double rx) ||
            !TryReadValue(_rotationY, out double ry) ||
            !TryReadValue(_rotationZ, out double rz) ||
            !TryReadValue(_scaleX, out double sx) ||
            !TryReadValue(_scaleY, out double sy) ||
            !TryReadValue(_scaleZ, out double sz))
        {
            MessageBox.Show(
                this,
                "Enter valid numeric values in all transformation fields.",
                "Invalid transformation",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);

            return;
        }

        if (_uniformScale?.IsChecked == true)
        {
            sy = sx;
            sz = sx;

            if (_scaleY != null)
                _scaleY.Text = sx.ToString(CultureInfo.InvariantCulture);

            if (_scaleZ != null)
                _scaleZ.Text = sx.ToString(CultureInfo.InvariantCulture);
        }

        if (Math.Abs(sx) < 0.000001 ||
            Math.Abs(sy) < 0.000001 ||
            Math.Abs(sz) < 0.000001)
        {
            MessageBox.Show(
                this,
                "Scale values must not be zero.",
                "Invalid scale",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);

            return;
        }

        ApplyObjectTransformation(
            px, py, pz,
            rx, ry, rz,
            sx, sy, sz);
    }

    private static bool TryReadValue(TextBox? box, out double value)
    {
        value = 0;

        return box != null &&
               double.TryParse(
                   box.Text,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value) &&
               !double.IsNaN(value) &&
               !double.IsInfinity(value);
    }

    private void ApplyObjectTransformation(
        double px = 0,
        double py = 0,
        double pz = 0,
        double rx = 0,
        double ry = 0,
        double rz = 0,
        double sx = 1,
        double sy = 1,
        double sz = 1)
    {
        if (_currentGeometryModels.Count == 0)
            return;

        var transform = new Transform3DGroup();

        transform.Children.Add(
            new TranslateTransform3D(
                -_initialModelCenter.X,
                -_initialModelCenter.Y,
                -_initialModelCenter.Z));

        transform.Children.Add(new ScaleTransform3D(sx, sy, sz));

        transform.Children.Add(
            new RotateTransform3D(
                new AxisAngleRotation3D(
                    new Vector3D(1, 0, 0), rx)));

        transform.Children.Add(
            new RotateTransform3D(
                new AxisAngleRotation3D(
                    new Vector3D(0, 1, 0), ry)));

        transform.Children.Add(
            new RotateTransform3D(
                new AxisAngleRotation3D(
                    new Vector3D(0, 0, 1), rz)));

        transform.Children.Add(
            new TranslateTransform3D(px, py, pz));

        _objectTransform = transform;

        foreach (GeometryModel3D model in _currentGeometryModels)
        {
            model.Transform = transform;
        }

        ApplyTransformToVisual(_wireframeVisual, transform);
        ApplyTransformToVisual(_gridVisual, transform);
        ApplyTransformToVisual(_axesVisual, transform);
        ApplyTransformToVisual(_boundsVisual, transform);
        ApplyTransformToVisual(_meshDefectVisual, transform);

        _modelCenter = new Point3D(px, py, pz);

        UpdateModelCamera();
    }

    private static void ApplyTransformToVisual(
        ModelVisual3D? visual,
        Transform3D transform)
    {
        if (visual != null)
            visual.Transform = transform;
    }

    private void ResetTransformationValues()
    {
        if (_positionX != null) _positionX.Text = "0";
        if (_positionY != null) _positionY.Text = "0";
        if (_positionZ != null) _positionZ.Text = "0";

        if (_rotationX != null) _rotationX.Text = "0";
        if (_rotationY != null) _rotationY.Text = "0";
        if (_rotationZ != null) _rotationZ.Text = "0";

        if (_scaleX != null) _scaleX.Text = "1";
        if (_scaleY != null) _scaleY.Text = "1";
        if (_scaleZ != null) _scaleZ.Text = "1";

        if (_uniformScale != null)
            _uniformScale.IsChecked = true;
    }

    private void SetPositionValues(double x, double y, double z)
    {
        if (_positionX != null)
            _positionX.Text = x.ToString(CultureInfo.InvariantCulture);

        if (_positionY != null)
            _positionY.Text = y.ToString(CultureInfo.InvariantCulture);

        if (_positionZ != null)
            _positionZ.Text = z.ToString(CultureInfo.InvariantCulture);
    }
}
