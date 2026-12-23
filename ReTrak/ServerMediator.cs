using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using ReTrak.Api;
using ReTrak.Helpers;
using ReTrak.Model;

namespace ReTrak
{
    /// <summary>
    /// Listens to playback and library events of the server and passes them on to ReTrak.
    /// </summary>
    public class ServerMediator : IServerEntryPoint
    {
        // ReTrak records a play when an item is stopped at or beyond this point
        private const float WatchedThreshold = 80f;

        // How long progress reports of a stopped item count as late rather than as a new playback
        private static readonly TimeSpan _stoppedGracePeriod = TimeSpan.FromSeconds(15);

        private readonly ISessionManager _sessionManager;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;
        private readonly LibraryManagerEventsHelper _libraryManagerEventsHelper;
        private readonly ConcurrentDictionary<(Guid UserId, Guid ItemId), PlaybackState> _playbackState = new ConcurrentDictionary<(Guid UserId, Guid ItemId), PlaybackState>();

        public ServerMediator(IJsonSerializer jsonSerializer, ISessionManager sessionManager, ILibraryManager libraryManager, IUserManager userManager, ILogManager logger, IHttpClient httpClient, IServerApplicationHost appHost, IFileSystem fileSystem)
        {
            _sessionManager = sessionManager;
            _libraryManager = libraryManager;
            _logger = logger.GetLogger("ReTrak");

            _retrakApi = new ReTrakApi(jsonSerializer, _logger, httpClient, appHost, fileSystem);
            _libraryManagerEventsHelper = new LibraryManagerEventsHelper(_logger, _retrakApi, userManager);
        }

        public void Run()
        {
            _sessionManager.PlaybackStart += KernelPlaybackStart;
            _sessionManager.PlaybackProgress += KernelPlaybackProgress;
            _sessionManager.PlaybackStopped += KernelPlaybackStopped;
            _libraryManager.ItemAdded += LibraryManagerItemAdded;
            _libraryManager.ItemRemoved += LibraryManagerItemRemoved;
        }

        public void Dispose()
        {
            _sessionManager.PlaybackStart -= KernelPlaybackStart;
            _sessionManager.PlaybackProgress -= KernelPlaybackProgress;
            _sessionManager.PlaybackStopped -= KernelPlaybackStopped;
            _libraryManager.ItemAdded -= LibraryManagerItemAdded;
            _libraryManager.ItemRemoved -= LibraryManagerItemRemoved;
            _libraryManagerEventsHelper.Dispose();
        }

        private void LibraryManagerItemRemoved(object sender, ItemChangeEventArgs e) => QueueLibraryChange(e, EventType.Remove);

        private void LibraryManagerItemAdded(object sender, ItemChangeEventArgs e) => QueueLibraryChange(e, EventType.Add);

        private void QueueLibraryChange(ItemChangeEventArgs e, EventType eventType)
        {
            var item = e.Item;
            if ((item is Movie || item is Episode || item is Series) && item.LocationType != LocationType.Virtual)
            {
                _libraryManagerEventsHelper.QueueItem(item, e.Parent, eventType);
            }
        }

        private async void KernelPlaybackStart(object sender, PlaybackProgressEventArgs e)
            => await HandlePlaybackEvent(e, (video, user, retrakUser) => OnPlaybackStart(video, user, retrakUser, e)).ConfigureAwait(false);

        private async void KernelPlaybackProgress(object sender, PlaybackProgressEventArgs e)
            => await HandlePlaybackEvent(e, (video, user, retrakUser) => OnPlaybackProgress(video, user, retrakUser, e)).ConfigureAwait(false);

        private async void KernelPlaybackStopped(object sender, PlaybackStopEventArgs e)
            => await HandlePlaybackEvent(e, (video, user, retrakUser) => OnPlaybackStopped(video, user, retrakUser, e)).ConfigureAwait(false);

