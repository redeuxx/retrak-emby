using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using ReTrak.Api;
using ReTrak.Api.DataContracts.Sync;
using ReTrak.Helpers;
using ReTrak.Model;
using ReTrakEpisodeCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakEpisodeCollected;
using ReTrakMovieCollected = ReTrak.Api.DataContracts.Users.Collection.ReTrakMovieCollected;
using ReTrakShowCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakShowCollected;
using UserShowCollected = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected;

namespace ReTrak.ScheduledTasks
{
    /// <summary>
    /// Brings the ReTrak collection of each user in line with their local library. Watched states are
    /// imported by <see cref="SyncFromReTrakTask"/>.
    /// </summary>
    public class SyncLibraryTask : IScheduledTask
    {
        private readonly IJsonSerializer _jsonSerializer;
        private readonly IUserManager _userManager;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;
        private readonly ILibraryManager _libraryManager;

        public SyncLibraryTask(
            ILogManager logger,
            IJsonSerializer jsonSerializer,
            IUserManager userManager,
            IHttpClient httpClient,
            IServerApplicationHost appHost,
            IFileSystem fileSystem,
            ILibraryManager libraryManager)
        {
            _jsonSerializer = jsonSerializer;
            _userManager = userManager;
            _libraryManager = libraryManager;
            _logger = logger.GetLogger("ReTrak");
            _retrakApi = new ReTrakApi(jsonSerializer, _logger, httpClient, appHost, fileSystem);
        }

        public string Key => "ReTrakSyncLibraryTask";

        public string Name => "Sync library to retrak.tv";

        public string Category => "ReTrak";

        public string Description => "Syncs the media in each user's libraries with their ReTrak collection. Warning: this also removes movies and episodes from the collection that are not in those libraries, are in an excluded folder, or have no IMDb, TMDB, or TVDB id in Emby, including any added to ReTrak some other way. To keep them, turn off Sync collection for that user in the ReTrak plugin settings first, and leave it off.";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new List<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var users = _userManager.Users.Where(u => UserHelper.GetReTrakUser(u)?.SyncCollection == true).ToList();
            var failures = new List<string>();

            for (var i = 0; i < users.Count; i++)
            {
                var user = users[i];
                var retrakUser = UserHelper.GetReTrakUser(user);
                if (retrakUser == null)
                {
                    continue;
                }

                await Run("movies", () => SyncMovies(user, retrakUser, cancellationToken)).ConfigureAwait(false);
                progress.Report(100d * (i + 0.5) / users.Count);

                await Run("shows", () => SyncShows(user, retrakUser, cancellationToken)).ConfigureAwait(false);
                progress.Report(100d * (i + 1) / users.Count);

                async Task Run(string type, Func<Task> sync)
                {
                    try
                    {
                        await sync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.ErrorException("Error syncing the {0} of user {1} to ReTrak", ex, type, user.Name);
                        failures.Add(type + " of " + user.Name);
                    }
                }
            }

            if (failures.Count > 0)
            {
                throw new InvalidOperationException("The ReTrak sync failed for: " + string.Join(", ", failures) + ". See the server log for details.");
            }
        }

        private async Task SyncMovies(User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var collectedMovies = (await _retrakApi.SendGetAllCollectedMoviesRequest(retrakUser, cancellationToken).ConfigureAwait(false))
                .Where(m => m.movie != null)
                .ToList();
            var libraryMovies = GetLibraryItems<Movie>(user, retrakUser);

            var collectedIndex = new MatchIndex<ReTrakMovieCollected>(collectedMovies, m => MatchKeys.ForMovie(m.movie));
            var toAdd = libraryMovies
                .Where(movie =>
                {
                    var collected = collectedIndex.Find(MatchKeys.ForMovie(movie));
                    return collected == null || (retrakUser.ExportMediaInfo && collected.MetadataIsDifferent(movie));
                })
                .ToList();

            _logger.Info("Movies to add to the ReTrak collection of {0}: {1}", user.Name, toAdd.Count);
            LogNotFound(await _retrakApi.SendLibraryUpdateAsync(toAdd, retrakUser, cancellationToken, EventType.Add).ConfigureAwait(false));

            // An empty library is more likely to be unavailable than to be meant
            if (libraryMovies.Count == 0)
            {
                return;
            }

            var libraryIndex = new MatchIndex<Movie>(libraryMovies, MatchKeys.ForMovie);
            var toRemove = collectedMovies
                .Select(m => m.movie)
                .Where(movie => libraryIndex.Find(MatchKeys.ForMovie(movie)) == null)
                .ToList();

            _logger.Info("Movies to remove from the ReTrak collection of {0}: {1}", user.Name, toRemove.Count);
            LogNotFound(await _retrakApi.SendCollectionRemovalsAsync(toRemove, retrakUser, cancellationToken).ConfigureAwait(false));
        }

