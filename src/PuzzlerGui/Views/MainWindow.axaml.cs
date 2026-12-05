using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PuzzlerGui.Controls;
using PuzzlerGui.Models;
using PuzzlerGui.Services;
using PuzzlerGui.ViewModels;

namespace PuzzlerGui.Views;

public sealed partial class MainWindow : Window
{
    private bool _forceClose;
    private bool _closePromptOpen;
    private string? _dragPieceTypeId;
    private string? _dragPlacementId;

    public MainWindow()
    {
        InitializeComponent();

        var boardCanvas = this.FindControl<GridCanvas>("BoardCanvas");
        if (boardCanvas is not null)
        {
            boardCanvas.CellPaintRequested += (_, args) =>
                ViewModel.PaintBoardCell(args.Row, args.Column, args.Filled);
        }

        var pieceCanvas = this.FindControl<GridCanvas>("PieceCanvas");
        if (pieceCanvas is not null)
        {
            pieceCanvas.CellPaintRequested += (_, args) =>
                ViewModel.PaintPieceCell(args.Row, args.Column, args.Filled);
        }

        var playBoardCanvas = this.FindControl<GridCanvas>("PlayBoardCanvas");
        if (playBoardCanvas is not null)
        {
            playBoardCanvas.PointerPressed += OnPlayBoardPressed;
            playBoardCanvas.PointerMoved += OnPlayBoardMoved;
            playBoardCanvas.PointerReleased += OnPlayBoardReleased;
        }

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private LocalizationService Loc => LocalizationService.Instance;

    public void OpenFile(string path) => _ = OpenPathAsync(path, confirmDiscard: false);

    public async Task AskRestoreRecoveryAsync()
    {
        var recoveryText = MainWindowViewModel.ReadRecoveryText();
        if (string.IsNullOrWhiteSpace(recoveryText))
        {
            return;
        }

        var result = await new MessageDialog(
            Loc["dialog.restoreTitle"],
            Loc["dialog.restoreMessage"],
            Loc["dialog.restore"],
            Loc["dialog.discard"],
            Loc["dialog.cancel"],
            "Restore",
            "Discard",
            "Cancel").ShowAsync(this);

        switch (result)
        {
            case "Restore":
                ViewModel.TryLoadRecoveryText(recoveryText);
                break;
            case "Discard":
                ViewModel.DiscardRecovery();
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (control && e.Key == Key.N)
        {
            e.Handled = true;
            _ = NewDocumentAsync();
        }
        else if (control && e.Key == Key.O)
        {
            e.Handled = true;
            _ = OpenWithDialogAsync();
        }
        else if (control && e.Key == Key.S)
        {
            e.Handled = true;
            _ = SaveAsync(forceDialog: shift);
        }
        else if (control && !shift && e.Key == Key.Z)
        {
            e.Handled = true;
            if (ViewModel.UndoCommand.CanExecute(null))
            {
                ViewModel.UndoCommand.Execute(null);
            }
        }
        else if (control && (e.Key == Key.Y || (shift && e.Key == Key.Z)))
        {
            e.Handled = true;
            if (ViewModel.RedoCommand.CanExecute(null))
            {
                ViewModel.RedoCommand.Execute(null);
            }
        }
        else if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (ViewModel.SolveCommand.CanExecute(null))
            {
                ViewModel.SolveCommand.Execute(null);
            }
        }
        else if (e.Key == Key.Escape && ViewModel.IsSolving)
        {
            e.Handled = true;
            ViewModel.CancelSolveCommand.Execute(null);
        }
        else if (ViewModel.SelectedTabIndex == 1 &&
                 !e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                 !e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
                 !e.KeyModifiers.HasFlag(KeyModifiers.Shift) &&
                 !IsEditingFocusElement(e.Source))
        {
            switch (e.Key)
            {
                case Key.Left:
                    if (ViewModel.PreviousSolutionCommand.CanExecute(null))
                    {
                        ViewModel.PreviousSolutionCommand.Execute(null);
                        e.Handled = true;
                    }
                    break;
                case Key.Right:
                    if (ViewModel.NextSolutionCommand.CanExecute(null))
                    {
                        ViewModel.NextSolutionCommand.Execute(null);
                        e.Handled = true;
                    }
                    break;
                case Key.Home:
                    if (ViewModel.FirstSolutionCommand.CanExecute(null))
                    {
                        ViewModel.FirstSolutionCommand.Execute(null);
                        e.Handled = true;
                    }
                    break;
                case Key.End:
                    if (ViewModel.LastSolutionCommand.CanExecute(null))
                    {
                        ViewModel.LastSolutionCommand.Execute(null);
                        e.Handled = true;
                    }
                    break;
            }
        }
    }

    private static bool IsEditingFocusElement(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        Visual? current = visual;
        while (current is not null)
        {
            if (current is TextBox or NumericUpDown or ComboBox or ListBox or Menu or MenuItem)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_forceClose)
        {
            base.OnClosing(e);
            return;
        }

        var viewModel = DataContext as MainWindowViewModel;
        if (viewModel is null)
        {
            base.OnClosing(e);
            return;
        }

        if (viewModel.IsSolving)
        {
            viewModel.CancelSolveCommand.Execute(null);
        }

        if (!viewModel.IsDirty)
        {
            viewModel.PrepareForCleanExit();
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        _ = ConfirmCloseAsync();
    }

    internal async Task ConfirmCloseAsync()
    {
        if (_closePromptOpen)
        {
            return;
        }

        _closePromptOpen = true;
        try
        {
            if (await ConfirmDiscardAsync())
            {
                _forceClose = true;
                Close();
            }
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        var viewModel = ViewModel;
        if (!viewModel.IsDirty)
        {
            return true;
        }

        var result = await new MessageDialog(
            Loc["dialog.unsavedTitle"],
            string.Format(Loc["dialog.unsavedMessage"], viewModel.CurrentFileName),
            Loc["dialog.save"],
            Loc["dialog.discard"],
            Loc["dialog.cancel"],
            "Save",
            "Discard",
            "Cancel").ShowAsync(this);

        return result switch
        {
            "Save" => await SaveAsync(forceDialog: false),
            "Discard" => DiscardAndPrepare(),
            _ => false,
        };

        bool DiscardAndPrepare()
        {
            ViewModel.PrepareForCleanExit();
            return true;
        }
    }

    private async Task NewDocumentAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        ViewModel.NewDocument();
    }

    private async Task OpenWithDialogAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc["file.openTitle"],
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc["file.puzzleFilter"])
                {
                    Patterns = new[] { "*.pzle" },
                },
                new FilePickerFileType(Loc["file.allFiles"])
                {
                    Patterns = new[] { "*" },
                },
            },
        });

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (path is null)
        {
            await ShowError(Loc["error.cannotOpenFile"], Loc["error.noLocalPath"]);
            return;
        }

        await OpenPathAsync(path, confirmDiscard: false);
    }

    private async Task<bool> OpenPathAsync(string path, bool confirmDiscard)
    {
        if (confirmDiscard && !await ConfirmDiscardAsync())
        {
            return false;
        }

        if (!ViewModel.LoadFile(path, out var error))
        {
            await ShowError(Loc["error.cannotOpenPuzzle"], error ?? Loc["error.unknown"]);
            return false;
        }

        return true;
    }

    private async Task<bool> SaveAsync(bool forceDialog)
    {
        var viewModel = ViewModel;
        var path = forceDialog ? null : viewModel.CurrentFilePath;
        if (path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc["file.saveTitle"],
                SuggestedFileName = viewModel.CurrentFilePath is null
                    ? Loc["file.defaultPuzzleName"]
                    : Path.GetFileName(viewModel.CurrentFilePath),
                DefaultExtension = "pzle",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType(Loc["file.puzzleFilter"])
                    {
                        Patterns = new[] { "*.pzle" },
                    },
                },
            });

            if (file is null)
            {
                return false;
            }

            path = file.TryGetLocalPath() ?? file.Path.LocalPath;
        }

        if (!viewModel.SaveTo(path, out var error))
        {
            await ShowError(Loc["error.cannotSavePuzzle"], error ?? Loc["error.unknown"]);
            return false;
        }

        return true;
    }

    private async Task ShowError(string title, string message) =>
        await new MessageDialog(title, message, Loc["dialog.ok"]).ShowAsync(this);

    // ------------------------------------------------------------------ menu

    private async void OnNewClick(object? sender, RoutedEventArgs e) => await NewDocumentAsync();

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await OpenWithDialogAsync();

    private async void OnSaveClick(object? sender, RoutedEventArgs e) => await SaveAsync(false);

    private async void OnSaveAsClick(object? sender, RoutedEventArgs e) => await SaveAsync(true);

    private async void OnSampleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string fileName })
        {
            return;
        }

        var path = Path.Combine(ViewModel.SamplesDirectory, fileName);
        if (!File.Exists(path))
        {
            await ShowError(Loc["error.sampleNotFound"], string.Format(Loc["error.sampleNotFoundAt"], path));
            return;
        }

        await OpenPathAsync(path, confirmDiscard: true);
    }

    private async void OnRandomPuzzleClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Document.Board.PlayableCells <= 0)
        {
            await ShowError(Loc["dialog.error"], Loc["validation.boardEmpty"]);
            return;
        }

        if (ViewModel.Document.Pieces.Count > 0)
        {
            var confirm = await new MessageDialog(
                Loc["random.overwriteTitle"],
                Loc["random.overwriteMessage"],
                Loc["dialog.overwrite"],
                Loc["dialog.cancel"],
                null,
                "Replace",
                "Cancel").ShowAsync(this);
            if (confirm != "Replace")
            {
                return;
            }
        }

        var maxCount = ViewModel.Document.Board.PlayableCells;
        var defaultValue = Math.Clamp(
            ViewModel.Document.Pieces.Sum(piece => piece.Count),
            1,
            maxCount);
        var count = await new PromptDialog(
            Loc["random.promptTitle"],
            Loc["random.promptMessage"],
            Loc["random.countLabel"],
            1,
            maxCount,
            defaultValue).ShowDialog(this);
        if (count is not int value)
        {
            return;
        }

        ViewModel.GenerateRandomPuzzle(value);
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    private void OnSolveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SolveCommand.CanExecute(null))
        {
            ViewModel.SolveCommand.Execute(null);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) =>
        ViewModel.CancelSolveCommand.Execute(null);

    private void OnValidateClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.ValidateWithSolverCommand.CanExecute(null))
        {
            ViewModel.ValidateWithSolverCommand.Execute(null);
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(ViewModel.Settings);
        var accepted = await dialog.ShowDialog<bool>(this);
        if (accepted)
        {
            ViewModel.SetSolverPath(dialog.SolverPath);
            ViewModel.Settings.Language = dialog.SelectedLanguageCode;
            Loc.SetLanguage(dialog.SelectedLanguageCode);
            SettingsStore.Save(ViewModel.Settings);
            ViewModel.SetBanner(
                BannerKind.Info,
                ViewModel.SolverFound ? Loc["solver.ready"] : Loc["solver.notFound"]);
        }
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e) =>
        await new AboutWindow().ShowDialog(this);

    private void OnThemeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string theme })
        {
            return;
        }

        if (Application.Current is not { } application)
        {
            return;
        }

        application.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        ViewModel.Settings.Theme = theme;
        SettingsStore.Save(ViewModel.Settings);
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        var name = ViewModel.Document.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Loc["file.untitled"];
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc["file.exportTitle"],
            SuggestedFileName = $"{name}-solutions.json",
            DefaultExtension = "json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType(Loc["file.jsonFilter"])
                {
                    Patterns = new[] { "*.json" },
                },
            },
        });

        if (file is null)
        {
            return;
        }

        var path = file.TryGetLocalPath() ?? file.Path.LocalPath;
        if (!ViewModel.SaveReportJson(path, out var error))
        {
            await ShowError(Loc["error.cannotExport"], error ?? Loc["error.unknown"]);
        }
    }

    private void OnPlayTrayItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: PlayTrayItem item })
        {
            _dragPieceTypeId = item.PieceTypeId;
            _dragPlacementId = null;
        }
    }

    private void OnHintPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel.ApplyHint();
        e.Handled = true;
    }

    private void OnPlayBoardMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not GridCanvas canvas)
        {
            return;
        }

        var cell = canvas.HitTestCell(e.GetPosition(canvas));
        if (cell is null)
        {
            ViewModel.ClearPlayPreview();
            return;
        }

        if (_dragPieceTypeId is not null)
        {
            ViewModel.PreviewTrayPlacement(_dragPieceTypeId, cell.Value.Row, cell.Value.Column, 0, false);
        }
        else if (_dragPlacementId is not null)
        {
            var dragged = ViewModel.FindPlayPlacement(_dragPlacementId);
            var rotation = dragged?.RotationDegrees / 90 ?? 0;
            var flipped = dragged?.Flipped ?? false;
            ViewModel.PreviewBoardPlacement(_dragPlacementId, cell.Value.Row, cell.Value.Column, rotation, flipped);
        }
        else
        {
            ViewModel.ClearPlayPreview();
        }
    }

    private void OnPlayBoardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not GridCanvas canvas)
        {
            return;
        }

        ViewModel.ClearPlayPreview();
        var cell = canvas.HitTestCell(e.GetPosition(canvas));
        if (cell is null)
        {
            return;
        }

        var placement = ViewModel.PlacementAt(cell.Value.Row, cell.Value.Column);
        if (placement is not null)
        {
            ViewModel.SelectedPlayPlacement = placement;
            _dragPlacementId = placement.Id;
        }

        if (e.Properties.IsRightButtonPressed && placement is not null &&
            ViewModel.RotateSelectedPlayCommand.CanExecute(null))
        {
            ViewModel.RotateSelectedPlayCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPlayBoardReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not GridCanvas canvas)
        {
            return;
        }

        var cell = canvas.HitTestCell(e.GetPosition(canvas));
        if (cell is null)
        {
            ClearPlayDrag();
            return;
        }

        if (_dragPlacementId is not null)
        {
            var existing = ViewModel.PlacementAt(cell.Value.Row, cell.Value.Column);
            if (existing?.Id == _dragPlacementId)
            {
                ViewModel.ReturnToTray(_dragPlacementId);
            }
            else
            {
                var dragged = ViewModel.FindPlayPlacement(_dragPlacementId);
                var rotation = dragged?.RotationDegrees / 90 ?? 0;
                var flipped = dragged?.Flipped ?? false;
                ViewModel.MovePlacement(_dragPlacementId, cell.Value.Row, cell.Value.Column, rotation, flipped);
            }
        }
        else if (_dragPieceTypeId is not null)
        {
            ViewModel.PlaceFromTray(_dragPieceTypeId, cell.Value.Row, cell.Value.Column, 0, false);
        }

        ClearPlayDrag();
    }

    private void ClearPlayDrag()
    {
        _dragPieceTypeId = null;
        _dragPlacementId = null;
        ViewModel.ClearPlayPreview();
    }

    // ------------------------------------------------------------ drag & drop

    private void OnDragOver(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618 // The DataTransfer API is not available on all target frameworks yet.
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
#pragma warning restore CS0618
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618
        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        if (files is null)
        {
            return;
        }

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path is null || !path.EndsWith(".pzle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            await OpenPathAsync(path, confirmDiscard: true);
            return;
        }

        await ShowError(Loc["error.unsupportedFile"], Loc["error.unsupportedFileMessage"]);
    }
}
