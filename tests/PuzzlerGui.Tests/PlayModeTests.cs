using PuzzlerGui.Models;
using PuzzlerGui.Services;
using PuzzlerGui.ViewModels;

namespace PuzzlerGui.Tests;

public sealed class PlayModeTests : IDisposable
{
    private readonly string _configHome;

    public PlayModeTests()
    {
        _configHome = Path.Combine(Path.GetTempPath(), $"puzzler-gui-play-test-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _configHome);
    }

    [Fact]
    public void GenerateRandomPuzzle_CreatesConnectedGroups_CoveringBoard()
    {
        var viewModel = new MainWindowViewModel(new AppSettings());

        viewModel.GenerateRandomPuzzleCommand.Execute(null);

        // Symmetric shapes collapse into one type, so only the copy total is fixed.
        Assert.Equal(8, viewModel.Document.Pieces.Sum(piece => piece.Count));
        Assert.Equal(16, viewModel.Document.TotalPieceCells);
        Assert.All(viewModel.Document.Pieces, piece => Assert.True(piece.Shape.IsConnected()));
    }

    [Fact]
    public void RandomPuzzle_PiecesAreConnected_AndNonEmpty()
    {
        var viewModel = new MainWindowViewModel(new AppSettings());

        viewModel.GenerateRandomPuzzleCommand.Execute(null);

        Assert.All(viewModel.Document.Pieces, piece =>
        {
            Assert.True(piece.Area > 0);
            Assert.True(piece.Shape.IsConnected());
        });
    }

    [Fact]
    public void Combinations_EnumerateEverySubsetBySize()
    {
        var pairs = MainWindowViewModel.Combinations(4, 2).ToList();
        Assert.Equal(6, pairs.Count);
        Assert.Equal(new[] { 0, 1 }, pairs[0]);
        Assert.Equal(new[] { 2, 3 }, pairs[^1]);
        Assert.Single(MainWindowViewModel.Combinations(3, 0));
        Assert.Empty(MainWindowViewModel.Combinations(3, 4));
    }

    [Fact]
    public void BuildSizeTargets_Even_UsesEqualPiecesAndOneLeftover()
    {
        Assert.Equal(new[] { 4, 4, 4, 4 }, MainWindowViewModel.BuildSizeTargets(16, 4, RandomPieceSizingModes.Even));
        Assert.Equal(
            new[] { 3, 3, 3, 3, 2 },
            MainWindowViewModel.BuildSizeTargets(14, 4, RandomPieceSizingModes.Even));
        Assert.Null(MainWindowViewModel.BuildSizeTargets(16, 4, RandomPieceSizingModes.Uneven));
    }

    [Fact]
    public void BuildSizeTargets_Balanced_DiffersByAtMostOne()
    {
        var targets = MainWindowViewModel.BuildSizeTargets(16, 3, RandomPieceSizingModes.Balanced)!;
        Assert.Equal(16, targets.Sum());
        Assert.Equal(3, targets.Count);
        Assert.True(targets.Max() - targets.Min() <= 1);
        Assert.Equal(1, targets.Count(target => target == 6));
    }

    [Fact]
    public void BuildSizeTargets_UnknownModeFallsBackToUneven()
    {
        Assert.Null(MainWindowViewModel.BuildSizeTargets(10, 2, "bogus"));
    }

    [Fact]
    public void PartitionBoard_Even_HonoursTargetSizes()
    {
        var board = BoardModel.Rectangle(4, 4);

        var targets = MainWindowViewModel.BuildSizeTargets(16, 3, RandomPieceSizingModes.Even)!;
        Assert.Equal(new[] { 1, 5, 5, 5 }, targets.OrderBy(size => size));

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var groups = MainWindowViewModel.PartitionBoard(board, 3, RandomPieceSizingModes.Even);
            Assert.Equal(
                targets.OrderBy(size => size),
                groups.Select(group => group.Count).OrderBy(size => size));
        }
    }

