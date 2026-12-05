using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PuzzlerGui.Services;

namespace PuzzlerGui.Views;

/// <summary>A modal dialog that prompts for an integer value.</summary>
public sealed class PromptDialog : Window
{
    private readonly NumericUpDown _number;

    public PromptDialog(string title, string message, string label, int minimum, int maximum, int defaultValue)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _number = new NumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = defaultValue,
            FormatString = "0",
            Margin = new Thickness(0, 8, 0, 0),
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
        };

        var cancel = new Button
        {
            Content = Loc.Cancel,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => Close(null)),
        };
        var accept = new Button
        {
            Content = Loc.Ok,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(Accept),
        };

        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 0) },
                _number,
                buttons,
            },
        };
    }

    public new Task<int?> ShowDialog(Window owner) => ShowDialog<int?>(owner);

    private void Accept()
    {
        if (_number.Value is decimal value)
        {
            Close((int)value);
        }
    }

    private static class Loc
    {
        public static string Ok => LocalizationService.Instance["dialog.ok"];

        public static string Cancel => LocalizationService.Instance["dialog.cancel"];
    }
}
