using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using PuzzlerGui.Models;
using PuzzlerGui.Services;

namespace PuzzlerGui.ViewModels;

public partial class MainWindowViewModel
{
    public const int PlayTabIndex = 2;

    private readonly ObservableCollection<PlayTrayItem> _playTray = new();
    private readonly ObservableCollection<PlayPlacement> _playPlacements = new();
    private readonly Stack<PlaySnapshot> _playUndo = new();
    private readonly Stack<PlaySnapshot> _playRedo = new();
    private readonly List<PlayPlacement> _targetPlacements = new();
    private readonly Dictionary<string, (int Rotation, bool Flipped)> _pendingOrientations = new();
    private DispatcherTimer _playTimer = null!;
    private DateTimeOffset _playStarted;
    private int _playHintCount;
    private bool _playSessionReady;
    private PlayPlacement? _selectedPlayPlacement;
    private GridData? _playBoardSurface;
    private GridData? _playHintSurface;
    private GridData? _playPreviewSurface;
    private PlayPlacement? _hintTarget;

    public ObservableCollection<PlayTrayItem> PlayTray => _playTray;

    public ObservableCollection<PlayPlacement> PlayPlacements => _playPlacements;

    /// <summary>True while the Play tab is active and a session has been prepared.</summary>
    public bool IsPlayMode => _playSessionReady && SelectedTabIndex == PlayTabIndex;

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

    public string PlayElapsedText => string.Format(
        Loc["stat.elapsedSeconds"],
        _playSessionReady ? (DateTimeOffset.Now - _playStarted).TotalSeconds : 0d);

    public string PlayHintText => string.Format(Loc["play.hintCount"], _playHintCount);

    public string PlayRemainingText =>
        string.Format(Loc["play.remaining"], _playTray.Sum(item => item.Remaining));

    public bool CanUndoPlay => IsPlayMode && _playUndo.Count > 0;

    public bool CanRedoPlay => IsPlayMode && _playRedo.Count > 0;

    private void InitializePlay()
    {
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _playTimer.Tick += (_, _) =>
        {
            OnPropertyChanged(nameof(PlayElapsedText));
        };
    }

    /// <summary>Switching to the Play tab prepares a fresh session when needed.</summary>
    private void OnTabIndexChanged(int value)
    {
        if (value == PlayTabIndex)
        {
            _ = ActivatePlayAsync();
        }
        else
        {
            _playTimer.Stop();
            RefreshPieceList();
        }

        NotifyPlayModeChanged();
    }

    private async Task ActivatePlayAsync()
    {
        if (_playSessionReady)
        {
            _playTimer.Start();
            RefreshPieceList();
            NotifyPlayModeChanged();
            return;
        }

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

        _playSessionReady = true;
        ResetPlayState();
        _playStarted = DateTimeOffset.Now;
        _playTimer.Start();
        NotifyPlayModeChanged();
        StatusText = Loc["play.started"];
    }

    /// <summary>Drops the cached session, e.g. after the document was replaced.</summary>
    private void InvalidatePlaySession()
    {
        _playTimer.Stop();
        _playSessionReady = false;
        ClearPlayState();
        NotifyPlayModeChanged();

        if (SelectedTabIndex == PlayTabIndex)
        {
            _ = ActivatePlayAsync();
        }
    }

