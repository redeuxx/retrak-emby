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
using ReTrak.Api.DataContracts.Users.Playback;
using ReTrak.Api.DataContracts.Users.Watched;
using ReTrak.Helpers;

namespace ReTrak.ScheduledTasks
{
    /// <summary>
    /// Imports the watched states and playback progress of each user from ReTrak.
    /// </summary>
    class SyncFromReTrakTask : IScheduledTask
    {
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;

        public SyncFromReTrakTask(ILogManager logger, IJsonSerializer jsonSerializer, IUserManager userManager, IUserDataManager userDataManager, IHttpClient httpClient, IServerApplicationHost appHost, IFileSystem fileSystem, ILibraryManager libraryManager)
        {
            _userManager = userManager;
            _userDataManager = userDataManager;
            _libraryManager = libraryManager;
            _logger = logger.GetLogger("ReTrak");
            _retrakApi = new ReTrakApi(jsonSerializer, _logger, httpClient, appHost, fileSystem);
        }

        public string Key => "ReTrakSyncFromReTrakTask";

        public string Name => "Import playstates from ReTrak.tv";

        public string Description => "Sync Watched/Unwatched status from ReTrak.tv for each Emby user that has a configured ReTrak account";

        public string Category => "ReTrak";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new List<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var users = _userManager.Users.Where(u => UserHelper.GetReTrakUser(u) != null).ToList();
            var failedUsers = new List<string>();

            for (var i = 0; i < users.Count; i++)
            {
                var usersDone = i;
                try
                {
                    await ImportUser(users[i], done => progress.Report(100d * (usersDone + done) / users.Count), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.ErrorException("Error importing ReTrak data for user {0}", ex, users[i].Name);
                    failedUsers.Add(users[i].Name);
                }
            }

            if (failedUsers.Count > 0)
            {
                throw new InvalidOperationException("The ReTrak import failed for: " + string.Join(", ", failedUsers) + ". See the server log for details.");
            }
        }

        private async Task ImportUser(User user, Action<double> reportProgress, CancellationToken cancellationToken)
        {
            var retrakUser = UserHelper.GetReTrakUser(user);
            if (retrakUser == null)
            {
                return;
            }

            var watchedMovies = await _retrakApi.SendGetAllWatchedMoviesRequest(retrakUser, cancellationToken).ConfigureAwait(false);
            var watchedShows = await _retrakApi.SendGetWatchedShowsRequest(retrakUser, cancellationToken).ConfigureAwait(false);
            var pausedMovies = await _retrakApi.SendGetPlaybackMoviesRequest(retrakUser, cancellationToken).ConfigureAwait(false);
            var pausedEpisodes = await _retrakApi.SendGetPlaybackShowsRequest(retrakUser, cancellationToken).ConfigureAwait(false);

            _logger.Info(
                "ReTrak has {0} watched movies, {1} watched shows, {2} paused movies, and {3} paused episodes for user {4}",
                watchedMovies.Count, watchedShows.Count, pausedMovies.Count, pausedEpisodes.Count, user.Name);

            var watchedMovieIndex = new MatchIndex<ReTrakMovieWatched>(watchedMovies.Where(m => m.movie != null), m => MatchKeys.ForMovie(m.movie));
            var watchedShowIndex = new MatchIndex<ReTrakShowWatched>(watchedShows.Where(s => s.show != null), s => MatchKeys.ForShow(s.show));
            var pausedMovieIndex = new MatchIndex<ReTrakPlaybackMovie>(pausedMovies.Where(m => m.movie != null), m => MatchKeys.ForMovie(m.movie));
            var pausedEpisodeIndex = new MatchIndex<ReTrakPlaybackEpisode>(pausedEpisodes.Where(e => e.episode != null), GetPausedEpisodeKeys);
            var episodesBySeason = watchedShows
                .Where(s => s.seasons != null)
                .ToDictionary(s => s, s => s.seasons.ToLookup(season => season.number));

            var items = _libraryManager
                .GetItemList(new InternalItemsQuery(user)
                {
                    IncludeItemTypes = new[] { typeof(Movie).Name, typeof(Episode).Name },
                    IsVirtualItem = false
                })
                .Where(i => _retrakApi.CanSync(i, retrakUser))
                .ToList();

            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var item = items[i];
                var userData = _userDataManager.GetUserData(user, item);
                bool changed;
                if (item is Episode episode)
                {
                    var series = episode.Series;
                    if (series == null)
                    {
                        // Deleted since the library was read
                        continue;
                    }

                    var show = watchedShowIndex.Find(MatchKeys.ForItem(series));
                    var season = show?.seasons == null
                        ? null
                        : episodesBySeason[show][episode.GetSeasonNumber()].FirstOrDefault();
                    var watched = season?.episodes?.FirstOrDefault(e => e.number == episode.IndexNumber && e.plays > 0);

                    // ReTrak doesn't know about the season or the episode number, so leave the watched state alone
                    var canUnwatch = season != null && episode.IndexNumber.HasValue;

                    changed = watched != null
                        ? PlayState.SetWatched(userData, watched.plays, watched.last_watched_at)
                        : canUnwatch && !retrakUser.SkipUnwatchedImportFromReTrak && PlayState.SetUnwatched(userData);

                    var paused = pausedEpisodeIndex.Find(GetEpisodeKeys(episode, series));
                    changed |= paused != null && PlayState.SetProgress(userData, GetResumePosition(item, paused.progress), paused.paused_at);
                }
                else
                {
                    var watched = watchedMovieIndex.Find(MatchKeys.ForMovie(item));
                    changed = watched != null
                        ? PlayState.SetWatched(userData, watched.plays, watched.last_watched_at)
                        : !retrakUser.SkipUnwatchedImportFromReTrak && PlayState.SetUnwatched(userData);

                    var paused = pausedMovieIndex.Find(MatchKeys.ForMovie(item));
                    changed |= paused != null && PlayState.SetProgress(userData, GetResumePosition(item, paused.progress), paused.paused_at);
                }

                if (changed)
                {
                    _userDataManager.SaveUserData(user.InternalId, item, userData, UserDataSaveReason.Import, cancellationToken);
                }

                reportProgress((i + 1d) / items.Count);
            }
        }

        /// <summary>
        /// Gets the position for a progress, or 0 if it is outside the resume limits of the library.
        /// </summary>
        private long GetResumePosition(BaseItem item, float progressPercent)
        {
            // Applied to a scratch copy, as this can also mark the item as played
            var scratch = new UserItemData();
            _userDataManager.UpdatePlayState(item, scratch, (long)((item.RunTimeTicks ?? 0L) * (progressPercent / 100d)));
            return scratch.PlaybackPositionTicks;
        }

        private static IEnumerable<string> GetPausedEpisodeKeys(ReTrakPlaybackEpisode paused)
        {
            return MatchKeys.ForEpisode(paused.episode)
                .Concat(paused.show == null
                    ? Enumerable.Empty<string>()
                    : GetNumberKeys(MatchKeys.ForShow(paused.show), paused.episode.season, paused.episode.number));
        }

        private static IEnumerable<string> GetEpisodeKeys(Episode episode, Series series)
        {
            return MatchKeys.ForItem(episode)
                .Concat(GetNumberKeys(MatchKeys.ForItem(series), episode.GetSeasonNumber(), episode.IndexNumber));
        }

        private static IEnumerable<string> GetNumberKeys(IEnumerable<string> showKeys, int? season, int? number)
        {
            return season.HasValue && number.HasValue
                ? showKeys.Select(key => FormattableString.Invariant($"show:{key}:{season}x{number}"))
                : Enumerable.Empty<string>();
        }
    }
}