        private async Task SyncShows(User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var collectedShows = (await _retrakApi.SendGetCollectedShowsRequest(retrakUser, cancellationToken).ConfigureAwait(false))
                .Where(s => s.show != null)
                .ToList();
            var libraryEpisodes = GetLibraryItems<Episode>(user, retrakUser);

            var collectedIndex = new MatchIndex<UserShowCollected>(collectedShows, s => MatchKeys.ForShow(s.show));
            var collectedNumbers = collectedShows.ToDictionary(
                show => show,
                show => new HashSet<(int, int)>(GetSeasons(show).SelectMany(season => season.episodes.Select(e => (season.number, e.number)))));
            var libraryNumbers = new Dictionary<UserShowCollected, HashSet<(int, int)>>();

            var toAdd = new List<Episode>();
            foreach (var episode in libraryEpisodes)
            {
                var series = episode.Series;
                if (series == null)
                {
                    // Deleted since the library was read
                    continue;
                }

                var show = collectedIndex.Find(MatchKeys.ForItem(series));
                if (show == null)
                {
                    toAdd.Add(episode);
                    continue;
                }

                if (!libraryNumbers.TryGetValue(show, out var numbers))
                {
                    libraryNumbers[show] = numbers = new HashSet<(int, int)>();
                }

                var season = episode.GetSeasonNumber();
                var episodeNumbers = episode.GetEpisodeNumbers().Select(number => (season, number)).ToList();
                numbers.UnionWith(episodeNumbers);
                if (episodeNumbers.Count == 0 || !collectedNumbers[show].IsSupersetOf(episodeNumbers))
                {
                    toAdd.Add(episode);
                }
            }

            _logger.Info("Episodes to add to the ReTrak collection of {0}: {1}", user.Name, toAdd.Count);
            LogNotFound(await _retrakApi.SendLibraryUpdateAsync(toAdd, retrakUser, cancellationToken, EventType.Add).ConfigureAwait(false));

            // An empty library is more likely to be unavailable than to be meant
            if (libraryEpisodes.Count == 0)
            {
                return;
            }

            var toRemove = collectedShows
                .Select(show => GetRemoval(show, libraryNumbers.TryGetValue(show, out var numbers) ? numbers : null))
                .Where(removal => removal != null)
                .ToList();

            _logger.Info("Shows to remove, or remove episodes of, from the ReTrak collection of {0}: {1}", user.Name, toRemove.Count);
            LogNotFound(await _retrakApi.SendLibraryRemovalsAsync(toRemove, retrakUser, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>
        /// Gets what to remove of a collected show, or null if it is all in the library.
        /// </summary>
        /// <param name="libraryNumbers">The season and episode numbers in the library, or null if it doesn't have the show.</param>
        internal static ReTrakShowCollected GetRemoval(UserShowCollected show, HashSet<(int, int)> libraryNumbers)
        {
            var seasons = GetSeasons(show)
                .Select(season => new ReTrakShowCollected.ReTrakSeasonCollected
                {
                    number = season.number,
                    episodes = season.episodes
                        .Where(e => libraryNumbers == null || !libraryNumbers.Contains((season.number, e.number)))
                        .Select(e => new ReTrakEpisodeCollected { number = e.number })
                        .ToList()
                })
                .Where(season => season.episodes.Count > 0)
                .ToList();

            if (seasons.Count == 0 && libraryNumbers != null)
            {
                return null;
            }

            // Without seasons ReTrak removes the show itself but keeps its episodes
            return new ReTrakShowCollected
            {
                ids = show.show.ids,
                title = show.show.title,
                year = show.show.year,
                seasons = seasons.Count > 0 ? seasons : null
            };
        }

        private static IEnumerable<UserShowCollected.ReTrakSeasonCollected> GetSeasons(UserShowCollected show)
        {
            return show.seasons?.Where(season => season.episodes != null) ?? Enumerable.Empty<UserShowCollected.ReTrakSeasonCollected>();
        }

        private List<T> GetLibraryItems<T>(User user, ReTrakUser retrakUser) where T : BaseItem
        {
            return _libraryManager
                .GetItemList(new InternalItemsQuery(user)
                {
                    IncludeItemTypes = new[] { typeof(T).Name },
                    IsVirtualItem = false
                })
                .OfType<T>()
                .Where(item => _retrakApi.CanSync(item, retrakUser))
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
