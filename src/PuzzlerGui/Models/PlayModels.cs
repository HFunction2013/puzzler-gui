using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PuzzlerGui.Services;

namespace PuzzlerGui.Models;

public sealed record PlayCell(int Row, int Column);

/// <summary>A piece currently placed on the play board.</summary>
public sealed partial class PlayPlacement : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _pieceTypeId = string.Empty;

    [ObservableProperty]
    private string _pieceName = string.Empty;

    [ObservableProperty]
    private int _colorIndex = 1;

    [ObservableProperty]
    private int _rotationDegrees;

    [ObservableProperty]
    private bool _flipped;

    public PlayPlacement()
    {
    }

    public PlayPlacement(
        string id,
        string pieceTypeId,
        string pieceName,
        int colorIndex,
        int rotationDegrees,
        bool flipped,
        IReadOnlyList<PlayCell> cells)
    {
        _id = id;
        _pieceTypeId = pieceTypeId;
        _pieceName = pieceName;
        _colorIndex = colorIndex;
        _rotationDegrees = rotationDegrees;
        _flipped = flipped;
        Cells = cells.ToList();
    }

    public List<PlayCell> Cells { get; } = null!;

    public GridData Surface => BuildSurface();

    public bool Matches(IReadOnlyList<PlayCell> cells) =>
        Cells.Count == cells.Count && Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)
            .SequenceEqual(cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column));

    private GridData BuildSurface()
    {
        if (Cells.Count == 0)
        {
            return new GridData(1, 1, new[] { 0 }, new[] { string.Empty }, Palette.All);
        }

        var minRow = Cells.Min(cell => cell.Row);
        var maxRow = Cells.Max(cell => cell.Row);
        var minCol = Cells.Min(cell => cell.Column);
        var maxCol = Cells.Max(cell => cell.Column);
        var width = maxCol - minCol + 1;
        var height = maxRow - minRow + 1;
        var cells = new int[width * height];
        var labels = new string[width * height];
        foreach (var cell in Cells)
        {
            cells[(cell.Row - minRow) * width + (cell.Column - minCol)] = ColorIndex;
            labels[(cell.Row - minRow) * width + (cell.Column - minCol)] = ColorIndex.ToString();
        }

        return new GridData(width, height, cells, labels, Palette.All);
    }
}

/// <summary>One remaining copy of a piece type in the play tray.</summary>
public sealed partial class PlayTrayItem : ObservableObject
{
    [ObservableProperty]
    private string _pieceTypeId = string.Empty;

    [ObservableProperty]
    private string _pieceName = string.Empty;

    [ObservableProperty]
    private int _colorIndex = 1;

    [ObservableProperty]
    private int _remaining;

    public PlayTrayItem()
    {
    }

    public PlayTrayItem(string pieceTypeId, string pieceName, int colorIndex, int remaining, ShapeModel shape)
    {
        _pieceTypeId = pieceTypeId;
        _pieceName = pieceName;
        _colorIndex = colorIndex;
        _remaining = remaining;
        Shape = shape;
    }

    public ShapeModel Shape { get; } = null!;

    public GridData Surface => Shape.BuildSurface(Palette.All, ColorIndex, 0);
}

internal sealed record PlaySnapshot(
    List<PlayPlacement> Placements,
    Dictionary<string, int> RemainingByPiece);
