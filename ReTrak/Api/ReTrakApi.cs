using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Serialization;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Scrobble;
using ReTrak.Api.DataContracts.Sync;
using ReTrak.Api.DataContracts.Users.Playback;
using ReTrak.Api.DataContracts.Users.Watched;
using ReTrak.Helpers;
using ReTrak.Model;
using ReTrakEpisodeCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakEpisodeCollected;
using ReTrakMovieCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakMovieCollected;
using ReTrakShowCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakShowCollected;

namespace ReTrak.Api
{
    /// <summary>
    /// Client for the ReTrak API.
    /// </summary>
    public class ReTrakApi
    {
        private const int ChunkSize = 100;
        private const int MaxAttempts = 3;

        // Emby refuses to contact a host for 30 seconds after a failed connection or a timeout,
        // so an earlier retry fails without being sent
        private static readonly TimeSpan _blockedHostDelay = TimeSpan.FromSeconds(31);
        private static readonly TimeSpan _serverErrorDelay = TimeSpan.FromSeconds(2);

        private readonly IJsonSerializer _jsonSerializer;
        private readonly ILogger _logger;
        private readonly IHttpClient _httpClient;
        private readonly IServerApplicationHost _appHost;
        private readonly IFileSystem _fileSystem;
        private readonly ConcurrentDictionary<string, long> _latestScrobble = new ConcurrentDictionary<string, long>();

        public ReTrakApi(IJsonSerializer jsonSerializer, ILogger logger, IHttpClient httpClient,
            IServerApplicationHost appHost, IFileSystem fileSystem)
        {
            _httpClient = httpClient;
            _appHost = appHost;
            _fileSystem = fileSystem;
            _jsonSerializer = jsonSerializer;
            _logger = logger;
        }

        /// <summary>
        /// Checks whether it's possible/allowed to sync a <see cref="BaseItem"/> for a <see cref="ReTrakUser"/>.
        /// </summary>
        public bool CanSync(BaseItem item, ReTrakUser retrakUser)
        {
            if (item.Path == null || item.LocationType == LocationType.Virtual)
            {
                return false;
            }

            if (retrakUser.LocationsExcluded != null && retrakUser.LocationsExcluded.Any(s => _fileSystem.ContainsSubPath(s.AsSpan(), item.Path.AsSpan())))
            {
                return false;
            }

            if (item is Movie)
            {
                return !string.IsNullOrEmpty(item.GetProviderId(MetadataProviders.Imdb)) ||
                    !string.IsNullOrEmpty(item.GetProviderId(MetadataProviders.Tmdb));
            }

            if (item is Episode episode)
            {
                return !episode.IsMissingEpisode
                    && (episode.IndexNumber.HasValue || HasTvIds(episode))
                    && episode.Series is Series series
                    && HasTvIds(series);
            }

            return item is Series && HasTvIds(item);
        }

        private static bool HasTvIds(BaseItem item)
        {
            return !string.IsNullOrEmpty(item.GetProviderId(MetadataProviders.Tmdb)) ||
                !string.IsNullOrEmpty(item.GetProviderId(MetadataProviders.Tvdb)) ||
                !string.IsNullOrEmpty(item.GetProviderId(MetadataProviders.Imdb));
        }

        /// <summary>
        /// Report to ReTrak that a movie is being watched, or has been watched.
        /// </summary>
        public Task SendMovieStatusUpdateAsync(Movie movie, MediaStatus mediaStatus, ReTrakUser retrakUser, float progressPercent, CancellationToken cancellationToken)
        {
            var movieData = new ReTrakScrobbleMovie
            {
                app_date = DateTimeOffset.Now.Date.ToString("yyyy-MM-dd"),
                app_version = _appHost.ApplicationVersion.ToString(),
                progress = progressPercent,
                movie = new ReTrakMovie
                {
                    title = movie.Name,
                    year = movie.ProductionYear,
                    ids = GetMovieIds(movie)
                }
            };

            return PostScrobble(mediaStatus, movieData, retrakUser, GetOutdatedCheck(mediaStatus, retrakUser), cancellationToken);
        }

