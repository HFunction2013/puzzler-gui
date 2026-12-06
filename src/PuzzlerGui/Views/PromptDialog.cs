using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PuzzlerGui.Services;

namespace PuzzlerGui.Views;

/// <summary>One choice of an optional dropdown shown by <see cref="PromptDialog"/>.</summary>
public sealed record PromptOption(string Key, string Text);

/// <summary>What the user confirmed in <see cref="PromptDialog"/>.</summary>
public sealed record PromptDialogResult(int Value, string? OptionKey);

/// <summary>A modal dialog that prompts for an integer value and an optional choice.</summary>
public sealed class PromptDialog : Window
{
    private readonly NumericUpDown _number;
    private readonly ComboBox? _choice;
    private readonly IReadOnlyList<string> _choiceKeys = Array.Empty<string>();

    public PromptDialog(
        string title,
        string message,
        string label,
        int minimum,
        int maximum,
        int defaultValue,
        string? optionLabel = null,
        IReadOnlyList<PromptOption>? options = null,
        string? selectedOption = null)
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

        var body = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 0) },
                _number,
            },
        };

        if (options is { Count: > 0 })
        {
            _choiceKeys = options.Select(option => option.Key).ToList();
            var selectedIndex = 0;
            for (var index = 0; index < _choiceKeys.Count; index++)
            {
                if (_choiceKeys[index] == selectedOption)
                {
                    selectedIndex = index;
                    break;
                }
            }

            _choice = new ComboBox
            {
                ItemsSource = options.Select(option => option.Text).ToList(),
                SelectedIndex = selectedIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0),
            };

            body.Children.Add(new TextBlock
            {
                Text = optionLabel ?? string.Empty,
                Margin = new Thickness(0, 12, 0, 0),
            });
            body.Children.Add(_choice);
        }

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
        body.Children.Add(buttons);

        Content = body;
    }

    public new Task<PromptDialogResult?> ShowDialog(Window owner) => ShowDialog<PromptDialogResult?>(owner);

    private void Accept()
    {
        if (_number.Value is not decimal value)
        {
            return;
        }

        string? optionKey = null;
        if (_choice is not null && _choice.SelectedIndex >= 0 && _choice.SelectedIndex < _choiceKeys.Count)
        {
            optionKey = _choiceKeys[_choice.SelectedIndex];
        }

        Close(new PromptDialogResult((int)value, optionKey));
    }

    private static class Loc
    {
        public static string Ok => LocalizationService.Instance["dialog.ok"];

        public static string Cancel => LocalizationService.Instance["dialog.cancel"];
    }
}
