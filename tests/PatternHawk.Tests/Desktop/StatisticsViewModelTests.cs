using PatternHawk.Application.Abstractions;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Tests.Desktop;

public sealed class StatisticsViewModelTests
{
    [Fact]
    public void Bars_are_measured_against_the_most_played_and_numbers_read_well()
    {
        Loc.Instance.SetLanguage("en");
        var stats = new LibraryStatistics(1234, 56, TimeSpan.FromHours(80.5), 3L << 30, 40, 12, TimeSpan.FromMinutes(95),
            [new("Skaven", 20, TimeSpan.FromMinutes(60)), new("Jogeir", 5, TimeSpan.FromSeconds(42))], [], []);
        var vm = new StatisticsViewModel(stats, Loc.Instance);

        Assert.Equal("1,234", vm.Tiles[0].Value);
        Assert.Equal("80 h 30 min of music · 3.0 GB", vm.Tiles[0].Detail);
        Assert.Equal("1 h 35 min", vm.Tiles[3].Value);
        Assert.Equal(StatisticsViewModel.MaxBar, vm.TopArtists[0].BarWidth);
        Assert.Equal(StatisticsViewModel.MaxBar / 4, vm.TopArtists[1].BarWidth);
        Assert.Equal("20 plays", vm.TopArtists[0].Plays);
        Assert.Equal("42 s", vm.TopArtists[1].Time);
        Assert.True(vm.HasPlays);
        Assert.Empty(vm.TopFormats);
    }
}