        /// <summary>
        /// Report to ReTrak that an episode is being watched, or that the episode(s) of a file have been watched.
        /// </summary>
        public async Task SendEpisodeStatusUpdateAsync(Episode episode, MediaStatus status, ReTrakUser retrakUser, float progressPercent, CancellationToken cancellationToken)
        {
            var series = episode.Series;
            var isOutdated = GetOutdatedCheck(status, retrakUser);
            ExceptionDispatchInfo failure = null;
            foreach (var retrakEpisode in GetEpisodes(episode))
            {
                var episodeData = new ReTrakScrobbleEpisode
                {
                    app_date = DateTimeOffset.Now.Date.ToString("yyyy-MM-dd"),
                    app_version = _appHost.ApplicationVersion.ToString(),
                    progress = progressPercent,
                    episode = retrakEpisode,
                    show = new ReTrakShow
                    {
                        title = series.Name,
                        year = series.ProductionYear,
                        ids = GetShowIds(series)
                    }
                };

                try
                {
                    await PostScrobble(status, episodeData, retrakUser, isOutdated, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // The other episodes of the file still count
                    failure = failure ?? ExceptionDispatchInfo.Capture(ex);
                }
            }

            failure?.Throw();
        }

        /// <summary>
        /// Registers a playback event, and gets a check for whether a later one of the user replaced it.
        /// After an outage only the latest start or pause still matters, while every stop is a play.
        /// </summary>
        /// <remarks>Call it once per event, as a file with several episodes takes several requests.</remarks>
        internal Func<bool> GetOutdatedCheck(MediaStatus status, ReTrakUser retrakUser)
        {
            var number = _latestScrobble.AddOrUpdate(retrakUser.LinkedMbUserId, 1, (_, latest) => latest + 1);
            return () => status != MediaStatus.Stop && _latestScrobble[retrakUser.LinkedMbUserId] != number;
        }

        private async Task PostScrobble(MediaStatus status, object data, ReTrakUser retrakUser, Func<bool> isOutdated, CancellationToken cancellationToken)
        {
            string url;
            switch (status)
            {
                case MediaStatus.Watching:
                    url = ReTrakUris.ScrobbleStart;
                    break;
                case MediaStatus.Paused:
                    url = ReTrakUris.ScrobblePause;
                    break;
                default:
                    url = ReTrakUris.ScrobbleStop;
                    break;
            }

            // A stop records a play each time it arrives, so it must not be sent twice
            using (await PostToReTrak(url, data, retrakUser, status != MediaStatus.Stop, cancellationToken, isOutdated).ConfigureAwait(false))
            {
            }
        }

        /// <summary>
        /// Remove movies from the user's ReTrak collection.
        /// </summary>
        public async Task<List<ReTrakSyncResponse>> SendCollectionRemovalsAsync(List<ReTrakMovie> movies, ReTrakUser retrakUser,
            CancellationToken cancellationToken)
        {
            var responses = new List<ReTrakSyncResponse>();
            foreach (var chunk in movies.ToChunks(ChunkSize))
            {
                var data = new ReTrakSyncUncollected { movies = chunk };
                responses.Add(await PostCollection(ReTrakUris.SyncCollectionRemove, data, retrakUser, cancellationToken).ConfigureAwait(false));
            }

            return responses;
        }

        /// <summary>
        /// Remove episodes, grouped by show, from the user's ReTrak collection.
        /// </summary>
        public async Task<List<ReTrakSyncResponse>> SendLibraryRemovalsAsync(List<ReTrakShowCollected> uncollectedEpisodes, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var responses = new List<ReTrakSyncResponse>();
            foreach (var chunk in uncollectedEpisodes.ToChunks(ChunkSize))
            {
                var data = new ReTrakSyncUncollected { shows = chunk };
                responses.Add(await PostCollection(ReTrakUris.SyncCollectionRemove, data, retrakUser, cancellationToken).ConfigureAwait(false));
            }

            return responses;
        }

        /// <summary>
        /// Add movies to, or remove them from, the user's ReTrak collection.
        /// </summary>
        public async Task<List<ReTrakSyncResponse>> SendLibraryUpdateAsync(List<Movie> movies, ReTrakUser retrakUser,
            CancellationToken cancellationToken, EventType eventType)
        {
            var responses = new List<ReTrakSyncResponse>();
            foreach (var chunk in movies.ToChunks(ChunkSize))
            {
                var data = new ReTrakSyncCollected
                {
                    movies = chunk.Select(movie => GetCollectedMovie(movie, retrakUser)).ToList()
                };
                responses.Add(await PostCollection(GetCollectionUrl(eventType), data, retrakUser, cancellationToken).ConfigureAwait(false));
            }

            return responses;
        }

        /// <summary>
        /// Add episodes to, or remove them from, the user's ReTrak collection.
        /// </summary>
        public async Task<List<ReTrakSyncResponse>> SendLibraryUpdateAsync(List<Episode> episodes,
            ReTrakUser retrakUser, CancellationToken cancellationToken, EventType eventType)
        {
            var responses = new List<ReTrakSyncResponse>();
            foreach (var chunk in episodes.ToChunks(ChunkSize))
            {
                var data = GetCollectedEpisodes(chunk, retrakUser);
                responses.Add(await PostCollection(GetCollectionUrl(eventType), data, retrakUser, cancellationToken).ConfigureAwait(false));
            }

            return responses;
        }

        /// <summary>
        /// Add a show to, or remove it from, the user's ReTrak collection.
        /// </summary>
        public Task<ReTrakSyncResponse> SendLibraryUpdateAsync(Series show, ReTrakUser retrakUser, CancellationToken cancellationToken, EventType eventType)
        {
            var data = new ReTrakSyncCollected
            {
                shows = new List<ReTrakShowCollected>
                {
                    new ReTrakShowCollected
                    {
                        title = show.Name,
                        year = show.ProductionYear,
                        ids = GetShowIds(show)
                    }
                }
            };

            return PostCollection(GetCollectionUrl(eventType), data, retrakUser, cancellationToken);
        }

        private static string GetCollectionUrl(EventType eventType)
        {
            return eventType == EventType.Add ? ReTrakUris.SyncCollectionAdd : ReTrakUris.SyncCollectionRemove;
        }

        private static ReTrakMovieCollected GetCollectedMovie(Movie movie, ReTrakUser retrakUser)
        {
            var collected = new ReTrakMovieCollected
            {
                collected_at = movie.DateCreated.ToISO8601(),
                title = movie.Name,
                year = movie.ProductionYear,
                ids = GetMovieIds(movie)
            };

            if (retrakUser.ExportMediaInfo)
            {
                var audioStream = movie.GetMediaStreams().FirstOrDefault(x => x.Type == MediaStreamType.Audio);
                collected.audio_channels = audioStream.GetAudioChannels();
                collected.audio = audioStream.GetCodecRepresetation();
                collected.resolution = movie.GetDefaultVideoStream().GetResolution();
            }

            return collected;
        }

        private static ReTrakSyncCollected GetCollectedEpisodes(IEnumerable<Episode> episodes, ReTrakUser retrakUser)
        {
            var unnumbered = new List<ReTrakEpisodeCollected>();
            var shows = new Dictionary<Guid, ReTrakShowCollected>();
            foreach (var episode in episodes)
            {
                string audio = null, audioChannels = null, resolution = null;
                if (retrakUser.ExportMediaInfo)
                {
                    var audioStream = episode.GetMediaStreams().FirstOrDefault(x => x.Type == MediaStreamType.Audio);
                    audio = audioStream.GetCodecRepresetation();
                    audioChannels = audioStream.GetAudioChannels();
                    resolution = episode.GetDefaultVideoStream().GetResolution();
                }

                var collected = GetEpisodes(episode).Select(e => new ReTrakEpisodeCollected
                {
                    number = e.number,
                    ids = e.ids,
                    collected_at = episode.DateCreated.ToISO8601(),
                    audio = audio,
                    audio_channels = audioChannels,
                    resolution = resolution
                });

                if (!episode.IndexNumber.HasValue)
                {
                    unnumbered.AddRange(collected);
                    continue;
                }

                var series = episode.Series;
                if (!shows.TryGetValue(series.Id, out var show))
                {
                    show = new ReTrakShowCollected
                    {
                        title = series.Name,
                        year = series.ProductionYear,
                        ids = GetShowIds(series),
                        seasons = new List<ReTrakShowCollected.ReTrakSeasonCollected>()
                    };
                    shows.Add(series.Id, show);
                }

                var seasonNumber = episode.GetSeasonNumber();
                var season = show.seasons.FirstOrDefault(s => s.number == seasonNumber);
                if (season == null)
                {
                    season = new ReTrakShowCollected.ReTrakSeasonCollected
                    {
                        number = seasonNumber,
                        episodes = new List<ReTrakEpisodeCollected>()
                    };
                    show.seasons.Add(season);
                }

                season.episodes.AddRange(collected);
            }

            return new ReTrakSyncCollected
            {
                episodes = unnumbered,
                shows = shows.Values.ToList()
            };
        }

        /// <summary>
        /// Gets the episodes in a file, which can hold more than one.
        /// </summary>
        private static IEnumerable<ReTrakEpisode> GetEpisodes(Episode episode)
        {
            // The provider ids belong to the first episode only
            yield return new ReTrakEpisode
            {
                season = episode.GetSeasonNumber(),
                number = episode.IndexNumber,
                ids = new ReTrakEpisodeId
                {
                    tmdb = episode.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                    tvdb = episode.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                    imdb = episode.GetProviderId(MetadataProviders.Imdb)
                }
            };

            foreach (var number in episode.GetEpisodeNumbers().Skip(1))
            {
                yield return new ReTrakEpisode { season = episode.GetSeasonNumber(), number = number };
            }
        }

        private static ReTrakMovieId GetMovieIds(Movie movie)
        {
            return new ReTrakMovieId
            {
                imdb = movie.GetProviderId(MetadataProviders.Imdb),
                tmdb = movie.GetProviderId(MetadataProviders.Tmdb).ConvertToInt()
            };
        }

        private static ReTrakShowId GetShowIds(Series series)
        {
            // ReTrak can only look up a show it has not seen before by its TMDB id
            return new ReTrakShowId
            {
                tmdb = series.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                tvdb = series.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                imdb = series.GetProviderId(MetadataProviders.Imdb)
            };
        }

        public Task<List<ReTrakMovieWatched>> SendGetAllWatchedMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<ReTrakMovieWatched>(ReTrakUris.WatchedMovies, retrakUser, cancellationToken);

        public Task<List<ReTrakShowWatched>> SendGetWatchedShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<ReTrakShowWatched>(ReTrakUris.WatchedShows, retrakUser, cancellationToken);

        public Task<List<DataContracts.Users.Collection.ReTrakMovieCollected>> SendGetAllCollectedMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<DataContracts.Users.Collection.ReTrakMovieCollected>(ReTrakUris.CollectedMovies, retrakUser, cancellationToken);

        public Task<List<DataContracts.Users.Collection.ReTrakShowCollected>> SendGetCollectedShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<DataContracts.Users.Collection.ReTrakShowCollected>(ReTrakUris.CollectedShows, retrakUser, cancellationToken);

        public Task<List<ReTrakPlaybackMovie>> SendGetPlaybackMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<ReTrakPlaybackMovie>(ReTrakUris.PlaybackMovies, retrakUser, cancellationToken);

        public Task<List<ReTrakPlaybackEpisode>> SendGetPlaybackShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
            => GetList<ReTrakPlaybackEpisode>(ReTrakUris.PlaybackShows, retrakUser, cancellationToken);

        private async Task<List<T>> GetList<T>(string url, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var options = GetHttpRequestOptions(url, retrakUser, cancellationToken);
            using (var response = await Send(() => _httpClient.Get(options), true, cancellationToken).ConfigureAwait(false))
            {
                // An empty body must not pass for an empty list, as the import would then unwatch everything
                return await _jsonSerializer.DeserializeFromStreamAsync<List<T>>(response).ConfigureAwait(false)
                    ?? throw new InvalidDataException("ReTrak sent an empty response for " + url);
            }
        }

        private async Task<ReTrakSyncResponse> PostCollection(string url, object data, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await PostToReTrak(url, data, retrakUser, true, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false);
            }
        }

