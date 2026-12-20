using System;
using System.Windows;
using System.Windows.Controls;
using PortingStudio.Services;

namespace PortingStudio;

public sealed class TgaTextureBatchOptionsWindow : Window
{
    private readonly ComboBox _endianMode = new();

    public Xbox360TextureEndianMode? SelectedEndianMode { get; private set; }

    public TgaTextureBatchOptionsWindow()
    {
        Title = "Xenos texture settings";
        Width = 480;
        Height = 210;
        MinWidth = 480;
        MinHeight = 210;
        MaxWidth = 480;
        MaxHeight = 210;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "Choose the Xenos texture endian mode for this pipeline run.",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "This setting applies to supported TGA textures and embedded AssetScene RGBA8/BGRA8 and BC1/BC2/BC3/BC5 textures. RGBA8 row pitch is padded to 32 pixels; compressed block pitch is padded to 32 blocks. No game-specific format is inferred.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        _endianMode.ItemsSource = new[]
        {
            new EndianOption("None — no byte reordering", Xbox360TextureEndianMode.None),
            new EndianOption("Swap 8-bit bytes within each 16-bit word", Xbox360TextureEndianMode.Swap8In16),
            new EndianOption("Reverse bytes within each 32-bit word", Xbox360TextureEndianMode.Swap8In32),
            new EndianOption("Swap 16-bit halves within each 32-bit word", Xbox360TextureEndianMode.Swap16In32)
        };
        _endianMode.DisplayMemberPath = nameof(EndianOption.Label);
        _endianMode.SelectedIndex = -1;
        panel.Children.Add(_endianMode);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var continueButton = new Button
        {
            Content = "Continue",
            MinWidth = 90,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0)
        };
        continueButton.Click += (_, _) =>
        {
            if (_endianMode.SelectedItem is not EndianOption option)
            {
                MessageBox.Show(this, "Select an endian mode to continue.",
                    "Xenos texture settings", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SelectedEndianMode = option.Mode;
            DialogResult = true;
        };
        var cancelButton = new Button
        {
            Content = "Cancel",
            MinWidth = 90,
            Padding = new Thickness(12, 5, 12, 5),
            IsCancel = true
        };
        buttons.Children.Add(continueButton);
        buttons.Children.Add(cancelButton);
        panel.Children.Add(buttons);

        Content = panel;
    }

    private sealed record EndianOption(string Label, Xbox360TextureEndianMode Mode);
}
