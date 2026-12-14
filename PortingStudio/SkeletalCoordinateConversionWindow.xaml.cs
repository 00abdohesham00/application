using System.Globalization;
using System.Windows;
using PortingStudio.Services;

namespace PortingStudio;

public partial class SkeletalCoordinateConversionWindow : Window
{
    public MeshCoordinateTransform? SelectedTransform { get; private set; }

    public SkeletalCoordinateConversionWindow()
    {
        InitializeComponent();
    }

    private void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(
                ScaleTextBox.Text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double scale) ||
            !double.IsFinite(scale) ||
            scale <= 0 ||
            scale > float.MaxValue)
        {
            MessageBox.Show(
                this,
                "Enter a finite, positive uniform scale that can be represented as a 32-bit float.",
                "Invalid coordinate scale",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var transform = new MeshCoordinateTransform(
            Scale: scale,
            FlipX: FlipXCheckBox.IsChecked == true,
            FlipY: FlipYCheckBox.IsChecked == true,
            FlipZ: FlipZCheckBox.IsChecked == true);
        try
        {
            transform.Validate();
            SelectedTransform = transform;
            DialogResult = true;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            MessageBox.Show(this, ex.Message, "Invalid coordinate transform",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