        /// <summary>
        /// Runs a handler for every user of a playback event who has a ReTrak account.
        /// Never throws, as the callers are async void and an escaping exception would take the server down.
        /// </summary>
        private async Task HandlePlaybackEvent(PlaybackProgressEventArgs e, Func<Video, User, ReTrakUser, Task> handler)
        {
            if (e.Users == null || !(e.Item is Video video) || !(video is Movie || video is Episode))
            {
                return;
            }

            // Not one after the other, so that the state of a user doesn't wait for the request of another
            await Task.WhenAll(e.Users.ToArray().Select(async user =>
            {
                try
                {
                    var retrakUser = UserHelper.GetReTrakUser(user);
                    if (retrakUser != null && _retrakApi.CanSync(video, retrakUser))
                    {
                        await handler(video, user, retrakUser).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("Error sending playback status of user {0} to ReTrak", ex, user?.Name);
                }
            })).ConfigureAwait(false);
        }

        private Task OnPlaybackStart(Video video, User user, ReTrakUser retrakUser, PlaybackProgressEventArgs e)
        {
            RemoveStoppedStates();

            // Set before sending, as progress is reported while the request is still running
            _playbackState[(user.Id, video.Id)] = new PlaybackState
            {
                IsPaused = e.IsPaused,
                PlaybackPositionTicks = e.PlaybackPositionTicks ?? 0L
            };

            return SendStatusUpdate(video, e.IsPaused ? MediaStatus.Paused : MediaStatus.Watching, retrakUser, GetProgressPercent(video.RunTimeTicks, e.PlaybackPositionTicks));
        }

        private Task OnPlaybackProgress(Video video, User user, ReTrakUser retrakUser, PlaybackProgressEventArgs e)
        {
            if (!_playbackState.TryGetValue((user.Id, video.Id), out var state) || state.IsStopped)
            {
                // A late report must not start the item again after it was stopped
                return state != null && DateTime.UtcNow - state.PlaybackTime < _stoppedGracePeriod
                    ? Task.CompletedTask
                    : OnPlaybackStart(video, user, retrakUser, e);
            }

            var now = DateTime.UtcNow;
            var playbackPositionTicks = e.PlaybackPositionTicks ?? 0L;
            var elapsedSeconds = (now - state.PlaybackTime).TotalSeconds;
            var playedSeconds = TimeSpan.FromTicks(playbackPositionTicks - state.PlaybackPositionTicks).TotalSeconds;
            var playbackSkipped = playedSeconds < -10 || playedSeconds > elapsedSeconds + 10;
            var pauseChanged = e.IsPaused != state.IsPaused;

            state.PlaybackPositionTicks = playbackPositionTicks;
            state.PlaybackTime = now;
            state.IsPaused = e.IsPaused;

            return pauseChanged || playbackSkipped
                ? SendStatusUpdate(video, e.IsPaused ? MediaStatus.Paused : MediaStatus.Watching, retrakUser, GetProgressPercent(video.RunTimeTicks, playbackPositionTicks))
                : Task.CompletedTask;
        }

        private Task OnPlaybackStopped(Video video, User user, ReTrakUser retrakUser, PlaybackStopEventArgs e)
        {
            // Set before sending, so that late progress reports are recognized
            _playbackState[(user.Id, video.Id)] = new PlaybackState { IsStopped = true };

            var progressPercent = e.PlayedToCompletion ? 100f : GetProgressPercent(video.RunTimeTicks, e.PlaybackPositionTicks);
            return SendStatusUpdate(video, progressPercent >= WatchedThreshold ? MediaStatus.Stop : MediaStatus.Paused, retrakUser, progressPercent);
        }

        private void RemoveStoppedStates()
        {
            foreach (var entry in _playbackState)
            {
                if (entry.Value.IsStopped && DateTime.UtcNow - entry.Value.PlaybackTime >= _stoppedGracePeriod)
                {
                    _playbackState.TryRemove(entry.Key, out _);
                }
            }
        }

        /// <summary>
        /// Gets the progress within the 0 to 100 range that ReTrak accepts.
        /// </summary>
        internal static float GetProgressPercent(long? runTimeTicks, long? positionTicks)
        {
            return runTimeTicks > 0
                ? Math.Min(100f, Math.Max(0f, (float)(positionTicks ?? 0L) / runTimeTicks.Value * 100f))
                : 0f;
        }

        private Task SendStatusUpdate(Video video, MediaStatus status, ReTrakUser retrakUser, float progressPercent)
        {
            _logger.Debug("Sending playback status {0} ({1}%) of {2} to ReTrak", status, progressPercent, video.Name);
            return video is Movie movie
                ? _retrakApi.SendMovieStatusUpdateAsync(movie, status, retrakUser, progressPercent, CancellationToken.None)
                : _retrakApi.SendEpisodeStatusUpdateAsync((Episode)video, status, retrakUser, progressPercent, CancellationToken.None);
        }
    }
}