    private void NotifyPlayModeChanged()
    {
        OnPropertyChanged(nameof(IsPlayMode));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(CanUndoPlay));
        OnPropertyChanged(nameof(CanRedoPlay));
        ShowHintCommand.NotifyCanExecuteChanged();
        RotateSelectedPlayCommand.NotifyCanExecuteChanged();
        FlipSelectedPlayCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsPlayMode))]
    private async Task ShowHint()
    {
        if (_targetPlacements.Count == 0)
        {
            return;
        }

        // A hint that still fits is never destructive: show it before looking
        // for pieces that would have to go back to the tray.
        if (ShowFreeGhostHint())
        {
            return;
        }

        // Nothing fits any more: find the smallest set of wrong pieces to send
        // back to the tray so the kept pieces can still be completed.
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

    /// <summary>
    /// Shows the first target placement that still fits on the board and has a
    /// copy left in the list. Returns false when no target can be placed.
    /// </summary>
    private bool ShowFreeGhostHint()
    {
        var occupied = new HashSet<(int Row, int Column)>();
        foreach (var placement in _playPlacements)
        {
            foreach (var cell in placement.Cells)
            {
                occupied.Add((cell.Row, cell.Column));
            }
        }

        foreach (var target in _targetPlacements)
        {
            if (_playPlacements.Any(placed =>
                    placed.PieceTypeId == target.PieceTypeId && placed.Matches(target.Cells)))
            {
                continue;
            }

            var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == target.PieceTypeId);
            if (trayItem is null || trayItem.Remaining <= 0)
            {
                continue;
            }

            if (!target.Cells.All(cell => !occupied.Contains((cell.Row, cell.Column))))
            {
                continue;
            }

            ShowGhostHint(target);
            return true;
        }

        return false;
    }

    private void ShowGhostHint()
    {
        var missing = _targetPlacements.FirstOrDefault(target =>
            !_playPlacements.Any(placed =>
                placed.PieceTypeId == target.PieceTypeId && placed.Matches(target.Cells)) &&
            (_playTray.FirstOrDefault(item => item.PieceTypeId == target.PieceTypeId)?.Remaining ?? 0) > 0);
        if (missing is null)
        {
            PlayHintSurface = null;
            return;
        }

        ShowGhostHint(missing);
    }

    private void ShowGhostHint(PlayPlacement target)
    {
        _hintTarget = target;
        PlayHintSurface = BuildBoardSurface(new[] { target });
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
        var initial = await CheckFeasibleAsync(placements, cancellationToken).ConfigureAwait(true);
        if (initial == PuzzlerRunner.Feasibility.Solvable)
        {
            return RemovalPlan.NotNeeded;
        }

        if (initial == PuzzlerRunner.Feasibility.Unavailable)
        {
            // The check could not answer; never delete pieces on a guess.
            return RemovalPlan.TimedOut;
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
                var feasibility = await CheckFeasibleAsync(kept, cancellationToken).ConfigureAwait(true);
                if (feasibility == PuzzlerRunner.Feasibility.Solvable)
                {
                    var removeIds = removed.Select(index => placements[index].Id).ToList();
                    return RemovalPlan.Found(removeIds);
                }

                if (feasibility == PuzzlerRunner.Feasibility.Unavailable)
                {
                    return RemovalPlan.TimedOut;
                }
            }
        }

        return RemovalPlan.TimedOut;
    }

    private async Task<PuzzlerRunner.Feasibility> CheckFeasibleAsync(
        IReadOnlyList<PlayPlacement> kept,
        CancellationToken cancellationToken) =>
        await _runner.CheckFeasibilityAsync(_document, kept, cancellationToken).ConfigureAwait(true);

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

        // Never move a piece that is already on the board: applying a hint only
        // adds the next copy, and keeps the ghost when that is not possible.
        if (trayItem is null ||
            trayItem.Remaining <= 0 ||
            PlaceFromTray(target.PieceTypeId, anchorRow, anchorCol, rotation, target.Flipped) is null)
        {
            return;
        }

        ClearHint();
    }

    /// <summary>Undoes one play move; the shared Undo command routes here on the Play tab.</summary>
    internal void UndoPlayMove()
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

    /// <summary>Redoes one play move; the shared Redo command routes here on the Play tab.</summary>
    internal void RedoPlayMove()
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

    [RelayCommand(CanExecute = nameof(CanRotatePlayPiece))]
    private void RotateSelectedPlay()
    {
        if (_selectedPlayPlacement is { } placed)
        {
            RotatePlacedPiece(placed);
            return;
        }

        if (SelectedPiece is not { } piece || !CanRotatePiece(piece))
        {
            return;
        }

        var (rotation, flipped) = GetPendingOrientation(piece.Id);
        _pendingOrientations[piece.Id] = ((rotation + 1) % 4, flipped);
        piece.PlaySurface = BuildOrientedSurface(piece);
        ClearPlayPreview();
        StatusText = Loc["play.rotated"];
    }

    [RelayCommand(CanExecute = nameof(CanFlipPlayPiece))]
    private void FlipSelectedPlay()
    {
        if (_selectedPlayPlacement is { } placed)
        {
            FlipPlacedPiece(placed);
            return;
        }

        if (SelectedPiece is not { } piece || !CanFlipPiece(piece))
        {
            return;
        }

        var (rotation, flipped) = GetPendingOrientation(piece.Id);
        _pendingOrientations[piece.Id] = (rotation, !flipped);
        piece.PlaySurface = BuildOrientedSurface(piece);
        ClearPlayPreview();
        StatusText = Loc["play.flipped"];
    }

    private void RotatePlacedPiece(PlayPlacement placed)
    {
        var source = FindPiece(placed.PieceTypeId);
        if (source is null || !CanRotatePiece(source))
        {
            return;
        }

        var nextRotation = (placed.RotationDegrees / 90 + 1) % 4;
        var cells = BuildOrientedCells(
            source.Shape,
            placed.Cells.Min(cell => cell.Row),
            placed.Cells.Min(cell => cell.Column),
            nextRotation,
            placed.Flipped);
        if (!CellsValid(cells) || Overlaps(cells, placed.Id))
        {
            return;
        }

        PushPlaySnapshot();
        ReplacePlacementCells(placed, cells, nextRotation * 90, placed.Flipped);
    }

    private void FlipPlacedPiece(PlayPlacement placed)
    {
        var source = FindPiece(placed.PieceTypeId);
        if (source is null || !CanFlipPiece(source))
        {
            return;
        }

        var cells = BuildOrientedCells(
            source.Shape,
            placed.Cells.Min(cell => cell.Row),
            placed.Cells.Min(cell => cell.Column),
            placed.RotationDegrees / 90,
            !placed.Flipped);
        if (!CellsValid(cells) || Overlaps(cells, placed.Id))
        {
            return;
        }

        PushPlaySnapshot();
        ReplacePlacementCells(placed, cells, placed.RotationDegrees, !placed.Flipped);
    }

    private void ReplacePlacementCells(
        PlayPlacement placed,
        IReadOnlyList<PlayCell> cells,
        int rotationDegrees,
        bool flipped)
    {
        placed.Cells.Clear();
        foreach (var cell in cells)
        {
            placed.Cells.Add(cell);
        }

        placed.RotationDegrees = rotationDegrees;
        placed.Flipped = flipped;
        ClearHint();
        RefreshPlaySurfaces();
        CheckWin();
    }

    private bool CanRotatePlayPiece =>
        IsPlayMode &&
        (_selectedPlayPlacement is { } placed
            ? FindPiece(placed.PieceTypeId) is { } placedPiece && CanRotatePiece(placedPiece)
            : SelectedPiece is { } piece && CanRotatePiece(piece));

    private bool CanFlipPlayPiece =>
        IsPlayMode &&
        (_selectedPlayPlacement is { } placed
            ? FindPiece(placed.PieceTypeId) is { } placedPiece && CanFlipPiece(placedPiece)
            : SelectedPiece is { } piece && CanFlipPiece(piece));

    private bool CanRotatePiece(PieceModel piece) =>
        piece.CanRotate == TriState.Allow ||
        (piece.CanRotate == TriState.Inherit && _document.CanRotate);

    private bool CanFlipPiece(PieceModel piece) =>
        piece.CanFlip == TriState.Allow ||
        (piece.CanFlip == TriState.Inherit && _document.CanFlip);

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

            // Shapes that are identical, rotated (when allowed) or mirrored (when allowed)
            // share one piece type with a count instead of one type per shape.
            var classes = new List<(ShapeModel Shape, int Count)>();
            var byKey = new Dictionary<string, int>();
            foreach (var group in groups)
            {
                var shape = ShapeModel.FromCells(group);
                var key = CanonicalShapeKey(shape, _document.CanRotate, _document.CanFlip);
                if (byKey.TryGetValue(key, out var index))
                {
                    classes[index] = (classes[index].Shape, classes[index].Count + 1);
                }
                else
                {
                    byKey[key] = classes.Count;
                    classes.Add((shape, 1));
                }
            }

            for (var index = 0; index < classes.Count; index++)
            {
                var piece = new PieceModel($"piece{index + 1}", classes[index].Shape, classes[index].Count);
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
        InvalidatePlaySession();
        StatusText = Loc["play.randomGenerated"];
    }

    /// <summary>
    /// Canonical key of a shape under the allowed symmetries; identical keys mean one piece type.
    /// </summary>
    internal static string CanonicalShapeKey(ShapeModel shape, bool allowRotate, bool allowFlip)
    {
        string? best = null;
        var flipTurns = allowFlip ? 2 : 1;
        var rotations = allowRotate ? 4 : 1;
        for (var flip = 0; flip < flipTurns; flip++)
        {
            for (var rotation = 0; rotation < rotations; rotation++)
            {
                var key = NormalizedShapeKey(shape, rotation, flip == 1);
                if (best is null || string.CompareOrdinal(key, best) < 0)
                {
                    best = key;
                }
            }
        }

        return best ?? string.Empty;
    }

    private static string NormalizedShapeKey(ShapeModel shape, int rotation, bool flipped)
    {
        var cells = BuildOrientedCells(shape, 0, 0, rotation, flipped);
        return string.Join(
            ";",
            cells
                .OrderBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .Select(cell => $"{cell.Row},{cell.Column}"));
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

        if (!AllowsPlacement(pieceTypeId, rotation, flipped))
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

        if (!AllowsPlacement(existing.PieceTypeId, rotation, flipped))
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
        if (source is null || !AllowsPlacement(pieceTypeId, rotation, flipped))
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
        _pendingOrientations.Clear();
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
        _pendingOrientations.Clear();
        RefreshPieceList();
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
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        CheckWin();
    }

    private void RefreshPlaySurfaces()
    {
        PlayBoardSurface = BuildBoardSurface(_playPlacements);
        RefreshPieceList();
        OnPropertyChanged(nameof(PlayRemainingText));
    }

    /// <summary>Keeps list summaries and thumbnails in sync with the play session.</summary>
    private void RefreshPieceList()
    {
        foreach (var piece in _document.Pieces)
        {
            if (!IsPlayMode)
            {
                piece.PlayRemaining = null;
                piece.PlaySurface = null;
                continue;
            }

            var trayItem = _playTray.FirstOrDefault(item => item.PieceTypeId == piece.Id);
            piece.PlayRemaining = trayItem?.Remaining ?? 0;
            piece.PlaySurface = BuildOrientedSurface(piece);
        }
    }

    internal (int Rotation, bool Flipped) GetPendingOrientation(string pieceTypeId) =>
        _pendingOrientations.TryGetValue(pieceTypeId, out var value) ? value : (0, false);

    internal bool AllowsPlacement(string pieceTypeId, int rotation, bool flipped)
    {
        var piece = FindPiece(pieceTypeId);
        if (piece is null)
        {
            return false;
        }

        return (rotation == 0 || CanRotatePiece(piece)) && (!flipped || CanFlipPiece(piece));
    }

    private GridData BuildOrientedSurface(PieceModel piece)
    {
        var (rotation, flipped) = GetPendingOrientation(piece.Id);
        if (rotation == 0 && !flipped)
        {
            return piece.Shape.BuildSurface(Palette.All, piece.ColorIndex, 0);
        }

        var cells = BuildOrientedCells(piece.Shape, 0, 0, rotation, flipped);
        var oriented = ShapeModel.FromCells(cells.Select(cell => (cell.Row, cell.Column)).ToList());
        return oriented.BuildSurface(Palette.All, piece.ColorIndex, 0);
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
            // The bounding box swaps each quarter turn, so take the height of the
            // current coordinates instead of the source shape.
            var height = coords.Max(cell => cell.Row) + 1;
            coords = coords.Select(cell => (cell.Column, height - 1 - cell.Row)).ToList();
        }

        var minRow = coords.Min(cell => cell.Row);
        var minCol = coords.Min(cell => cell.Column);
        return coords
            .Select(cell => new PlayCell(anchorRow + cell.Row - minRow, anchorCol + cell.Column - minCol))
            .ToList();
    }

    private GridData BuildBoardSurface(IEnumerable<PlayPlacement> placements)
    {
        // Always size to the puzzle board so the play board matches the real shape.
        var width = Math.Max(_document.Board.Width, 1);
        var height = Math.Max(_document.Board.Height, 1);
        var cells = new int[width * height];
        var labels = new string[width * height];

        // Zero marks a playable but empty cell, negative marks blocked; the overlay
        // draws both itself so the editor board underneath is not needed.
        var board = _document.Board;
        for (var row = 0; row < height; row++)
        {
            for (var col = 0; col < width; col++)
            {
                var playable = row < board.Height && col < board.Width && board.IsPlayable(row, col);
                cells[row * width + col] = playable ? 0 : -1;
            }
        }

        foreach (var placement in placements)
        {
            foreach (var cell in placement.Cells)
            {
                if (cell.Row < 0 || cell.Row >= height || cell.Column < 0 || cell.Column >= width)
                {
                    continue;
                }

                var index = cell.Row * width + cell.Column;
                cells[index] = placement.ColorIndex;
                labels[index] = placement.ColorIndex.ToString();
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
                var evenSize = cellCount / groupCount;
                var evenTargets = Enumerable.Repeat(evenSize, groupCount).ToList();
                var leftover = cellCount - (evenSize * groupCount);
                if (leftover > 0)
                {
                    // The board does not divide evenly; the remainder becomes one smaller piece.
                    evenTargets.Add(leftover);
                }

                return evenTargets;
            case RandomPieceSizingModes.Balanced:
                var small = cellCount / groupCount;
                var largerCount = cellCount % groupCount;
                var balancedTargets = new List<int>(groupCount);
                for (var i = 0; i < groupCount; i++)
                {
                    balancedTargets.Add(i < largerCount ? small + 1 : small);
                }

                return balancedTargets.Where(target => target > 0).ToList();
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

        while (remaining.Count > 0)
        {
            var growable = new List<(List<(int Row, int Column)> Group, List<(int Row, int Column)> Candidates)>();
            foreach (var group in groups)
            {
                var candidates = Frontier(group, assigned, remaining);
                if (candidates.Count > 0)
                {
                    growable.Add((group, candidates));
                }
            }

            if (growable.Count == 0)
            {
                // Only possible when the playable area is disconnected.
                break;
            }

            var chosen = growable[Random.Shared.Next(growable.Count)];
            var picked = chosen.Candidates[Random.Shared.Next(chosen.Candidates.Count)];
            chosen.Group.Add(picked);
            assigned.Add(picked);
            remaining.Remove(picked);
        }

        return groups;
    }

    private const int SizingAttempts = 8;
    private const int SizingRepairPasses = 200;
    private const int SizingChainDepth = 4;

    /// <summary>
    /// Builds a connected partition whose piece sizes match <paramref name="targets"/> whenever
    /// reachable, retrying with fresh starting territories and repairing sizes through boundary moves.
    /// </summary>
    private static List<List<(int Row, int Column)>> GrowToTargetSizes(
        (int Row, int Column)[] playable,
        List<int> targets)
    {
        List<List<(int Row, int Column)>>? best = null;
        var bestDeviation = int.MaxValue;

        for (var attempt = 0; attempt < SizingAttempts; attempt++)
        {
            var groups = BuildTerritories(playable, targets.Count);
            RepairSizes(groups, targets);
            var deviation = MeasureDeviation(groups, targets);
            if (deviation == 0)
            {
                return groups;
            }

            if (deviation < bestDeviation)
            {
                bestDeviation = deviation;
                best = groups;
            }
        }

        return best ?? BuildTerritories(playable, targets.Count);
    }

    /// <summary>Assigns every cell to the neighbouring territory that is currently smallest.</summary>
    private static List<List<(int Row, int Column)>> BuildTerritories(
        (int Row, int Column)[] playable,
        int count)
    {
        var domain = playable.ToHashSet();
        var groups = new List<List<(int Row, int Column)>>(count);
        var frontier = new List<HashSet<(int Row, int Column)>>(count);
        var unassigned = new HashSet<(int Row, int Column)>(domain);

        for (var index = 0; index < count; index++)
        {
            var seed = playable[index];
            groups.Add(new List<(int Row, int Column)> { seed });
            frontier.Add(new HashSet<(int Row, int Column)>());
            unassigned.Remove(seed);
            foreach (var neighbor in Neighbors(seed.Row, seed.Column))
            {
                if (domain.Contains(neighbor) && unassigned.Contains(neighbor))
                {
                    frontier[index].Add(neighbor);
                }
            }
        }

        while (unassigned.Count > 0)
        {
            var chosen = -1;
            var smallest = int.MaxValue;
            var start = Random.Shared.Next(count);
            for (var step = 0; step < count; step++)
            {
                var index = (start + step) % count;
                if (!frontier[index].Any(unassigned.Contains))
                {
                    continue;
                }

                if (groups[index].Count < smallest)
                {
                    smallest = groups[index].Count;
                    chosen = index;
                }
            }

            if (chosen < 0)
            {
                break;
            }

            var options = frontier[chosen].Where(unassigned.Contains).ToList();
            var picked = options[Random.Shared.Next(options.Count)];
            groups[chosen].Add(picked);
            unassigned.Remove(picked);
            frontier[chosen].Remove(picked);
            foreach (var neighbor in Neighbors(picked.Row, picked.Column))
            {
                if (unassigned.Contains(neighbor))
                {
                    frontier[chosen].Add(neighbor);
                }
            }
        }

        // Only a disconnected playable area can leave cells behind; give them to a neighbour.
        foreach (var cell in unassigned)
        {
            var attached = -1;
            for (var index = 0; index < groups.Count; index++)
            {
                if (groups[index].Any(member => Neighbors(member.Row, member.Column).Contains(cell)) &&
                    (attached < 0 || groups[index].Count < groups[attached].Count))
                {
                    attached = index;
                }
            }

            if (attached >= 0)
            {
                groups[attached].Add(cell);
            }
            else
            {
                groups.Add(new List<(int Row, int Column)> { cell });
            }
        }

        return groups;
    }

    private static void RepairSizes(List<List<(int Row, int Column)>> groups, List<int> targets)
    {
        if (groups.Count != targets.Count)
        {
            return;
        }

        var sets = groups.Select(group => group.ToHashSet()).ToList();
        for (var pass = 0; pass < SizingRepairPasses; pass++)
        {
            var over = Enumerable.Range(0, groups.Count)
                .Where(index => sets[index].Count > targets[index])
                .OrderBy(_ => Random.Shared.Next())
                .ToList();
            var under = Enumerable.Range(0, groups.Count)
                .Where(index => sets[index].Count < targets[index])
                .OrderBy(_ => Random.Shared.Next())
                .ToList();
            if (over.Count == 0 || under.Count == 0)
            {
                return;
            }

            var adjacency = BuildGroupAdjacency(sets);
            var moved = false;
            foreach (var from in over)
            {
                foreach (var to in under)
                {
                    if (sets[to].Count >= targets[to])
                    {
                        continue;
                    }

                    if (TryChainMove(groups, sets, adjacency, from, to))
                    {
                        moved = true;
                        break;
                    }
                }

                if (moved)
                {
                    break;
                }
            }

            if (!moved)
            {
                return;
            }
        }
    }

    private static Dictionary<int, HashSet<int>> BuildGroupAdjacency(List<HashSet<(int Row, int Column)>> sets)
    {
        var owners = new Dictionary<(int Row, int Column), int>();
        for (var index = 0; index < sets.Count; index++)
        {
            foreach (var cell in sets[index])
            {
                owners[cell] = index;
            }
        }

        var adjacency = new Dictionary<int, HashSet<int>>();
        for (var index = 0; index < sets.Count; index++)
        {
            var links = new HashSet<int>();
            foreach (var cell in sets[index])
            {
                foreach (var neighbor in Neighbors(cell.Row, cell.Column))
                {
                    if (owners.TryGetValue(neighbor, out var owner) && owner != index)
                    {
                        links.Add(owner);
                    }
                }
            }

            adjacency[index] = links;
        }

        return adjacency;
    }

    /// <summary>
    /// Moves one boundary cell from a too-large piece to a too-small one, hopping through
    /// neighbouring pieces when they are not adjacent.
    /// </summary>
    private static bool TryChainMove(
        List<List<(int Row, int Column)>> groups,
        List<HashSet<(int Row, int Column)>> sets,
        Dictionary<int, HashSet<int>> adjacency,
        int from,
        int to)
    {
        var previous = new Dictionary<int, int> { [from] = -1 };
        var queue = new Queue<(int Group, int Depth)>();
        queue.Enqueue((from, 0));
        var reached = false;
        while (queue.Count > 0)
        {
            var (group, depth) = queue.Dequeue();
            if (group == to)
            {
                reached = true;
                break;
            }

            if (depth >= SizingChainDepth)
            {
                continue;
            }

            foreach (var next in adjacency[group])
            {
                if (previous.ContainsKey(next))
                {
                    continue;
                }

                previous[next] = group;
                queue.Enqueue((next, depth + 1));
            }
        }

        if (!reached)
        {
            return false;
        }

        var path = new List<int>();
        for (var current = to; current >= 0; current = previous[current])
        {
            path.Add(current);
        }

        path.Reverse();

        var applied = new List<(int From, int To, (int Row, int Column) Cell)>();
        for (var step = 0; step + 1 < path.Count; step++)
        {
            var source = path[step];
            var destination = path[step + 1];
            var candidates = groups[source]
                .Where(cell => Neighbors(cell.Row, cell.Column).Any(sets[destination].Contains))
                .OrderBy(_ => Random.Shared.Next())
                .ToList();

            var moved = false;
            foreach (var cell in candidates)
            {
                if (!CanRemove(sets[source], cell))
                {
                    continue;
                }

                groups[source].Remove(cell);
                sets[source].Remove(cell);
                groups[destination].Add(cell);
                sets[destination].Add(cell);
                applied.Add((source, destination, cell));
                moved = true;
                break;
            }

            if (!moved)
            {
                for (var undo = applied.Count - 1; undo >= 0; undo--)
                {
                    var (stepFrom, stepTo, stepCell) = applied[undo];
                    groups[stepTo].Remove(stepCell);
                    sets[stepTo].Remove(stepCell);
                    groups[stepFrom].Add(stepCell);
                    sets[stepFrom].Add(stepCell);
                }

                return false;
            }
        }

        return true;
    }

    /// <summary>True when removing the cell keeps the remaining cells connected.</summary>
    private static bool CanRemove(HashSet<(int Row, int Column)> set, (int Row, int Column) cell)
    {
        if (set.Count <= 1)
        {
            return false;
        }

        var start = set.First(candidate => candidate != cell);
        var seen = new HashSet<(int Row, int Column)> { start };
        var stack = new Stack<(int Row, int Column)>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var neighbor in Neighbors(current.Row, current.Column))
            {
                if (neighbor != cell && set.Contains(neighbor) && seen.Add(neighbor))
                {
                    stack.Push(neighbor);
                }
            }
        }

        return seen.Count == set.Count - 1;
    }

    private static int MeasureDeviation(List<List<(int Row, int Column)>> groups, List<int> targets)
    {
        if (groups.Count != targets.Count)
        {
            return int.MaxValue;
        }

        var sizes = groups.Select(group => group.Count).OrderBy(size => size).ToList();
        var wanted = targets.OrderBy(size => size).ToList();
        var deviation = 0;
        for (var index = 0; index < sizes.Count; index++)
        {
            deviation += Math.Abs(sizes[index] - wanted[index]);
        }

        return deviation;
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
