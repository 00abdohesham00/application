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
        Title = "TGA texture batch settings";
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
            Text = "TGA images were found in this prepared package.",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Choose the Xenos endian transform explicitly. Row pitch will be padded to the next 32-pixel boundary; no game-specific format is inferred.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        _endianMode.ItemsSource = Enum.GetValues<Xbox360TextureEndianMode>();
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
            if (_endianMode.SelectedItem is not Xbox360TextureEndianMode mode)
            {
                MessageBox.Show(this, "Select an endian mode to continue.",
                    "TGA texture settings", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SelectedEndianMode = mode;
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
}
