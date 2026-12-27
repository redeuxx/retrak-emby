using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using ReTrak.Api;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Sync;
using ReTrak.Model;
using ReTrakMovieCollected = ReTrak.Api.DataContracts.Users.Collection.ReTrakMovieCollected;
using ReTrakShowCollected = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected;

namespace ReTrak.Helpers
{
    /// <summary>
    /// The changes that make a ReTrak collection match the Emby libraries of a user.
    /// </summary>
    internal sealed class CollectionChanges
    {
        public List<Movie> MoviesToAdd { get; set; }

        /// <summary>
        /// Collected already, but with other media info.
        /// </summary>
        public List<Movie> MoviesToUpdate { get; set; } = new List<Movie>();

        public List<Episode> EpisodesToAdd { get; set; }

        public CollectionRemovals Removals { get; set; }

        public bool HasMovies { get; set; }

        public bool HasEpisodes { get; set; }
    }

    /// <summary>
    /// Compares the Emby libraries of a user with their ReTrak collection, and applies the difference.
    /// </summary>
    internal sealed class CollectionSync
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IJsonSerializer _jsonSerializer;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;

        public CollectionSync(ILibraryManager libraryManager, IJsonSerializer jsonSerializer, ILogger logger, ReTrakApi retrakApi)
        {
            _libraryManager = libraryManager;
            _jsonSerializer = jsonSerializer;
            _logger = logger;
            _retrakApi = retrakApi;
        }

        public async Task<CollectionChanges> Compare(User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var collectedMovies = (await _retrakApi.SendGetAllCollectedMoviesRequest(retrakUser, cancellationToken).ConfigureAwait(false))
                .Where(m => m.movie != null)
                .ToList();
            var collectedShows = (await _retrakApi.SendGetCollectedShowsRequest(retrakUser, cancellationToken).ConfigureAwait(false))
                .Where(s => s.show != null)
                .ToList();

            // Read after the collection, so that what is added to both meanwhile doesn't look like it is only on ReTrak
            var movies = GetLibraryItems<Movie>(user);
            var episodes = GetLibraryItems<Episode>(user);
            var library = GetContents(movies, episodes);

            var (moviesToAdd, moviesToUpdate) = GetMoviesToSend(movies, collectedMovies, retrakUser);
            return new CollectionChanges
            {
                MoviesToAdd = moviesToAdd,
                MoviesToUpdate = moviesToUpdate,
                EpisodesToAdd = GetEpisodesToAdd(episodes, collectedShows, retrakUser),
                Removals = CollectionRemovals.Find(collectedMovies, collectedShows, library),
                HasMovies = library.HasMovies,
                HasEpisodes = library.HasEpisodes
            };
        }

        /// <summary>
        /// Removes, then adds, as adding can take long enough for the list of what is missing to become outdated.
        /// Gets how many items ReTrak added and removed, and how many it doesn't know.
        /// </summary>
        public async Task<(int Added, int Removed, int NotFound)> Apply(CollectionChanges changes, User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            _logger.Info(
                "Removing {0} movies and {1} episodes from the ReTrak collection of {2}",
                changes.Removals.Movies.Count, changes.Removals.EpisodeCount, user.Name);

            var removed = await _retrakApi.SendCollectionRemovalsAsync(changes.Removals, retrakUser, cancellationToken).ConfigureAwait(false);
            LogNotFound(removed);

            var (added, notFound) = await Add(changes, user, retrakUser, cancellationToken).ConfigureAwait(false);
            return (added, Count(removed, r => r.deleted), notFound);
        }

        /// <summary>
        /// Adds what is missing from the collection, and leaves the removals alone.
        /// Gets how many items ReTrak added, and how many it doesn't know.
        /// </summary>
        public async Task<(int Added, int NotFound)> Add(CollectionChanges changes, User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            _logger.Info(
                "Adding {0} movies and {1} episodes to the ReTrak collection of {2}, and updating {3} movies",
                changes.MoviesToAdd.Count, changes.EpisodesToAdd.Count, user.Name, changes.MoviesToUpdate.Count);

            var added = await _retrakApi.SendLibraryUpdateAsync(changes.MoviesToAdd.Concat(changes.MoviesToUpdate).ToList(), retrakUser, cancellationToken).ConfigureAwait(false);
            added.AddRange(await _retrakApi.SendLibraryUpdateAsync(changes.EpisodesToAdd, retrakUser, cancellationToken).ConfigureAwait(false));
            LogNotFound(added);
            var notFound = added.Select(r => r?.not_found).Where(n => n != null).Sum(n => (n.movies?.Count ?? 0) + (n.shows?.Count ?? 0) + (n.episodes?.Count ?? 0));
            return (Count(added, r => r.added), notFound);
        }

        private static int Count(IEnumerable<ReTrakSyncResponse> responses, Func<ReTrakSyncResponse, ReTrakSyncResponse.Items> getItems)
            => responses.Where(r => r != null).Select(getItems).Where(i => i != null).Sum(i => i.movies + i.shows + i.seasons + i.episodes);