    [Fact]
    public void PartitionBoard_Balanced_HonoursTargetSizes()
    {
        var board = BoardModel.Rectangle(6, 6);
        var targets = MainWindowViewModel.BuildSizeTargets(36, 5, RandomPieceSizingModes.Balanced)!;
        Assert.Equal(new[] { 7, 7, 7, 7, 8 }, targets.OrderBy(size => size));

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var groups = MainWindowViewModel.PartitionBoard(board, 5, RandomPieceSizingModes.Balanced);
            Assert.Equal(
                targets.OrderBy(size => size),
                groups.Select(group => group.Count).OrderBy(size => size));
            Assert.All(groups, group => Assert.True(ShapeModel.FromCells(group).IsConnected()));
        }
    }

    [Theory]
    [InlineData(RandomPieceSizingModes.Even, 4)]
    [InlineData(RandomPieceSizingModes.Balanced, 4)]
    [InlineData(RandomPieceSizingModes.Uneven, 4)]
    [InlineData(RandomPieceSizingModes.Even, 7)]
    [InlineData(RandomPieceSizingModes.Balanced, 7)]
    public void PartitionBoard_AlwaysCoversBoardWithConnectedPieces(string sizing, int groupCount)
    {
        var board = BoardModel.Rectangle(4, 4);
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var groups = MainWindowViewModel.PartitionBoard(board, groupCount, sizing);
            Assert.All(groups, group => Assert.NotEmpty(group));
            var covered = groups.SelectMany(group => group).ToList();
            Assert.Equal(16, covered.Count);
            Assert.Equal(16, covered.Distinct().Count());
            Assert.All(groups, group => Assert.True(ShapeModel.FromCells(group).IsConnected()));
        }
    }

    [Fact]
    public void GenerateRandomPuzzle_WithSizing_KeepsDocumentConsistent()
    {
        var viewModel = new MainWindowViewModel(new AppSettings());

        viewModel.GenerateRandomPuzzle(4, RandomPieceSizingModes.Balanced);

        // Congruent tetrominoes merge, so only the copy total and sizes are fixed.
        Assert.Equal(4, viewModel.Document.Pieces.Sum(piece => piece.Count));
        Assert.Equal(16, viewModel.Document.TotalPieceCells);
        Assert.All(viewModel.Document.Pieces, piece => Assert.Equal(4, piece.Area));
    }

    [Fact]
    public void CanonicalShapeKey_MergesRotationsWhenAllowed()
    {
        var horizontal = ShapeModel.FromCells(new[] { (0, 0), (0, 1) });
        var vertical = ShapeModel.FromCells(new[] { (0, 0), (1, 0) });

        Assert.Equal(
            MainWindowViewModel.CanonicalShapeKey(horizontal, allowRotate: true, allowFlip: false),
            MainWindowViewModel.CanonicalShapeKey(vertical, allowRotate: true, allowFlip: false));
        Assert.NotEqual(
            MainWindowViewModel.CanonicalShapeKey(horizontal, allowRotate: false, allowFlip: false),
            MainWindowViewModel.CanonicalShapeKey(vertical, allowRotate: false, allowFlip: false));
    }

    [Fact]
    public void CanonicalShapeKey_RespectsFlipRules()
    {
        // The L tetromino is chiral; the L triomino is not, so it cannot test flips.
        var l = ShapeModel.FromCells(new[] { (0, 0), (1, 0), (2, 0), (2, 1) });
        var mirrored = ShapeModel.FromCells(new[] { (0, 1), (1, 1), (2, 1), (2, 0) });

        Assert.NotEqual(
            MainWindowViewModel.CanonicalShapeKey(l, allowRotate: true, allowFlip: false),
            MainWindowViewModel.CanonicalShapeKey(mirrored, allowRotate: true, allowFlip: false));
        Assert.Equal(
            MainWindowViewModel.CanonicalShapeKey(l, allowRotate: true, allowFlip: true),
            MainWindowViewModel.CanonicalShapeKey(mirrored, allowRotate: true, allowFlip: true));
    }

    [Fact]
    public void GenerateRandomPuzzle_MergesSymmetricDuplicates()
    {
        var viewModel = new MainWindowViewModel(new AppSettings());
        viewModel.Document.CanRotate = true;
        viewModel.Document.CanFlip = false;

        viewModel.GenerateRandomPuzzle(8, RandomPieceSizingModes.Even);

        var piece = Assert.Single(viewModel.Document.Pieces);
        Assert.Equal(8, piece.Count);
        Assert.Equal(2, piece.Area);
    }

    [Fact]
    public void PieceSummary_ShowsRemainingDuringPlay()
    {
        var piece = new PieceModel("piece1", ShapeModel.FromCells(new[] { (0, 0), (0, 1), (1, 0) }), 5);
        Assert.Contains("3", piece.CellSummary);

        piece.PlayRemaining = 2;
        Assert.Contains("/", piece.CellSummary);
        Assert.Contains("5", piece.CellSummary);
        Assert.Contains("2", piece.CellSummary);

        piece.PlayRemaining = null;
        Assert.DoesNotContain("/", piece.CellSummary);
    }

    [Fact]
    public void AppSettings_DefaultsToUnevenSizing()
    {
        var settings = new AppSettings();
        Assert.Equal(RandomPieceSizingModes.Uneven, settings.RandomPieceSizing);
        Assert.Equal(RandomPieceSizingModes.Balanced, RandomPieceSizingModes.Normalize("balanced"));
        Assert.Equal(RandomPieceSizingModes.Uneven, RandomPieceSizingModes.Normalize("nope"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_configHome))
            {
                Directory.Delete(_configHome, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temporary test directory cleanup is best effort.
        }
    }
}
