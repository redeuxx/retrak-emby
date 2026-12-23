using MediaBrowser.Controller.Entities;
using ReTrak.Api;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Users.Collection;
using ReTrak.Helpers;
using ReTrak.ScheduledTasks;
using Xunit;

namespace ReTrak.Tests;

public class SyncTests
{
    private static readonly DateTimeOffset _local = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WatchedUsesTheReTrakDateAndTheHighestPlayCount()
    {
        var data = new UserItemData { PlayCount = 1 };
        Assert.True(PlayState.SetWatched(data, 3, "2020-01-02T03:04:05.000Z"));
        Assert.True(data.Played);
        Assert.Equal(3, data.PlayCount);
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero), data.LastPlayedDate);

        Assert.False(PlayState.SetWatched(data, 2, "2019-01-01T00:00:00.000Z"));
        Assert.Equal(3, data.PlayCount);
    }

    [Theory]
    [InlineData("2025-01-01T00:00:00Z", 500)]
    [InlineData("2027-01-01T00:00:00Z", 0)]
    public void WatchedOnlyClearsOlderLocalProgress(string watchedAt, long expectedPosition)
    {
        var data = new UserItemData { PlaybackPositionTicks = 500, LastPlayedDate = _local };
        PlayState.SetWatched(data, 1, watchedAt);
        Assert.Equal(expectedPosition, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UnwatchedLeavesUnplayedItemsAlone()
    {
        var data = new UserItemData { PlaybackPositionTicks = 500, LastPlayedDate = _local };
        Assert.False(PlayState.SetUnwatched(data));
        Assert.Equal(500, data.PlaybackPositionTicks);
        Assert.Equal(_local, data.LastPlayedDate);
    }

    [Theory]
    [InlineData("2027-01-01T00:00:00Z", 500, true, 500)]
    [InlineData("2025-01-01T00:00:00Z", 500, false, 100)]
    [InlineData("2027-01-01T00:00:00Z", 50, false, 100)]
    [InlineData("2027-01-01T00:00:00Z", 0, false, 100)]
    [InlineData(null, 500, false, 100)]
    public void ProgressIsOnlyTakenOverWhenNewerAndFurther(string? pausedAt, long remote, bool changed, long position)
    {
        var data = new UserItemData { PlaybackPositionTicks = 100, LastPlayedDate = _local };
        Assert.Equal(changed, PlayState.SetProgress(data, remote, pausedAt));
        Assert.Equal(position, data.PlaybackPositionTicks);
    }

    [Fact]
    public void ShowsWithoutASharedIdDoNotMatch()
    {
        var a = new ReTrakShow { ids = new ReTrakShowId { imdb = "tt1" } };
        var b = new ReTrakShow { ids = new ReTrakShowId { tmdb = 1 } };
        var none = new ReTrakShow();
        var index = new MatchIndex<ReTrakShow>([none, a, b], MatchKeys.ForShow);

        Assert.Same(a, index.Find(MatchKeys.ForShow(new ReTrakShow { ids = new ReTrakShowId { imdb = "TT1", tvdb = 9 } })));
        Assert.Null(index.Find(MatchKeys.ForShow(new ReTrakShow { ids = new ReTrakShowId { tvdb = 1 } })));
        Assert.Null(index.Find(MatchKeys.ForShow(none)));
    }

    [Fact]
    public void MovieFallsBackToTitleOnlyWithAYear()
    {
        var movie = new ReTrakMovie { title = "Alpha", year = 1999, ids = new ReTrakMovieId { tmdb = 1 } };
        var index = new MatchIndex<ReTrakMovie>([movie], MatchKeys.ForMovie);

        Assert.Same(movie, index.Find(MatchKeys.ForMovie(new ReTrakMovie { title = "Alpha", year = 1999 })));
        Assert.Null(index.Find(MatchKeys.ForMovie(new ReTrakMovie { title = "Alpha" })));
    }

    [Theory]
    [InlineData(null, null, new int[0])]
    [InlineData(3, null, new[] { 3 })]
    [InlineData(3, 4, new[] { 3, 4 })]
    [InlineData(3, 1, new[] { 3 })]
    public void EpisodeNumbersCoverTheWholeFile(int? first, int? last, int[] expected)
        => Assert.Equal(expected, Extensions.GetEpisodeNumbers(first, last));

    [Fact]
    public void OnlyEpisodesMissingFromTheLibraryAreRemoved()
    {
        var show = new ReTrakShowCollected
        {
            show = new ReTrakShow(),
            seasons = [new() { number = 1, episodes = [new() { number = 1 }, new() { number = 2 }] }]
        };

        Assert.Null(SyncLibraryTask.GetRemoval(show, [(1, 1), (1, 2)]));
        Assert.Equal([2], SyncLibraryTask.GetRemoval(show, [(1, 1)]).seasons.Single().episodes.Select(e => e.number));

        // Without its episodes listed, ReTrak would keep them
        Assert.Equal([1, 2], SyncLibraryTask.GetRemoval(show, null).seasons.Single().episodes.Select(e => e.number));

        show.seasons = null;
        Assert.NotNull(SyncLibraryTask.GetRemoval(show, null));
    }

    [Fact]
    public void ChunksKeepEveryItemInOrder()
    {
        var chunks = Enumerable.Range(0, 250).ToList().ToChunks(100).ToList();
        Assert.Equal([100, 100, 50], chunks.Select(c => c.Count));
        Assert.Equal(Enumerable.Range(0, 250), chunks.SelectMany(c => c));
    }

    [Fact]
    public void DatesAreSentInUtc()
        => Assert.Equal("2026-01-01T05:00:00Z", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-5)).ToISO8601());

    [Theory]
    [InlineData(1000L, 500L, 50f)]
    [InlineData(1000L, 2000L, 100f)]
    [InlineData(1000L, -5L, 0f)]
    [InlineData(null, 500L, 0f)]
    public void ProgressStaysWithinRange(long? runtime, long? position, float expected)
        => Assert.Equal(expected, ServerMediator.GetProgressPercent(runtime, position));

    [Theory]
    [InlineData("dnt_abc", true)]
    [InlineData("", true)]
    [InlineData("a b", false)]
    [InlineData("a\r\nX: y", false)]
    public void ApiKeyCannotInjectHeaders(string key, bool valid)
        => Assert.Equal(valid, UserSettingsService.IsValidToken(key));
}