        /// <param name="repeatable">Whether ReTrak ends up in the same state when it receives the request twice.</param>
        /// <param name="isOutdated">Checked before each attempt. An outdated request is not sent, and has no response.</param>
        private async Task<Stream> PostToReTrak(string url, object data, ReTrakUser retrakUser, bool repeatable, CancellationToken cancellationToken, Func<bool> isOutdated = null)
        {
            var requestContent = _jsonSerializer.SerializeToString(data);
            if (retrakUser.ExtraLogging)
            {
                _logger.Debug("POST {0} {1}", url, requestContent);
            }

            var options = GetHttpRequestOptions(url, retrakUser, cancellationToken);
            options.RequestContent = requestContent.AsMemory();

            var response = await Send(
                () => isOutdated?.Invoke() == true ? Task.FromResult<HttpResponseInfo>(null) : _httpClient.Post(options),
                repeatable,
                cancellationToken).ConfigureAwait(false);
            return response?.Content;
        }

        /// <summary>
        /// Sends one request at a time, so that updates arrive in order.
        /// </summary>
        private static async Task<T> Send<T>(Func<Task<T>> send, bool repeatable, CancellationToken cancellationToken)
        {
            var pool = Plugin.Instance.ReTrakResourcePool;
            await pool.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                return await Retry(send, repeatable, Task.Delay, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                pool.Release();
            }
        }

