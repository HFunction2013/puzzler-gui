using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PuzzlerGui.Services;

namespace PuzzlerGui.Models;

/// <summary>One piece type, including the per-piece option overrides.</summary>
public sealed partial class PieceModel : ObservableObject
{
    [ObservableProperty]
    private string _id = "piece";

    [ObservableProperty]
    private int _count = 1;

    [ObservableProperty]
    private TriState _canRotate = TriState.Inherit;

    [ObservableProperty]
    private TriState _canFlip = TriState.Inherit;

    [ObservableProperty]
    private int _colorIndex = 1;

    /// <summary>Copies left in the play session, or null outside play.</summary>
    [ObservableProperty]
    private int? _playRemaining;

    /// <summary>Shape preview with the play orientation, or null to show the raw shape.</summary>
    [ObservableProperty]
    private GridData? _playSurface;

    private ShapeModel _shape;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    public PieceModel(string id, ShapeModel shape, int count = 1)
    {
        _id = id;
        _shape = shape;
        _count = count;
        _shape.Changed += OnShapeChanged;
        _loc.PropertyChanged += OnLocalizationChanged;
    }

    public ShapeModel Shape
    {
        get => _shape;
        set
        {
            if (ReferenceEquals(_shape, value))
            {
                return;
            }

            _shape.Changed -= OnShapeChanged;
            _shape = value;
            _shape.Changed += OnShapeChanged;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Surface));
            OnPropertyChanged(nameof(Area));
        }
    }

    public int Area => _shape.Area;

    public GridData Surface => _playSurface ?? _shape.BuildSurface(Palette.All, ColorIndex, 0);

    public Avalonia.Media.IBrush Brush => new Avalonia.Media.SolidColorBrush(Palette.ColorFor(ColorIndex));

    public string CellSummary => PlayRemaining is int remaining
        ? string.Format(_loc["piece.summaryPlay"], Area, Count, remaining)
        : string.Format(_loc["piece.summary"], Area, Count);

    public PieceModel Clone() =>
        new(Id, Shape.Clone(), Count) { CanRotate = CanRotate, CanFlip = CanFlip };

    partial void OnColorIndexChanged(int value)
    {
        OnPropertyChanged(nameof(Surface));
        OnPropertyChanged(nameof(Brush));
    }

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CellSummary));

    /// <summary>Re-raises localized summaries after a language switch.</summary>
    public void RefreshLocalized() => OnPropertyChanged(nameof(CellSummary));

    partial void OnPlayRemainingChanged(int? value) =>
        OnPropertyChanged(nameof(CellSummary));

    partial void OnPlaySurfaceChanged(GridData? value) =>
        OnPropertyChanged(nameof(Surface));

    private void OnShapeChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Surface));
        OnPropertyChanged(nameof(Area));
        OnPropertyChanged(nameof(CellSummary));
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(CellSummary));
}