        private (List<Movie> ToAdd, List<Movie> ToUpdate) GetMoviesToSend(List<Movie> movies, List<ReTrakMovieCollected> collectedMovies, ReTrakUser retrakUser)
        {
            var collectedIndex = new MatchIndex<ReTrakMovieCollected>(collectedMovies, m => MatchKeys.ForMovie(m.movie));
            var matches = movies
                .Where(movie => _retrakApi.CanSync(movie, retrakUser))
                .Select(movie => (Movie: movie, Collected: collectedIndex.Find(MatchKeys.ForMovie(movie))))
                .ToList();

            // ReTrak has one entry for all versions of a movie, so one of them is enough
            return (
                matches
                    .Where(m => m.Collected == null)
                    .GroupBy(m => MatchKeys.ForMovie(m.Movie).FirstOrDefault() ?? m.Movie.Id.ToString())
                    .Select(versions => versions.First().Movie)
                    .ToList(),
                matches
                    .Where(m => m.Collected != null && retrakUser.ExportMediaInfo)
                    .GroupBy(m => m.Collected)
                    .Where(versions => versions.All(m => m.Collected.MetadataIsDifferent(m.Movie)))
                    .Select(versions => versions.First().Movie)
                    .ToList());
        }

        private List<Episode> GetEpisodesToAdd(List<Episode> episodes, List<ReTrakShowCollected> collectedShows, ReTrakUser retrakUser)
        {
            var collectedIndex = new MatchIndex<ReTrakShowCollected>(collectedShows, s => MatchKeys.ForShow(s.show));
            var collectedNumbers = collectedShows.ToDictionary(
                show => show,
                show => new HashSet<(int, int)>((show.seasons ?? new List<ReTrakShowCollected.ReTrakSeasonCollected>())
                    .Where(season => season.episodes != null)
                    .SelectMany(season => season.episodes.Select(e => (season.number, e.number)))));
            var collectedKeys = collectedShows.ToDictionary(
                show => show,
                show => new HashSet<string>(
                    (show.seasons ?? new List<ReTrakShowCollected.ReTrakSeasonCollected>())
                        .Where(season => season.episodes != null)
                        .SelectMany(season => season.episodes)
                        .SelectMany(e => MatchKeys.ForEpisode(new ReTrakEpisode { ids = e.ids })),
                    StringComparer.OrdinalIgnoreCase));

            return episodes
                .Where(episode =>
                {
                    // Without a series it was deleted since the library was read
                    var series = episode.Series;
                    if (series == null || !_retrakApi.CanSync(episode, retrakUser))
                    {
                        return false;
                    }

                    var show = collectedIndex.Find(MatchKeys.ForItem(series));
                    var numbers = episode.GetEpisodeNumbers().Select(number => (episode.GetSeasonNumber(), number)).ToList();
                    if (show != null && numbers.Count <= 1 && MatchKeys.ForItem(episode).Any(collectedKeys[show].Contains))
                    {
                        // Collected, maybe under another number
                        return false;
                    }

                    return show == null || numbers.Count == 0 || !collectedNumbers[show].IsSupersetOf(numbers);
                })
                .ToList();
        }

        internal static LibraryContents GetContents(List<Movie> movies, List<Episode> episodes)
        {
            var library = new LibraryContents();
            foreach (var movie in movies)
            {
                library.AddMovie(MatchKeys.ForItem(movie).ToList(), MatchKeys.ForMovie(movie), movie.Name);
            }

            // Loose files have no series, only a name
            foreach (var group in episodes.GroupBy(e => (e.SeriesId, Name: e.SeriesId == 0 ? e.SeriesName : null)))
            {
                var show = new LibraryShow();
                foreach (var episode in group)
                {
                    // ReTrak knows episodes by their TMDB id, so without that one the number has to be right
                    var numbers = episode.GetEpisodeNumbers().Select(number => (episode.GetSeasonNumber(), number)).ToList();
                    show.AddEpisode(numbers, MatchKeys.ForItem(episode).ToList());
                    show.IsUncertain |= (!episode.IndexNumber.HasValue || !episode.ParentIndexNumber.HasValue)
                        && string.IsNullOrWhiteSpace(episode.GetProviderId(MetadataProviders.Tmdb));
                }

                var series = group.Key.SeriesId == 0 ? null : group.Select(e => e.Series).FirstOrDefault(s => s != null);
                library.AddShow(show, series == null ? Enumerable.Empty<string>() : MatchKeys.ForItem(series), series?.Name ?? group.First().SeriesName);
            }

            return library;
        }

        private List<T> GetLibraryItems<T>(User user) where T : BaseItem
        {
            return _libraryManager
                .GetItemList(new InternalItemsQuery(user)
                {
                    IncludeItemTypes = new[] { typeof(T).Name },
                    IsVirtualItem = false,
                    // Otherwise versions of an item can hide each other
                    GroupByPresentationUniqueKey = false
                })
                .OfType<T>()
                .ToList();
        }

        private void LogNotFound(List<ReTrakSyncResponse> responses)
        {
            foreach (var notFound in responses.Select(r => r?.not_found).Where(n => n != null))
            {
                var items = new IEnumerable<object>[] { notFound.movies, notFound.shows, notFound.seasons, notFound.episodes }
                    .Where(list => list != null)
                    .SelectMany(list => list);
                foreach (var item in items)
                {
                    _logger.Warn("Not found on ReTrak: {0}", _jsonSerializer.SerializeToString(item));
                }
            }
        }
    }
}