        internal static async Task<T> Retry<T>(Func<Task<T>> send, bool repeatable, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken cancellationToken)
        {
            for (var attempt = 1; ; attempt++)
            {
                TimeSpan wait;
                try
                {
                    return await send().ConfigureAwait(false);
                }
                catch (HttpException ex) when (attempt < MaxAttempts && !cancellationToken.IsCancellationRequested && ShouldRetry(ex, repeatable))
                {
                    wait = ex.IsTimedOut || ex.StatusCode == TooManyRequests ? _blockedHostDelay : _serverErrorDelay;
                }

                await delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }

        private const HttpStatusCode TooManyRequests = (HttpStatusCode)429;

        private static bool ShouldRetry(HttpException ex, bool repeatable)
        {
            // ReTrak turned the request down without acting on it
            if (ex.StatusCode == TooManyRequests || ex.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                return true;
            }

            if (ex.StatusCode.HasValue)
            {
                return repeatable && (ex.StatusCode.Value >= HttpStatusCode.InternalServerError || ex.StatusCode == HttpStatusCode.RequestTimeout);
            }

            // Without an inner exception Emby refused to contact the host, and with a socket error
            // directly below the HTTP one the connection was never made. Anything else may have arrived.
            return repeatable || ex.InnerException == null || ex.InnerException.InnerException is SocketException;
        }

        private static HttpRequestOptions GetHttpRequestOptions(string url, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var options = new HttpRequestOptions
            {
                Url = url,
                CancellationToken = cancellationToken,
                RequestContentType = "application/json",
                TimeoutMs = 120000,
                LogErrorResponseBody = false,
                LogRequest = true,
                BufferContent = false,
                EnableHttpCompression = false,
                EnableKeepAlive = false
            };
            options.RequestHeaders.Add("Authorization", "Bearer " + retrakUser.AccessToken);
            return options;
        }
    }
}
