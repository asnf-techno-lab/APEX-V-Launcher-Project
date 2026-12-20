using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexVLauncher;

public sealed class RpfTextEditorWindow : Window
{
    private readonly TextBox _editor;

    public string EditedText => _editor.Text;

    public RpfTextEditorWindow(string fileName, string text)
    {
        Title = $"OpenIV Notepad - {fileName}";
        Width = 900;
        Height = 650;
        MinWidth = 600;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        Background = new SolidColorBrush(Color.FromRgb(15, 17, 23));
        Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249));

        _editor = new TextBox
        {
            Text = text,
            AcceptsReturn = true,
            AcceptsTab = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(11, 13, 18)),
            Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 48, 64)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_editor, 0);
        root.Children.Add(_editor);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var cancel = new Button
        {
            Content = "Batal",
            MinWidth = 90,
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var save = new Button
        {
            Content = "Simpan",
            MinWidth = 90,
            Padding = new Thickness(12, 7, 12, 7),
            IsDefault = true
        };
        save.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);

        Content = root;
    }
}
