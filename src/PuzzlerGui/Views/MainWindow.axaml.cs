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
    private const string PlayTrayFormat = "puzzler-gui/play-tray";
    private const string PlayPlacementFormat = "puzzler-gui/play-placement";
    private const double PlayDragThreshold = 4;

    private bool _forceClose;
    private bool _closePromptOpen;
    private string? _pendingTrayId;
    private string? _pendingPlacementId;
    private Point _playDragOrigin;
    private bool _playDragStarted;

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

        var pieceList = this.FindControl<ListBox>("PieceListBox");
        if (pieceList is not null)
        {
            pieceList.AddHandler(
                InputElement.PointerPressedEvent,
                OnPieceListPressed,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
                handledEventsToo: true);
            pieceList.AddHandler(
                InputElement.PointerMovedEvent,
                OnPieceListMoved,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
                handledEventsToo: true);
            pieceList.AddHandler(
                InputElement.PointerReleasedEvent,
                OnPieceListReleased,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
                handledEventsToo: true);
        }

        var playBoardHost = this.FindControl<Grid>("PlayBoardHost");
        if (playBoardHost is not null)
        {
            DragDrop.SetAllowDrop(playBoardHost, true);
            playBoardHost.AddHandler(DragDrop.DragOverEvent, OnPlayBoardDragOver);
            playBoardHost.AddHandler(DragDrop.DropEvent, OnPlayBoardDrop);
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
        var sizingOptions = new List<PromptOption>
        {
            new(RandomPieceSizingModes.Even, Loc["random.sizingEven"]),
            new(RandomPieceSizingModes.Balanced, Loc["random.sizingBalanced"]),
            new(RandomPieceSizingModes.Uneven, Loc["random.sizingUneven"]),
        };
        var result = await new PromptDialog(
            Loc["random.promptTitle"],
            Loc["random.promptMessage"],
            Loc["random.countLabel"],
            1,
            maxCount,
            defaultValue,
            Loc["random.sizingLabel"],
            sizingOptions,
            RandomPieceSizingModes.Normalize(ViewModel.Settings.RandomPieceSizing)).ShowDialog(this);
        if (result is null)
        {
            return;
        }

        var sizing = RandomPieceSizingModes.Normalize(result.OptionKey);
        if (ViewModel.Settings.RandomPieceSizing != sizing)
        {
            ViewModel.Settings.RandomPieceSizing = sizing;
            SettingsStore.Save(ViewModel.Settings);
        }

        ViewModel.GenerateRandomPuzzle(result.Value, sizing);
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

    // ---------------------------------------------------------------- play drag

    // The list is the common ancestor: list items mark the press as handled and
    // capture the pointer, so handlers inside the item template never see moves.
    private void OnPieceListPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ViewModel.IsPlayMode || sender is not ListBox list)
        {
            return;
        }

        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var piece = (e.Source as Control)?.DataContext as PieceModel;
        if (piece is null)
        {
            return;
        }

        ViewModel.SelectedPlayPlacement = null;
        ViewModel.SelectedPiece = piece;
        BeginPlayDrag(e, piece.Id, null);
        e.Pointer.Capture(list);
    }

    private void OnPieceListMoved(object? sender, PointerEventArgs e) => TryStartPlayDrag(e);

    private void OnPieceListReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        ResetPlayDrag();
    }

    private void OnPlayBoardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not GridCanvas canvas)
        {
            return;
        }

        var cell = canvas.HitTestCell(e.GetPosition(canvas));
        if (cell is null)
        {
            return;
        }

        if (ViewModel.TryApplyHint(cell.Value.Row, cell.Value.Column))
        {
            e.Handled = true;
            return;
        }

        var placement = ViewModel.PlacementAt(cell.Value.Row, cell.Value.Column);
        if (placement is null)
        {
            return;
        }

        ViewModel.SelectedPlayPlacement = placement;

        if (e.Properties.IsRightButtonPressed)
        {
            if (ViewModel.RotateSelectedPlayCommand.CanExecute(null))
            {
                ViewModel.RotateSelectedPlayCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        BeginPlayDrag(e, null, placement.Id);
    }

    private void OnPlayBoardMoved(object? sender, PointerEventArgs e) => TryStartPlayDrag(e);

    private void OnPlayBoardReleased(object? sender, PointerReleasedEventArgs e)
    {
        // A press and release without movement is a click, which returns the piece to the tray.
        var clicked = _pendingPlacementId;
        var dragged = _playDragStarted;
        ResetPlayDrag();

        if (!dragged && clicked is not null)
        {
            ViewModel.ReturnToTray(clicked);
        }
    }

    private void BeginPlayDrag(PointerEventArgs e, string? trayId, string? placementId)
    {
        _pendingTrayId = trayId;
        _pendingPlacementId = placementId;
        _playDragOrigin = e.GetPosition(this);
        _playDragStarted = false;
    }

    private async void TryStartPlayDrag(PointerEventArgs e)
    {
        if (_playDragStarted || (_pendingTrayId is null && _pendingPlacementId is null))
        {
            return;
        }

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _playDragOrigin.X) < PlayDragThreshold &&
            Math.Abs(position.Y - _playDragOrigin.Y) < PlayDragThreshold)
        {
            return;
        }

        var trayId = _pendingTrayId;
        var placementId = _pendingPlacementId;
        _playDragStarted = true;

        var data = CreatePlayDragData(
            trayId is not null ? PlayTrayFormat : PlayPlacementFormat,
            trayId ?? placementId!);
        var effects = trayId is not null ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Pointer.Capture(null);
        try
        {
            await DragDrop.DoDragDrop(e, data, effects);
        }
        finally
        {
            ResetPlayDrag();
        }
    }

    private static DataObject CreatePlayDragData(string format, string value)
    {
#pragma warning disable CS0618 // The DataTransfer API is not available on all target frameworks yet.
        var data = new DataObject();
        data.Set(format, value);
        return data;
#pragma warning restore CS0618
    }

    private void ResetPlayDrag()
    {
        _pendingTrayId = null;
        _pendingPlacementId = null;
        _playDragStarted = false;
        ViewModel.ClearPlayPreview();
    }

    private string? ReadPlayTrayId(DragEventArgs e)
    {
#pragma warning disable CS0618
        return e.Data.Contains(PlayTrayFormat) ? e.Data.Get(PlayTrayFormat) as string : null;
#pragma warning restore CS0618
    }

    private string? ReadPlayPlacementId(DragEventArgs e)
    {
#pragma warning disable CS0618
        return e.Data.Contains(PlayPlacementFormat) ? e.Data.Get(PlayPlacementFormat) as string : null;
#pragma warning restore CS0618
    }

    private void OnPlayBoardDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = UpdatePlayPreview(e);
        e.Handled = true;
    }

    private DragDropEffects UpdatePlayPreview(DragEventArgs e)
    {
        var canvas = this.FindControl<GridCanvas>("PlayBoardCanvas");
        if (canvas is null || !ViewModel.IsPlayMode)
        {
            ViewModel.ClearPlayPreview();
            return DragDropEffects.None;
        }

        var trayId = ReadPlayTrayId(e);
        var placementId = ReadPlayPlacementId(e);
        var cell = canvas.HitTestCell(e.GetPosition(canvas));
        if (cell is null)
        {
            ViewModel.ClearPlayPreview();
            return DragDropEffects.None;
        }

        if (trayId is not null)
        {
            var orientation = ViewModel.GetPendingOrientation(trayId);
            ViewModel.PreviewTrayPlacement(
                trayId,
                cell.Value.Row,
                cell.Value.Column,
                orientation.Rotation,
                orientation.Flipped);
            return ViewModel.PlayPreviewSurface is null ? DragDropEffects.None : DragDropEffects.Copy;
        }

        if (placementId is not null)
        {
            var dragged = ViewModel.FindPlayPlacement(placementId);
            if (dragged is null)
            {
                ViewModel.ClearPlayPreview();
                return DragDropEffects.None;
            }

            ViewModel.PreviewBoardPlacement(
                placementId,
                cell.Value.Row,
                cell.Value.Column,
                dragged.RotationDegrees / 90,
                dragged.Flipped);
            return ViewModel.PlayPreviewSurface is null ? DragDropEffects.None : DragDropEffects.Move;
        }

        ViewModel.ClearPlayPreview();
        return DragDropEffects.None;
    }

    private void OnPlayBoardDrop(object? sender, DragEventArgs e)
    {
        var canvas = this.FindControl<GridCanvas>("PlayBoardCanvas");
        var cell = canvas is null ? null : canvas.HitTestCell(e.GetPosition(canvas));
        var trayId = ReadPlayTrayId(e);
        var placementId = ReadPlayPlacementId(e);
        var effects = DragDropEffects.None;

        if (cell is not null && trayId is not null)
        {
            var orientation = ViewModel.GetPendingOrientation(trayId);
            var placed = ViewModel.PlaceFromTray(
                trayId,
                cell.Value.Row,
                cell.Value.Column,
                orientation.Rotation,
                orientation.Flipped);
            effects = placed is null ? DragDropEffects.None : DragDropEffects.Copy;
        }
        else if (cell is not null && placementId is not null)
        {
            var dragged = ViewModel.FindPlayPlacement(placementId);
            var moved = dragged is null
                ? null
                : ViewModel.MovePlacement(
                    placementId,
                    cell.Value.Row,
                    cell.Value.Column,
                    dragged.RotationDegrees / 90,
                    dragged.Flipped);
            effects = moved is null ? DragDropEffects.None : DragDropEffects.Move;
        }

        ResetPlayDrag();
        e.DragEffects = effects;
        e.Handled = true;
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
