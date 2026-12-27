using System.Net;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Net;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Helpers;
using Xunit;
using CollectedMovie = ReTrak.Api.DataContracts.Users.Collection.ReTrakMovieCollected;
using CollectedShow = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected;
using CollectedSeason = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected.ReTrakSeasonCollected;
using CollectedEpisode = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected.ReTrakSeasonCollected.ReTrakEpisodeCollected;

namespace ReTrak.Tests;

public class CollectionSyncTests
{
    private static readonly Guid _user = Guid.NewGuid();

    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static CollectedMovie Movie(int tmdb, bool? physical = false, string? title = null)
        => new() { movie = new ReTrakMovie { title = title ?? "Movie " + tmdb, year = 2000, ids = new ReTrakMovieId { tmdb = tmdb } }, physical = physical };

    private static CollectedShow Show(int tmdb, params CollectedSeason[] seasons)
        => new() { show = new ReTrakShow { title = "Show " + tmdb, year = 2000, ids = new ReTrakShowId { tmdb = tmdb } }, seasons = [.. seasons], physical = false };

    private static CollectedSeason Season(int number, params int[] episodes)
        => new() { number = number, physical = false, episodes = [.. episodes.Select(e => new CollectedEpisode { number = e, physical = false })] };

    private static LibraryContents Library(params int[] tmdbMovies)
    {
        var library = new LibraryContents { HasMovies = true, HasEpisodes = true };
        foreach (var id in tmdbMovies)
        {
            library.AddMovie(["tmdb:" + id], ["tmdb:" + id], "Movie " + id);
        }

        return library;
    }

    private static LibraryShow Has(LibraryContents library, string? key, string title, params (int, int)[] numbers)
    {
        var show = new LibraryShow();
        foreach (var number in numbers)
        {
            show.AddEpisode([number], []);
        }

        library.AddShow(show, key == null ? [] : [key], title);
        return show;
    }

    private static List<string> Removed(LibraryContents library, params CollectedShow[] shows)
        => CollectionRemovals.Find([], shows, library).ShowItems.Select(i => $"{i.Season}x{i.Number}").ToList();

    private static CollectionChanges Changes(params int[] removals) => new()
    {
        MoviesToAdd = [],
        EpisodesToAdd = [],
        Removals = CollectionRemovals.Find([.. removals.Select(id => Movie(id))], [], Library()),
        HasMovies = true,
        HasEpisodes = true
    };

    // WHAT IS REMOVED

    [Fact]
    public void OnlyMoviesThatAreNeitherInEmbyNorPhysicalAreRemoved()
    {
        var removals = CollectionRemovals.Find([Movie(1), Movie(2), Movie(3, true)], [], Library(1));
        Assert.Equal(2, Assert.Single(removals.Movies).ids.tmdb);
        Assert.Equal(1, removals.PhysicalKept);
        Assert.True(removals.IsSupported);
    }

    [Theory]
    [InlineData(null, null, "heat", 0)] // not identified
    [InlineData(1996, null, "Heat", 0)]
    [InlineData(1996, "tvdb:5", "Heat", 0)] // no id in common
    [InlineData(1995, "tmdb:7", "Heat", 0)] // the same title and year
    [InlineData(1986, "tmdb:7", "Heat", 1)] // surely another movie
    [InlineData(1995, null, "Hitte", 1)]
    [InlineData(1995, "tvdb:5", "Hitte", 1)]
    public void AMovieThatMayBeInEmbyStays(int? year, string? id, string title, int removed)
    {
        var movie = new Movie { Name = title, ProductionYear = year };
        if (id != null)
        {
            movie.SetProviderId(id.Split(':')[0] == "tvdb" ? MetadataProviders.Tvdb : MetadataProviders.Tmdb, id.Split(':')[1]);
        }

        var library = CollectionSync.GetContents([movie], []);
        var collected = Movie(949, title: "Heat");
        collected.movie.year = 1995;
        var removals = CollectionRemovals.Find([collected], [], library);
        Assert.Equal(removed, removals.Movies.Count);

        // A movie without a TMDB id that matches nothing is warned about
        Assert.Equal(id?.StartsWith("tmdb") == true ? 0 : 1, removals.UnidentifiedCount);
    }

