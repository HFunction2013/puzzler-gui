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

        Assert.Equal(8, viewModel.Document.Pieces.Count);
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
