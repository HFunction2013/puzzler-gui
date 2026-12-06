using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using PuzzlerGui.Models;
using PuzzlerGui.Services;

namespace PuzzlerGui.ViewModels;

public partial class MainWindowViewModel
{
    private readonly ObservableCollection<PlayTrayItem> _playTray = new();
    private readonly ObservableCollection<PlayPlacement> _playPlacements = new();
    private readonly Stack<PlaySnapshot> _playUndo = new();
    private readonly Stack<PlaySnapshot> _playRedo = new();
    private readonly List<PlayPlacement> _targetPlacements = new();
    private DispatcherTimer _playTimer = null!;
    private DateTimeOffset _playStarted;
    private int _playHintCount;
    private bool _isPlayMode;
    private PlayPlacement? _selectedPlayPlacement;
    private GridData? _playBoardSurface;
    private GridData? _playHintSurface;
    private GridData? _playPreviewSurface;
    private PlayPlacement? _hintTarget;

    public ObservableCollection<PlayTrayItem> PlayTray => _playTray;

    public ObservableCollection<PlayPlacement> PlayPlacements => _playPlacements;

    public bool IsPlayMode
    {
        get => _isPlayMode;
        private set
        {
            if (SetProperty(ref _isPlayMode, value))
            {
                OnPropertyChanged(nameof(CanEnterPlay));
                OnPropertyChanged(nameof(CanUndoPlay));
                OnPropertyChanged(nameof(CanRedoPlay));
                EnterPlayCommand.NotifyCanExecuteChanged();
                ExitPlayCommand.NotifyCanExecuteChanged();
                ShowHintCommand.NotifyCanExecuteChanged();
                UndoPlayCommand.NotifyCanExecuteChanged();
                RedoPlayCommand.NotifyCanExecuteChanged();
                RotateSelectedPlayCommand.NotifyCanExecuteChanged();
                FlipSelectedPlayCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public PlayPlacement? SelectedPlayPlacement
    {
        get => _selectedPlayPlacement;
        set
        {
            if (SetProperty(ref _selectedPlayPlacement, value))
            {
                RotateSelectedPlayCommand.NotifyCanExecuteChanged();
                FlipSelectedPlayCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public GridData? PlayBoardSurface
    {
        get => _playBoardSurface;
        private set => SetProperty(ref _playBoardSurface, value);
    }

    public GridData? PlayHintSurface
    {
        get => _playHintSurface;
        private set => SetProperty(ref _playHintSurface, value);
    }

    public GridData? PlayPreviewSurface
    {
        get => _playPreviewSurface;
        private set => SetProperty(ref _playPreviewSurface, value);
    }

    public string PlayElapsedText => string.Format(Loc["stat.elapsedSeconds"], (_playTimer.IsEnabled ? DateTimeOffset.Now - _playStarted : TimeSpan.Zero).TotalSeconds);

    public string PlayHintText => string.Format(Loc["play.hintCount"], _playHintCount);

    public string PlayRemainingText =>
        string.Format(Loc["play.remaining"], _playTray.Sum(item => item.Remaining));

    public string PlayStatusText => IsPlayMode ? Loc["play.started"] : Loc["status.ready"];

    public bool CanEnterPlay => !_isSolving && !_isPlayMode;

    public bool CanUndoPlay => _isPlayMode && _playUndo.Count > 0;

    public bool CanRedoPlay => _isPlayMode && _playRedo.Count > 0;

    private void InitializePlay()
    {
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _playTimer.Tick += (_, _) =>
        {
            OnPropertyChanged(nameof(PlayElapsedText));
        };
    }

    [RelayCommand(CanExecute = nameof(CanEnterPlay))]
    private async Task EnterPlayAsync()
    {
        ClearBanner();
        _document.Validate(out var errors, out _);
        if (errors.Count > 0)
        {
            SetBanner(BannerKind.Error, string.Format(Loc["banner.fixErrors"], errors[0]));
            return;
        }

        if (!SolverFound)
        {
            SetBanner(BannerKind.Error, Loc["banner.solverMissing"]);
            return;
        }

        var outcome = await _runner.SolveAsync(_document, BuildSolveParameters(), CancellationToken.None);
        if (outcome.Status != SolveStatus.Success)
        {
            SetBanner(BannerKind.Warning, LocalizeOutcomeMessage(outcome));
            return;
        }

        _targetPlacements.Clear();
        var report = outcome.Report;
        var solution = report?.Solutions.FirstOrDefault();
        if (report is not null && solution is not null)
        {
            foreach (var placement in solution.Placements)
            {
                var piece = _document.Pieces.FirstOrDefault(candidate => candidate.Id == placement.Piece);
                var colorIndex = piece?.ColorIndex ?? placement.PieceIndex + 1;
                var cells = placement.Cells
                    .Where(cell => cell.Length >= 2)
                    .Select(cell => new PlayCell(cell[1], cell[0]))
                    .ToList();
                _targetPlacements.Add(new PlayPlacement(
                    Guid.NewGuid().ToString("N"),
                    placement.Piece,
                    placement.Piece,
                    colorIndex,
                    placement.RotationDegrees,
                    placement.Flipped,
                    cells));
            }
        }

        ResetPlayState();
        IsPlayMode = true;
        _playStarted = DateTimeOffset.Now;
        _playTimer.Start();
        StatusText = Loc["play.started"];
    }

    [RelayCommand(CanExecute = nameof(IsPlayMode))]
    private void ExitPlay()
    {
        _playTimer.Stop();
        ClearPlayState();
        IsPlayMode = false;
        StatusText = Loc["status.ready"];
    }

    [RelayCommand(CanExecute = nameof(IsPlayMode))]
    private async Task ShowHint()
    {
        if (_targetPlacements.Count == 0)
        {
            return;
        }

        // Prefer the removal strategy: find the smallest set of wrong pieces to
        // send back to the tray so the kept pieces can still be completed.
        if (_playPlacements.Count > 0 && PuzzlerNative.IsLockedAvailable)
        {
            var plan = await FindMinimalRemovalAsync(CancellationToken.None).ConfigureAwait(true);
            switch (plan.Kind)
            {
                case RemovalKind.Found:
                    ApplyRemoval(plan.RemoveIds);
                    return;
                case RemovalKind.TimedOut:
                    StatusText = Loc["play.hintTooComplex"];
                    return;
                default:
                    // Nothing needs removal; fall through to the ghost placement.
                    break;
            }
        }

        ShowGhostHint();
    }

    private void ShowGhostHint()
    {
        var missing = _targetPlacements.FirstOrDefault(target =>
            !_playPlacements.Any(placed =>
                placed.PieceTypeId == target.PieceTypeId && placed.Matches(target.Cells)));
        if (missing is null)
        {
            PlayHintSurface = null;
            return;
        }

        _hintTarget = missing;
        PlayHintSurface = BuildBoardSurface(new[] { missing });
        _playHintCount++;
        OnPropertyChanged(nameof(PlayHintText));
        StatusText = Loc["play.hintShown"];
    }

    private async Task<RemovalPlan> FindMinimalRemovalAsync(CancellationToken cancellationToken)
    {
        var placements = _playPlacements.ToList();
        var stopwatch = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(1.0);

        // Keeping every current piece must already be feasible: nothing to remove.
        if (await CheckFeasibleAsync(placements, cancellationToken).ConfigureAwait(true))
        {
            return RemovalPlan.NotNeeded;
        }

        for (var removalCount = 1; removalCount <= placements.Count; removalCount++)
        {
            foreach (var removed in Combinations(placements.Count, removalCount))
            {
                if (stopwatch.Elapsed > budget)
                {
                    return RemovalPlan.TimedOut;
                }

                var kept = placements
                    .Where((_, index) => !removed.Contains(index))
                    .ToList();
                if (await CheckFeasibleAsync(kept, cancellationToken).ConfigureAwait(true))
                {
                    var removeIds = removed.Select(index => placements[index].Id).ToList();
                    return RemovalPlan.Found(removeIds);
                }
            }
        }

        return RemovalPlan.TimedOut;
    }

    private async Task<bool> CheckFeasibleAsync(
        IReadOnlyList<PlayPlacement> kept,
        CancellationToken cancellationToken)
    {
        var outcome = await _runner
            .CheckFeasibilityAsync(_document, kept, cancellationToken)
            .ConfigureAwait(true);
        return outcome == PuzzlerRunner.Feasibility.Solvable;
    }

    private void ApplyRemoval(IReadOnlyList<string> removeIds)
    {
        PushPlaySnapshot();
        foreach (var id in removeIds)
        {
            var existing = _playPlacements.FirstOrDefault(placement => placement.Id == id);
            if (existing is null)
            {
                continue;
            }

            _playPlacements.Remove(existing);
            var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == existing.PieceTypeId);
            if (trayItem is not null)
            {
                trayItem.Remaining++;
            }
        }

        SelectedPlayPlacement = null;
        _playHintCount++;
        OnPropertyChanged(nameof(PlayHintText));
        StatusText = string.Format(Loc["play.hintRemoved"], removeIds.Count);
        AfterPlayMutation();
    }

    /// <summary>All index combinations of size <paramref name="k"/> from 0..n-1.</summary>
    internal static IEnumerable<int[]> Combinations(int n, int k)
    {
        if (k < 0 || k > n)
        {
            yield break;
        }

        var current = Enumerable.Range(0, k).ToArray();
        while (true)
        {
            yield return current.ToArray();
            var i = k - 1;
            while (i >= 0 && current[i] == n - k + i)
            {
                i--;
            }

            if (i < 0)
            {
                yield break;
            }

            current[i]++;
            for (var j = i + 1; j < k; j++)
            {
                current[j] = current[j - 1] + 1;
            }
        }
    }

    public bool TryApplyHint(int row, int col)
    {
        if (_hintTarget is null ||
            !_hintTarget.Cells.Any(cell => cell.Row == row && cell.Column == col))
        {
            return false;
        }

        ApplyHint();
        return true;
    }

    public void ApplyHint()
    {
        if (_hintTarget is null || !IsPlayMode)
        {
            return;
        }

        var target = _hintTarget;
        var anchorRow = target.Cells.Min(cell => cell.Row);
        var anchorCol = target.Cells.Min(cell => cell.Column);
        var rotation = target.RotationDegrees / 90;
        var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == target.PieceTypeId);

        if (trayItem?.Remaining > 0)
        {
            PlaceFromTray(target.PieceTypeId, anchorRow, anchorCol, rotation, target.Flipped);
        }
        else
        {
            var existing = _playPlacements.FirstOrDefault(item => item.PieceTypeId == target.PieceTypeId);
            if (existing is not null)
            {
                MovePlacement(existing.Id, anchorRow, anchorCol, rotation, target.Flipped);
            }
        }

        ClearHint();
    }

    [RelayCommand(CanExecute = nameof(CanUndoPlay))]
    private void UndoPlay()
    {
        if (!CanUndoPlay)
        {
            return;
        }

        var current = CapturePlaySnapshot();
        var previous = _playUndo.Pop();
        _playRedo.Push(current);
        ClearHint();
        ApplyPlaySnapshot(previous);
        StatusText = Loc["status.undo"];
    }

    [RelayCommand(CanExecute = nameof(CanRedoPlay))]
    private void RedoPlay()
    {
        if (!CanRedoPlay)
        {
            return;
        }

        var current = CapturePlaySnapshot();
        var next = _playRedo.Pop();
        _playUndo.Push(current);
        ClearHint();
        ApplyPlaySnapshot(next);
        StatusText = Loc["status.redo"];
    }

    [RelayCommand(CanExecute = nameof(CanRotateSelectedPlay))]
    private void RotateSelectedPlay()
    {
        if (_selectedPlayPlacement is null)
        {
            return;
        }

        var source = FindPiece(_selectedPlayPlacement.PieceTypeId);
        if (source is null)
        {
            return;
        }

        var nextRotation = (_selectedPlayPlacement.RotationDegrees / 90 + 1) % 4;
        var anchorRow = _selectedPlayPlacement.Cells.Min(cell => cell.Row);
        var anchorCol = _selectedPlayPlacement.Cells.Min(cell => cell.Column);
        var cells = BuildOrientedCells(source.Shape, anchorRow, anchorCol, nextRotation, _selectedPlayPlacement.Flipped);
        if (!CellsValid(cells) || Overlaps(cells, _selectedPlayPlacement.Id))
        {
            return;
        }

        PushPlaySnapshot();
        _selectedPlayPlacement.Cells.Clear();
        foreach (var cell in cells)
        {
            _selectedPlayPlacement.Cells.Add(cell);
        }

        _selectedPlayPlacement.RotationDegrees = nextRotation * 90;
        ClearHint();
        RefreshPlaySurfaces();
        CheckWin();
    }

    [RelayCommand(CanExecute = nameof(CanRotateSelectedPlay))]
    private void FlipSelectedPlay()
    {
        if (_selectedPlayPlacement is null)
        {
            return;
        }

        var source = FindPiece(_selectedPlayPlacement.PieceTypeId);
        if (source is null)
        {
            return;
        }

        var rotation = _selectedPlayPlacement.RotationDegrees / 90;
        var anchorRow = _selectedPlayPlacement.Cells.Min(cell => cell.Row);
        var anchorCol = _selectedPlayPlacement.Cells.Min(cell => cell.Column);
        var cells = BuildOrientedCells(source.Shape, anchorRow, anchorCol, rotation, !_selectedPlayPlacement.Flipped);
        if (!CellsValid(cells) || Overlaps(cells, _selectedPlayPlacement.Id))
        {
            return;
        }

        PushPlaySnapshot();
        _selectedPlayPlacement.Cells.Clear();
        foreach (var cell in cells)
        {
            _selectedPlayPlacement.Cells.Add(cell);
        }

        _selectedPlayPlacement.Flipped = !_selectedPlayPlacement.Flipped;
        ClearHint();
        RefreshPlaySurfaces();
        CheckWin();
    }

    private bool CanRotateSelectedPlay => IsPlayMode && _selectedPlayPlacement is not null;

    [RelayCommand]
    private void GenerateRandomPuzzle() =>
        GenerateRandomPuzzle(_document.Pieces.Sum(piece => piece.Count), Settings.RandomPieceSizing);

    public void GenerateRandomPuzzle(int requestedCount) =>
        GenerateRandomPuzzle(requestedCount, Settings.RandomPieceSizing);

    public void GenerateRandomPuzzle(int requestedCount, string sizing)
    {
        requestedCount = Math.Clamp(requestedCount, 1, _document.Board.PlayableCells);

        PushEditorSnapshot();
        _suppressDocumentEvents = true;
        try
        {
            var groups = PartitionBoard(_document.Board, requestedCount, sizing);
            _document.Pieces.Clear();
            for (var index = 0; index < groups.Count; index++)
            {
                var shape = ShapeModel.FromCells(groups[index]);
                var piece = new PieceModel($"piece{index + 1}", shape, 1);
                _document.Pieces.Add(piece);
            }
        }
        finally
        {
            _suppressDocumentEvents = false;
        }

        RefreshDocumentState(markDirty: true);
        ClearReport();
        _baseline = CaptureSnapshot();
        StatusText = Loc["play.randomGenerated"];
    }

    private void PushEditorSnapshot()
    {
        _undoStack.Push(_baseline ?? CaptureSnapshot());
        _redoStack.Clear();
    }

    public PlayPlacement? PlaceFromTray(string pieceTypeId, int row, int col, int rotation, bool flipped)
    {
        if (!IsPlayMode)
        {
            return null;
        }

        var source = FindPiece(pieceTypeId);
        var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == pieceTypeId);
        if (source is null || trayItem is null || trayItem.Remaining <= 0)
        {
            return null;
        }

        var cells = BuildOrientedCells(source.Shape, row, col, rotation, flipped);
        if (!CellsValid(cells) || Overlaps(cells, null))
        {
            return null;
        }

        PushPlaySnapshot();
        var placement = new PlayPlacement(
            Guid.NewGuid().ToString("N"),
            pieceTypeId,
            source.Id,
            source.ColorIndex,
            rotation * 90,
            flipped,
            cells);
        _playPlacements.Add(placement);
        trayItem.Remaining--;
        SelectedPlayPlacement = placement;
        AfterPlayMutation();
        return placement;
    }

    public PlayPlacement? MovePlacement(string placementId, int row, int col, int rotation, bool flipped)
    {
        if (!IsPlayMode)
        {
            return null;
        }

        var existing = _playPlacements.FirstOrDefault(item => item.Id == placementId);
        var source = FindPiece(existing?.PieceTypeId ?? string.Empty);
        if (existing is null || source is null)
        {
            return null;
        }

        var cells = BuildOrientedCells(source.Shape, row, col, rotation, flipped);
        if (!CellsValid(cells) || Overlaps(cells, existing.Id))
        {
            return null;
        }

        PushPlaySnapshot();
        _playPlacements.Remove(existing);
        var moved = new PlayPlacement(
            existing.Id,
            existing.PieceTypeId,
            existing.PieceName,
            existing.ColorIndex,
            rotation * 90,
            flipped,
            cells);
        _playPlacements.Add(moved);
        SelectedPlayPlacement = moved;
        AfterPlayMutation();
        return moved;
    }

    public PlayPlacement? PlacementAt(int row, int col) =>
        _playPlacements.FirstOrDefault(placement =>
            placement.Cells.Any(cell => cell.Row == row && cell.Column == col));

    public PlayPlacement? FindPlayPlacement(string placementId) =>
        _playPlacements.FirstOrDefault(placement => placement.Id == placementId);

    public void PreviewTrayPlacement(string pieceTypeId, int row, int col, int rotation, bool flipped)
    {
        var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == pieceTypeId);
        var preview = trayItem?.Remaining > 0
            ? BuildPreview(pieceTypeId, null, row, col, rotation, flipped)
            : null;
        PlayPreviewSurface = preview is null ? null : BuildBoardSurface(new[] { preview });
    }

    public void PreviewBoardPlacement(string placementId, int row, int col, int rotation, bool flipped)
    {
        var existing = FindPlayPlacement(placementId);
        var preview = existing is null
            ? null
            : BuildPreview(existing.PieceTypeId, existing.Id, row, col, rotation, flipped);
        PlayPreviewSurface = preview is null ? null : BuildBoardSurface(new[] { preview });
    }

    public void ClearPlayPreview() => PlayPreviewSurface = null;

    private PlayPlacement? BuildPreview(string pieceTypeId, string? existingId, int row, int col, int rotation, bool flipped)
    {
        var source = FindPiece(pieceTypeId);
        if (source is null)
        {
            return null;
        }

        var cells = BuildOrientedCells(source.Shape, row, col, rotation, flipped);
        if (!CellsValid(cells) || Overlaps(cells, existingId))
        {
            return null;
        }

        return new PlayPlacement(
            Guid.NewGuid().ToString("N"),
            pieceTypeId,
            source.Id,
            source.ColorIndex,
            rotation * 90,
            flipped,
            cells);
    }

    public void ReturnToTray(string placementId)
    {
        if (!IsPlayMode)
        {
            return;
        }

        var existing = _playPlacements.FirstOrDefault(item => item.Id == placementId);
        if (existing is null)
        {
            return;
        }

        PushPlaySnapshot();
        _playPlacements.Remove(existing);
        var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == existing.PieceTypeId);
        if (trayItem is not null)
        {
            trayItem.Remaining++;
        }

        SelectedPlayPlacement = null;
        AfterPlayMutation();
    }

    private void ResetPlayState()
    {
        _playPlacements.Clear();
        _playTray.Clear();
        _playUndo.Clear();
        _playRedo.Clear();
        PlayHintSurface = null;
        PlayPreviewSurface = null;
        _hintTarget = null;
        SelectedPlayPlacement = null;
        _playHintCount = 0;
        OnPropertyChanged(nameof(PlayHintText));

        foreach (var piece in _document.Pieces)
        {
            _playTray.Add(new PlayTrayItem(piece.Id, piece.Id, piece.ColorIndex, piece.Count, piece.Shape.Clone()));
        }

        RefreshPlaySurfaces();
    }

    private void ClearPlayState()
    {
        _playPlacements.Clear();
        _playTray.Clear();
        _playUndo.Clear();
        _playRedo.Clear();
        PlayHintSurface = null;
        PlayPreviewSurface = null;
        _hintTarget = null;
        SelectedPlayPlacement = null;
    }

    private void ClearHint()
    {
        _hintTarget = null;
        PlayHintSurface = null;
    }

    private void AfterPlayMutation()
    {
        if (_hintTarget is not null)
        {
            ClearHint();
        }

        ClearPlayPreview();
        RefreshPlaySurfaces();
        OnPropertyChanged(nameof(PlayRemainingText));
        OnPropertyChanged(nameof(CanUndoPlay));
        OnPropertyChanged(nameof(CanRedoPlay));
        UndoPlayCommand.NotifyCanExecuteChanged();
        RedoPlayCommand.NotifyCanExecuteChanged();
        CheckWin();
    }

    private void RefreshPlaySurfaces()
    {
        PlayBoardSurface = BuildBoardSurface(_playPlacements);
        OnPropertyChanged(nameof(PlayRemainingText));
    }

    private bool CellsValid(IReadOnlyList<PlayCell> cells)
    {
        return cells.All(cell => _document.Board.IsPlayable(cell.Row, cell.Column));
    }

    private bool Overlaps(IReadOnlyList<PlayCell> cells, string? excludedPlacementId)
    {
        foreach (var placement in _playPlacements)
        {
            if (placement.Id == excludedPlacementId)
            {
                continue;
            }

            foreach (var existing in placement.Cells)
            {
                if (cells.Any(cell => cell.Row == existing.Row && cell.Column == existing.Column))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<PlayCell> BuildOrientedCells(
        ShapeModel shape,
        int anchorRow,
        int anchorCol,
        int rotation,
        bool flipped)
    {
        var coords = new List<(int Row, int Column)>();
        for (var row = 0; row < shape.Height; row++)
        {
            for (var col = 0; col < shape.Width; col++)
            {
                if (shape.IsFilled(row, col))
                {
                    coords.Add((row, col));
                }
            }
        }

        if (flipped)
        {
            coords = coords.Select(cell => (cell.Row, shape.Width - 1 - cell.Column)).ToList();
        }

        for (var turn = 0; turn < rotation; turn++)
        {
            var height = shape.Height;
            coords = coords.Select(cell => (cell.Column, height - 1 - cell.Row)).ToList();
        }

        var minRow = coords.Min(cell => cell.Row);
        var minCol = coords.Min(cell => cell.Column);
        return coords
            .Select(cell => new PlayCell(anchorRow + cell.Row - minRow, anchorCol + cell.Column - minCol))
            .ToList();
    }

    private static GridData BuildBoardSurface(IEnumerable<PlayPlacement> placements)
    {
        var width = 1;
        var height = 1;
        var cells = new int[1];
        var labels = new[] { string.Empty };
        var list = placements.ToList();
        if (list.Count > 0)
        {
            width = list.Max(placement => placement.Cells.Max(cell => cell.Column)) + 1;
            height = list.Max(placement => placement.Cells.Max(cell => cell.Row)) + 1;
            cells = new int[width * height];
            labels = new string[width * height];
            foreach (var placement in list)
            {
                foreach (var cell in placement.Cells)
                {
                    var index = cell.Row * width + cell.Column;
                    cells[index] = placement.ColorIndex;
                    labels[index] = placement.ColorIndex.ToString();
                }
            }
        }

        return new GridData(width, height, cells, labels, Palette.All);
    }

    private PlaySnapshot CapturePlaySnapshot() => new(
        _playPlacements.Select(placement => new PlayPlacement(
            placement.Id,
            placement.PieceTypeId,
            placement.PieceName,
            placement.ColorIndex,
            placement.RotationDegrees,
            placement.Flipped,
            placement.Cells.ToList())).ToList(),
        _playTray.ToDictionary(item => item.PieceTypeId, item => item.Remaining));

    private void ApplyPlaySnapshot(PlaySnapshot snapshot)
    {
        _playPlacements.Clear();
        foreach (var placement in snapshot.Placements)
        {
            _playPlacements.Add(placement);
        }

        foreach (var item in _playTray)
        {
            item.Remaining = snapshot.RemainingByPiece.GetValueOrDefault(item.PieceTypeId);
        }

        SelectedPlayPlacement = null;
        RefreshPlaySurfaces();
        OnPropertyChanged(nameof(PlayRemainingText));
    }

    private void PushPlaySnapshot()
    {
        _playUndo.Push(CapturePlaySnapshot());
        _playRedo.Clear();
    }

    private void CheckWin()
    {
        if (_targetPlacements.Count == 0 || _playPlacements.Count != _targetPlacements.Count)
        {
            return;
        }

        var won = _targetPlacements.All(target =>
            _playPlacements.Any(placed =>
                placed.PieceTypeId == target.PieceTypeId && placed.Matches(target.Cells)));
        if (!won)
        {
            return;
        }

        _playTimer.Stop();
        SetBanner(BannerKind.Success, Loc["play.won"]);
        StatusText = Loc["play.won"];
    }

    private PieceModel? FindPiece(string id) =>
        _document.Pieces.FirstOrDefault(piece => piece.Id == id);

    internal static List<List<(int Row, int Column)>> PartitionBoard(BoardModel board, int groupCount, string sizing)
    {
        var playable = new List<(int Row, int Column)>();
        for (var row = 0; row < board.Height; row++)
        {
            for (var col = 0; col < board.Width; col++)
            {
                if (board.IsPlayable(row, col))
                {
                    playable.Add((row, col));
                }
            }
        }

        var shuffled = playable.ToArray();
        Random.Shared.Shuffle(shuffled);
        groupCount = Math.Clamp(groupCount, 1, shuffled.Length);

        var targets = BuildSizeTargets(shuffled.Length, groupCount, sizing);
        return targets is null
            ? GrowUneven(shuffled, groupCount)
            : GrowToTargetSizes(shuffled, targets);
    }

    /// <summary>
    /// Computes the exact piece sizes to aim for, or null when sizes are left unconstrained.
    /// </summary>
    internal static List<int>? BuildSizeTargets(int cellCount, int groupCount, string sizing)
    {
        switch (RandomPieceSizingModes.Normalize(sizing))
        {
            case RandomPieceSizingModes.Even:
            {
                var size = cellCount / groupCount;
                var targets = Enumerable.Repeat(size, groupCount).ToList();
                var leftover = cellCount - (size * groupCount);
                if (leftover > 0)
                {
                    // The board does not divide evenly; the remainder becomes one smaller piece.
                    targets.Add(leftover);
                }

                return targets;
            }
            case RandomPieceSizingModes.Balanced:
            {
                var small = cellCount / groupCount;
                var largerCount = cellCount % groupCount;
                var targets = new List<int>(groupCount);
                for (var i = 0; i < groupCount; i++)
                {
                    targets.Add(i < largerCount ? small + 1 : small);
                }

                return targets.Where(target => target > 0).ToList();
            }
            default:
                return null;
        }
    }

    private static List<List<(int Row, int Column)>> GrowUneven(
        (int Row, int Column)[] playable,
        int groupCount)
    {
        var groups = playable.Take(groupCount).Select(cell => new List<(int Row, int Column)> { cell }).ToList();
        var assigned = new HashSet<(int Row, int Column)>(groups.SelectMany(group => group));
        var remaining = playable.Skip(groupCount).ToHashSet();
        var misses = 0;

        while (remaining.Count > 0 && misses < groups.Count)
        {
            var group = groups[Random.Shared.Next(groups.Count)];
            var candidates = Frontier(group, assigned, remaining);
            if (candidates.Count == 0)
            {
                misses++;
                continue;
            }

            misses = 0;
            var picked = candidates[Random.Shared.Next(candidates.Count)];
            group.Add(picked);
            assigned.Add(picked);
            remaining.Remove(picked);
        }

        return groups;
    }

    private static List<List<(int Row, int Column)>> GrowToTargetSizes(
        (int Row, int Column)[] playable,
        List<int> targets)
    {
        var groups = new List<List<(int Row, int Column)>>(targets.Count);
        var assigned = new HashSet<(int Row, int Column)>();
        var remaining = playable.ToHashSet();

        for (var index = 0; index < targets.Count; index++)
        {
            var seed = playable[index];
            groups.Add(new List<(int Row, int Column)> { seed });
            assigned.Add(seed);
            remaining.Remove(seed);
        }

        while (remaining.Count > 0)
        {
            var growable = new List<int>();
            var largestDeficit = 0;
            for (var index = 0; index < groups.Count; index++)
            {
                var deficit = targets[index] - groups[index].Count;
                if (deficit <= 0 || Frontier(groups[index], assigned, remaining).Count == 0)
                {
                    continue;
                }

                if (deficit > largestDeficit)
                {
                    largestDeficit = deficit;
                    growable.Clear();
                }

                if (deficit == largestDeficit)
                {
                    growable.Add(index);
                }
            }

            if (growable.Count == 0)
            {
                break;
            }

            // Filling the most under-sized piece first keeps small pieces from being walled off.
            var groupIndex = growable[Random.Shared.Next(growable.Count)];
            var candidates = Frontier(groups[groupIndex], assigned, remaining);
            var picked = candidates[Random.Shared.Next(candidates.Count)];
            groups[groupIndex].Add(picked);
            assigned.Add(picked);
            remaining.Remove(picked);
        }

        // Cells walled off from their targets go to the smallest adjacent piece.
        while (remaining.Count > 0)
        {
            var progressed = false;
            foreach (var cell in remaining.ToList())
            {
                var best = -1;
                for (var index = 0; index < groups.Count; index++)
                {
                    var touches = groups[index].Any(member => Neighbors(member.Row, member.Column).Contains(cell));
                    if (!touches)
                    {
                        continue;
                    }

                    if (best < 0 || groups[index].Count < groups[best].Count)
                    {
                        best = index;
                    }
                }

                if (best < 0)
                {
                    continue;
                }

                groups[best].Add(cell);
                assigned.Add(cell);
                remaining.Remove(cell);
                progressed = true;
            }

            if (!progressed)
            {
                break;
            }
        }

        return groups;
    }

    private static List<(int Row, int Column)> Frontier(
        List<(int Row, int Column)> group,
        HashSet<(int Row, int Column)> assigned,
        HashSet<(int Row, int Column)> remaining)
    {
        var candidates = new List<(int Row, int Column)>();
        foreach (var cell in group)
        {
            foreach (var neighbor in Neighbors(cell.Row, cell.Column))
            {
                if (!assigned.Contains(neighbor) && remaining.Contains(neighbor))
                {
                    candidates.Add(neighbor);
                }
            }
        }

        return candidates;
    }

    private static IEnumerable<(int Row, int Column)> Neighbors(int row, int col)
    {
        yield return (row - 1, col);
        yield return (row + 1, col);
        yield return (row, col - 1);
        yield return (row, col + 1);
    }
}