    [Fact]
    public void AMovieWithoutAnIdStays()
    {
        var movie = new CollectedMovie { movie = new ReTrakMovie { title = "Home video" }, physical = false };
        Assert.True(CollectionRemovals.Find([movie], [], Library()).IsEmpty);
    }

    [Fact]
    public void NothingIsRemovedForAServerThatDoesNotKnowPhysicalCopies()
    {
        var show = Show(1, new CollectedSeason { number = 1, episodes = [new CollectedEpisode { number = 1 }] });
        var removals = CollectionRemovals.Find([Movie(1, null)], [show], Library());
        Assert.True(removals.IsEmpty);
        Assert.False(removals.IsSupported);
    }

    [Fact]
    public void AnEmptyLibraryRemovesNothingOfThatKind()
    {
        var library = Library();
        library.HasMovies = false;
        var removals = CollectionRemovals.Find([Movie(1)], [Show(1, Season(1, 1))], library);
        Assert.Empty(removals.Movies);
        Assert.Equal(1, removals.EpisodeCount);

        library.HasEpisodes = false;
        Assert.True(CollectionRemovals.Find([Movie(1)], [Show(1, Season(1, 1))], library).IsEmpty);
    }

    [Fact]
    public void EpisodesMissingFromAShowInEmbyAreRemoved()
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1", (1, 1));
        Has(library, "tmdb:1", "Show 1", (1, 2)); // the same show in another library
        Assert.Equal(["1x3", "2x1"], Removed(library, Show(1, Season(1, 1, 2, 3), Season(2, 1))));
    }

    [Fact]
    public void AnEpisodeWithAnotherNumberButTheSameIdStays()
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1").AddEpisode([(1, 1)], ["tvdb:55"]);
        var show = Show(1, Season(2, 7));
        show.seasons[0].episodes[0].ids = new ReTrakEpisodeId { tvdb = 55 };
        Assert.Empty(Removed(library, show));
    }

    [Fact]
    public void AShowStaysWhenEmbyDoesNotSayEnoughAboutIt()
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1").IsUncertain = true;
        Has(library, null, "Show 2", (1, 1));
        Has(library, "imdb:tt3", "Show 3", (1, 1));
        Has(library, "tmdb:99", "Show 4", (1, 1)); // surely another show
        Assert.Empty(Removed(library, Show(1, Season(1, 1)), Show(2, Season(1, 1)), Show(3, Season(1, 1))));
        Assert.Equal(["1x1"], Removed(library, Show(4, Season(1, 1))));
    }

    [Theory]
    [InlineData("tvdb:55", 0)] // may be 1x33 under another number
    [InlineData(null, 0)]
    [InlineData("tmdb:55", 1)] // surely another episode
    public void AnEpisodeThatMayHaveAnotherNumberInEmbyStays(string? key, int removed)
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1", (1, 1)).AddEpisode([(2, 7)], key == null ? [] : [key]);
        var show = Show(1, Season(1, 1, 33));
        show.seasons[0].episodes[1].ids = new ReTrakEpisodeId { tmdb = 900 };
        var removals = CollectionRemovals.Find([], [show], library);
        Assert.Equal((removed, 1 - removed), (removals.EpisodeCount, removals.UnclearKept));
    }

    [Theory]
    [InlineData("Show 1", null, 0)]
    [InlineData("Show 1", 5, 0)]
    [InlineData("Show 1", 777, 1)] // the same title, but another show
    [InlineData("Serie 1", null, 1)]
    [InlineData(null, null, 1)]
    public void AShowWithoutATmdbIdIsWarnedAboutUnlessItMatches(string? title, int? tvdb, int warnings)
    {
        var library = Library();
        Has(library, "tvdb:5", title!, (1, 1));
        var show = Show(1, Season(1, 1));
        show.show.ids.tvdb = tvdb;
        Assert.Equal(warnings, CollectionRemovals.Find([], [show], library).UnidentifiedCount);
    }

    [Theory]
    [InlineData("tvdb:777", 1)]
    [InlineData("tmdb:500", 0)]
    public void EpisodesComparedByNumberAreWarnedAbout(string key, int warnings)
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1").AddEpisode([(1, 5)], [key]);
        var show = Show(1, Season(1, 5, 7));
        show.seasons[0].episodes[0].ids = new ReTrakEpisodeId { tmdb = 500 };
        show.seasons[0].episodes[1].ids = new ReTrakEpisodeId { tmdb = 700 };
        var removals = CollectionRemovals.Find([], [show], library);
        Assert.Equal((1, warnings), (removals.EpisodeCount, removals.NumberedShowCount));
    }

    [Fact]
    public void AWholeSeasonStaysWhenEmbyNumbersItsEpisodesOtherwise()
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1").AddEpisode([(1, 30)], ["tmdb:900"]);
        var show = Show(1, Season(2, 5), Season(3));
        show.seasons[0].episodes[0].ids = new ReTrakEpisodeId { tmdb = 900 };
        show.seasons[0].collected = show.seasons[1].collected = true;
        Assert.Equal(["3x"], Removed(library, show));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(1, null)]
    public void AnEpisodeWithoutANumberMakesItsShowUncertain(int? season, int? number)
    {
        var episode = new Episode { SeriesName = "Show 1", ParentIndexNumber = season, IndexNumber = number };
        episode.SetProviderId(MetadataProviders.Tvdb, "55");
        var library = CollectionSync.GetContents([], [episode]);
        Assert.Empty(Removed(library, Show(1, Season(2, 5))));
    }

    [Fact]
    public void LooseEpisodesCountForTheirOwnShow()
    {
        var library = CollectionSync.GetContents([], [.. new[] { "Show 1", "Show 2" }.Select(name => new Episode { SeriesName = name, ParentIndexNumber = 1, IndexNumber = 1 })]);
        Assert.Empty(Removed(library, Show(1, Season(1, 1, 2)), Show(2, Season(1, 1))));
        Assert.Equal(["1x1"], Removed(library, Show(3, Season(1, 1))));
    }

    [Fact]
    public void WholeShowsAndSeasonsGoOnlyWhenEmbyHasNothingOfThem()
    {
        var library = Library();
        Has(library, "tmdb:1", "Show 1", (1, 1));
        var partly = Show(1, Season(1, 1), Season(2));
        partly.collected = partly.seasons[0].collected = partly.seasons[1].collected = true;
        var gone = Show(2);
        gone.collected = true;
        var physical = Show(3);
        physical.collected = true;
        physical.physical = true;
        Assert.Equal(["2x", "x"], Removed(library, partly, gone, physical));
    }

    // REQUESTS

    [Fact]
    public void WholeShowsAndSeasonsAreNotMixedWithEpisodes()
    {
        var show = Show(1, Season(1, 1, 2), Season(2));
        show.collected = show.seasons[0].collected = show.seasons[1].collected = true;
        var removals = CollectionRemovals.Find([Movie(1), Movie(2), Movie(3)], [show], Library());
        var requests = removals.ToRequests(2).ToList();

        Assert.Equal([2, 1, 0, 0, 0], requests.Select(r => r.movies.Count));
        Assert.Equal([1, 2], requests[2].shows.Single().seasons.Single().episodes.Select(e => e.number!.Value));
        Assert.Equal([1, 2], requests[3].shows.Single().seasons.Select(s => s.number));
        Assert.All(requests[3].shows.Single().seasons, s => Assert.Empty(s.episodes));
        Assert.Empty(requests[4].shows.Single().seasons);
    }

    [Fact]
    public void ThePreviewNamesEveryMovieAndShow()
    {
        var removals = CollectionRemovals.Find([Movie(2), Movie(1)], [Show(1, Season(1, 1, 2)), Show(2, Season(1, 1, 2, 3, 4, 5, 6))], Library());
        Assert.Equal(["Movie 1 (2000)", "Movie 2 (2000)", "Show 1 (2000): S01E01, S01E02", "Show 2 (2000): 6 episodes"], removals.Describe());
    }

    // CONFIRMING

    [Fact]
    public async Task OnlyWhatWasShownAndIsStillMissingIsRemoved()
    {
        var jobs = new CollectionSyncJobs(() => _now);
        jobs.Compare(_user, "a", () => Task.FromResult(Changes(1, 2)), null);
        await jobs.GetTask(_user);
        var shown = jobs.GetStatus(_user);
        Assert.Equal("Ready", shown.State);
        Assert.Equal(2, shown.MoviesToRemove);

        CollectionChanges? applied = null;
        Task<(int, int, int)> Apply(CollectionChanges changes)
        {
            applied = changes;
            return Task.FromResult((3, changes.Removals.Movies.Count, 4));
        }

        Assert.NotNull(jobs.Sync(_user, "a", shown.Id, () => Task.FromResult(Changes(2, 3)), Apply, null));
        Assert.Null(jobs.Sync(_user, "a", shown.Id, () => Task.FromResult(Changes(2, 3)), Apply, null)); // double click
        await jobs.GetTask(_user);
        Assert.Equal(2, Assert.Single(applied!.Removals.Movies).ids.tmdb);
        var done = jobs.GetStatus(_user);
        Assert.Equal(("Done", 3, 1, 4), (done.State, done.Added, done.Removed, done.NotFound));
    }

    [Fact]
    public async Task AComparisonIsOnlyGoodForItsUserItsIdAndAWhile()
    {
        var jobs = new CollectionSyncJobs(() => _now);
        jobs.Compare(_user, "a", () => Task.FromResult(Changes(1)), null);
        await jobs.GetTask(_user);
        var id = jobs.GetStatus(_user).Id;
        Assert.Null(Sync(Guid.NewGuid(), id));
        Assert.Null(Sync(_user, "other"));
        Assert.Null(Sync(_user, null));
        Assert.Null(Sync(_user, id, "b")); // another API key was saved
        Assert.Equal("None", jobs.GetStatus(Guid.NewGuid()).State);

        _now += TimeSpan.FromMinutes(16);
        Assert.Null(Sync(_user, id));
        Assert.Equal("None", jobs.GetStatus(_user).State);

        CollectionSyncStatus? Sync(Guid user, string? syncId, string account = "a")
            => jobs.Sync(user, account, syncId, () => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), null);
    }

    [Fact]
    public async Task AFailedReadChangesNothing()
    {
        var jobs = new CollectionSyncJobs(() => _now);
        jobs.Compare(_user, "a", () => Task.FromResult(Changes(1)), null);
        await jobs.GetTask(_user);
        var applied = false;
        jobs.Sync(_user, "a", jobs.GetStatus(_user).Id, () => Task.FromException<CollectionChanges>(new IOException()), _ =>
        {
            applied = true;
            return Task.FromResult((0, 0, 0));
        }, null);
        await jobs.GetTask(_user);
        Assert.False(applied);
        Assert.Equal("Failed", jobs.GetStatus(_user).State);
    }

    [Fact]
    public async Task ARefusalIsExplained()
    {
        var jobs = new CollectionSyncJobs(() => _now);
        jobs.Compare(_user, "a", () => Task.FromException<CollectionChanges>(new HttpException("no") { StatusCode = HttpStatusCode.Forbidden }), null);
        await jobs.GetTask(_user);
        Assert.Contains("refused", Assert.Single(jobs.GetStatus(_user).Notes));
    }

    [Fact]
    public async Task ASecondComparisonWaitsForTheFirst()
    {
        var jobs = new CollectionSyncJobs(() => _now);
        var finish = new TaskCompletionSource<CollectionChanges>();
        var first = jobs.Compare(_user, "a", () => finish.Task, null);
        Assert.Equal(first.Id, jobs.Compare(_user, "a", () => throw new InvalidOperationException(), null).Id);
        finish.SetResult(Changes());
        await jobs.GetTask(_user);
        Assert.Equal("Ready", jobs.GetStatus(_user).State);
    }
}
