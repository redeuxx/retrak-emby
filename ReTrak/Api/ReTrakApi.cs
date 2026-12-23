using System;
using System.Linq;
using System.Threading;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Scrobble;
using ReTrak.Api.DataContracts.Sync;
using ReTrak.Helpers;
using ReTrak.Model;
using MediaBrowser.Model.Entities;
using ReTrakMovieCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakMovieCollected;
using ReTrakEpisodeCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakEpisodeCollected;
using ReTrakShowCollected = ReTrak.Api.DataContracts.Sync.Collection.ReTrakShowCollected;
using MediaBrowser.Model.IO;

namespace ReTrak.Api
{
    /// <summary>
    /// 
    /// </summary>
    public class ReTrakApi
    {
        private readonly IJsonSerializer _jsonSerializer;
        private readonly ILogger _logger;
        private readonly IHttpClient _httpClient;
        private readonly IServerApplicationHost _appHost;
        private readonly IFileSystem _fileSystem;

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
        /// <param name="item">
        /// Item to check.
        /// </param>
        /// <param name="retrakUser">
        /// The retrak user to check for.
        /// </param>
        /// <returns>
        /// <see cref="bool"/> indicates if it's possible/allowed to sync this item.
        /// </returns>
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

            if (item is Movie movie)
            {
                return !string.IsNullOrEmpty(movie.GetProviderId(MetadataProviders.Imdb)) ||
                    !string.IsNullOrEmpty(movie.GetProviderId(MetadataProviders.Tmdb));
            }

            if (item is Episode episode && episode.Series != null && !episode.IsMissingEpisode && (episode.IndexNumber.HasValue || !string.IsNullOrEmpty(episode.GetProviderId(MetadataProviders.Tvdb))))
            {
                var series = episode.Series;

                return !string.IsNullOrEmpty(series.GetProviderId(MetadataProviders.Imdb)) ||
                    !string.IsNullOrEmpty(series.GetProviderId(MetadataProviders.Tvdb));
            }

            if (item is Series show)
            {

                return !string.IsNullOrEmpty(show.GetProviderId(MetadataProviders.Imdb)) ||
                       !string.IsNullOrEmpty(show.GetProviderId(MetadataProviders.Tvdb)) ||
                       !string.IsNullOrEmpty(show.GetProviderId(MetadataProviders.Tmdb)) ||
                       !string.IsNullOrEmpty(show.GetProviderId(MetadataProviders.TvRage));
            }


            return false;
        }

        /// <summary>
        /// Report to retrak.tv that a movie is being watched, or has been watched.
        /// </summary>
        /// <param name="movie">The movie being watched/scrobbled</param>
        /// <param name="mediaStatus">MediaStatus enum dictating whether item is being watched or scrobbled</param>
        /// <param name="retrakUser">The user that watching the current movie</param>
        /// <param name="progressPercent"></param>
        /// <returns>A standard ReTrakResponse Data Contract</returns>
        public async Task<ReTrakScrobbleResponse> SendMovieStatusUpdateAsync(Movie movie, MediaStatus mediaStatus, ReTrakUser retrakUser, float progressPercent, CancellationToken cancellationToken)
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
                    ids = new ReTrakMovieId
                    {
                        imdb = movie.GetProviderId(MetadataProviders.Imdb),
                        tmdb = movie.GetProviderId(MetadataProviders.Tmdb).ConvertToInt()
                    }
                }
            };

            string url;
            switch (mediaStatus)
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

            using (var response = await PostToReTrak(url, movieData, cancellationToken, retrakUser).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<ReTrakScrobbleResponse>(response).ConfigureAwait(false);
            }
        }


        /// <summary>
        /// Reports to retrak.tv that an episode is being watched. Or that Episode(s) have been watched.
        /// </summary>
        /// <param name="episode">The episode being watched</param>
        /// <param name="status">Enum indicating whether an episode is being watched or scrobbled</param>
        /// <param name="retrakUser">The user that's watching the episode</param>
        /// <param name="progressPercent"></param>
        /// <returns>A List of standard ReTrakResponse Data Contracts</returns>
        public async Task<List<ReTrakScrobbleResponse>> SendEpisodeStatusUpdateAsync(Episode episode, MediaStatus status, ReTrakUser retrakUser, float progressPercent, CancellationToken cancellationToken)
        {
            var episodeDatas = new List<ReTrakScrobbleEpisode>();
            var tvDbId = episode.GetProviderId(MetadataProviders.Tvdb);

            if (!string.IsNullOrEmpty(tvDbId) && (!episode.IndexNumber.HasValue || !episode.IndexNumberEnd.HasValue || episode.IndexNumberEnd <= episode.IndexNumber))
            {
                episodeDatas.Add(new ReTrakScrobbleEpisode
                {
                    app_date = DateTimeOffset.Now.Date.ToString("yyyy-MM-dd"),
                    app_version = _appHost.ApplicationVersion.ToString(),
                    progress = progressPercent,
                    episode = new ReTrakEpisode
                    {
                        season = episode.GetSeasonNumber(),
                        number = episode.IndexNumber,
                        ids = new ReTrakEpisodeId
                        {
                            tmdb = episode.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                            tvdb = tvDbId.ConvertToInt()
                        },
                    },
                    show = new ReTrakShow
                    {
                        title = episode.Series.Name,
                        year = episode.Series.ProductionYear,
                        ids = new ReTrakShowId
                        {
                            tmdb = episode.Series.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                            tvdb = episode.Series.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                            imdb = episode.Series.GetProviderId(MetadataProviders.Imdb),
                            tvrage = episode.Series.GetProviderId(MetadataProviders.TvRage).ConvertToInt()
                        }
                    }
                });
            }
            else if (episode.IndexNumber.HasValue)
            {
                var indexNumber = episode.IndexNumber.Value;
                var finalNumber = (episode.IndexNumberEnd ?? episode.IndexNumber).Value;

                for (var number = indexNumber; number <= finalNumber; number++)
                {
                    episodeDatas.Add(new ReTrakScrobbleEpisode
                    {
                        app_date = DateTimeOffset.Now.Date.ToString("yyyy-MM-dd"),
                        app_version = _appHost.ApplicationVersion.ToString(),
                        progress = progressPercent,
                        episode = new ReTrakEpisode
                        {
                            season = episode.GetSeasonNumber(),
                            number = number
                        },
                        show = new ReTrakShow
                        {
                            title = episode.Series.Name,
                            year = episode.Series.ProductionYear,
                            ids = new ReTrakShowId
                            {
                                tmdb = episode.Series.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                                tvdb = episode.Series.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                                imdb = episode.Series.GetProviderId(MetadataProviders.Imdb),
                                tvrage = episode.Series.GetProviderId(MetadataProviders.TvRage).ConvertToInt()
                            }
                        }
                    });
                }
            }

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
            var responses = new List<ReTrakScrobbleResponse>();
            foreach (var retrakScrobbleEpisode in episodeDatas)
            {
                using (var response = await PostToReTrak(url, retrakScrobbleEpisode, cancellationToken, retrakUser).ConfigureAwait(false))
                {
                    responses.Add(await _jsonSerializer.DeserializeFromStreamAsync<ReTrakScrobbleResponse>(response).ConfigureAwait(false));
                }
            }
            return responses;
        }

        /// <summary>
        /// Add or remove a list of movies to/from the users retrak.tv library
        /// </summary>
        /// <param name="movies">The movies to add</param>
        /// <param name="retrakUser">The user who's library is being updated</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="eventType"></param>
        /// <returns>Task{ReTrakResponseDataContract}.</returns>
        public async Task<IEnumerable<ReTrakSyncResponse>> SendCollectionRemovalsAsync(List<ReTrakMovie> movies, ReTrakUser retrakUser,
            CancellationToken cancellationToken)
        {
            if (movies == null)
                throw new ArgumentNullException("movies");
            if (retrakUser == null)
                throw new ArgumentNullException("retrakUser");

            var responses = new List<ReTrakSyncResponse>();
            var chunks = movies.ToChunks(100);
            foreach (var chunk in chunks)
            {
                var data = new ReTrakSyncUncollected
                {
                    movies = chunk.ToList()
                };
                using (var response = await PostToReTrak(ReTrakUris.SyncCollectionRemove, data, cancellationToken, retrakUser).ConfigureAwait(false))
                {
                    responses.Add(await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false));
                }
            }
            return responses;
        }

        /// <summary>
        /// Add or remove a list of movies to/from the users retrak.tv library
        /// </summary>
        /// <param name="movies">The movies to add</param>
        /// <param name="retrakUser">The user who's library is being updated</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="eventType"></param>
        /// <returns>Task{ReTrakResponseDataContract}.</returns>
        public async Task<IEnumerable<ReTrakSyncResponse>> SendLibraryUpdateAsync(List<Movie> movies, ReTrakUser retrakUser,
            CancellationToken cancellationToken, EventType eventType)
        {
            if (movies == null)
                throw new ArgumentNullException("movies");
            if (retrakUser == null)
                throw new ArgumentNullException("retrakUser");

            if (eventType == EventType.Update) return null;

            var moviesPayload = movies.Select(m =>
            {
                var audioStream = m.GetMediaStreams().FirstOrDefault(x => x.Type == MediaStreamType.Audio);
                var retrakMovieCollected = new ReTrakMovieCollected
                {
                    collected_at = m.DateCreated.ToISO8601(),
                    title = m.Name,
                    year = m.ProductionYear,
                    ids = new ReTrakMovieId
                    {
                        imdb = m.GetProviderId(MetadataProviders.Imdb),
                        tmdb = m.GetProviderId(MetadataProviders.Tmdb).ConvertToInt()
                    }
                };
                if (retrakUser.ExportMediaInfo)
                {
                    //retrakMovieCollected.Is3D = m.Is3D;
                    retrakMovieCollected.audio_channels = audioStream.GetAudioChannels();
                    retrakMovieCollected.audio = audioStream.GetCodecRepresetation();
                    retrakMovieCollected.resolution = m.GetDefaultVideoStream().GetResolution();
                }
                return retrakMovieCollected;
            }).ToList();
            var url = eventType == EventType.Add ? ReTrakUris.SyncCollectionAdd : ReTrakUris.SyncCollectionRemove;

            var responses = new List<ReTrakSyncResponse>();
            var chunks = moviesPayload.ToChunks(100);
            foreach (var chunk in chunks)
            {
                var data = new ReTrakSyncCollected
                {
                    movies = chunk.ToList()
                };
                using (var response = await PostToReTrak(url, data, cancellationToken, retrakUser).ConfigureAwait(false))
                {
                    responses.Add(await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false));
                }
            }
            return responses;
        }

        public async Task<List<ReTrakSyncResponse>> SendLibraryRemovalsAsync(List<ReTrakShowCollected> uncollectedEpisodes, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            if (uncollectedEpisodes == null)
                throw new ArgumentNullException(nameof(uncollectedEpisodes));

            if (retrakUser == null)
                throw new ArgumentNullException(nameof(retrakUser));

            var responses = new List<ReTrakSyncResponse>();
            var chunks = uncollectedEpisodes.ToChunks(100);
            foreach (var chunk in chunks)
            {
                var data = new ReTrakSyncUncollected
                {
                    shows = chunk.ToList()
                };

                var url = ReTrakUris.SyncCollectionRemove;

                using (var response = await PostToReTrak(url, data, cancellationToken, retrakUser).ConfigureAwait(false))
                {
                    responses.Add(await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false));
                }
            }

            return responses;
        }

        /// <summary>
        /// Add or remove a list of Episodes to/from the users retrak.tv library
        /// </summary>
        /// <param name="episodes">The episodes to add</param>
        /// <param name="retrakUser">The user who's library is being updated</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="eventType"></param>
        /// <returns>Task{ReTrakResponseDataContract}.</returns>
        public async Task<IEnumerable<ReTrakSyncResponse>> SendLibraryUpdateAsync(IReadOnlyList<Episode> episodes,
            ReTrakUser retrakUser, CancellationToken cancellationToken, EventType eventType)
        {
            if (episodes == null)
                throw new ArgumentNullException("episodes");

            if (retrakUser == null)
                throw new ArgumentNullException("retrakUser");

            if (eventType == EventType.Update) return null;
            var responses = new List<ReTrakSyncResponse>();
            var chunks = episodes.ToChunks(100);
            foreach (var chunk in chunks)
            {
                responses.Add(await SendLibraryUpdateInternalAsync(chunk.ToList(), retrakUser, cancellationToken, eventType).ConfigureAwait(false));
            }
            return responses;
        }

        private async Task<ReTrakSyncResponse> SendLibraryUpdateInternalAsync(IEnumerable<Episode> episodes,
            ReTrakUser retrakUser, CancellationToken cancellationToken, EventType eventType)
        {
            var episodesPayload = new List<ReTrakEpisodeCollected>();
            var showPayload = new List<ReTrakShowCollected>();
            foreach (Episode episode in episodes)
            {
                var audioStream = episode.GetMediaStreams().FirstOrDefault(x => x.Type == MediaStreamType.Audio);
                var tvDbId = episode.GetProviderId(MetadataProviders.Tvdb);

                if (!string.IsNullOrEmpty(tvDbId) &&
                    (!episode.IndexNumber.HasValue || !episode.IndexNumberEnd.HasValue ||
                     episode.IndexNumberEnd <= episode.IndexNumber))
                {
                    var retrakEpisodeCollected = new ReTrakEpisodeCollected
                    {
                        collected_at = episode.DateCreated.ToISO8601(),
                        ids = new ReTrakEpisodeId
                        {
                            tvdb = tvDbId.ConvertToInt()
                        }
                    };
                    if (retrakUser.ExportMediaInfo)
                    {
                        //retrakEpisodeCollected.Is3D = episode.Is3D;
                        retrakEpisodeCollected.audio_channels = audioStream.GetAudioChannels();
                        retrakEpisodeCollected.audio = audioStream.GetCodecRepresetation();
                        retrakEpisodeCollected.resolution = episode.GetDefaultVideoStream().GetResolution();
                    }
                    episodesPayload.Add(retrakEpisodeCollected);
                }
                else if (episode.IndexNumber.HasValue)
                {
                    var indexNumber = episode.IndexNumber.Value;
                    var finalNumber = (episode.IndexNumberEnd ?? episode.IndexNumber).Value;
                    var syncShow =
                        showPayload.FirstOrDefault(
                            sre =>
                                sre.ids != null &&
                                sre.ids.tvdb == episode.Series.GetProviderId(MetadataProviders.Tvdb).ConvertToInt());
                    if (syncShow == null)
                    {
                        syncShow = new ReTrakShowCollected
                        {
                            ids = new ReTrakShowId
                            {
                                tvdb = episode.Series.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                                imdb = episode.Series.GetProviderId(MetadataProviders.Imdb),
                                tvrage = episode.Series.GetProviderId(MetadataProviders.TvRage).ConvertToInt()
                            },
                            seasons = new List<ReTrakShowCollected.ReTrakSeasonCollected>()
                        };
                        showPayload.Add(syncShow);
                    }
                    var syncSeason =
                        syncShow.seasons.FirstOrDefault(ss => ss.number == episode.GetSeasonNumber());
                    if (syncSeason == null)
                    {
                        syncSeason = new ReTrakShowCollected.ReTrakSeasonCollected
                        {
                            number = episode.GetSeasonNumber(),
                            episodes = new List<ReTrakEpisodeCollected>()
                        };
                        syncShow.seasons.Add(syncSeason);
                    }
                    for (var number = indexNumber; number <= finalNumber; number++)
                    {
                        var ids = new ReTrakEpisodeId();

                        if (number == indexNumber)
                        {
                            // Omit this from the rest because then we end up attaching the tvdb of the first episode to the subsequent ones
                            ids.tvdb = tvDbId.ConvertToInt();

                        }
                        var retrakEpisodeCollected = new ReTrakEpisodeCollected
                        {
                            number = number,
                            collected_at = episode.DateCreated.ToISO8601(),
                            ids = ids
                        };
                        if (retrakUser.ExportMediaInfo)
                        {
                            //retrakEpisodeCollected.Is3D = episode.Is3D;
                            retrakEpisodeCollected.audio_channels = audioStream.GetAudioChannels();
                            retrakEpisodeCollected.audio = audioStream.GetCodecRepresetation();
                            retrakEpisodeCollected.resolution = episode.GetDefaultVideoStream().GetResolution();
                        }
                        syncSeason.episodes.Add(retrakEpisodeCollected);
                    }
                }
            }

            var data = new ReTrakSyncCollected
            {
                episodes = episodesPayload.ToList(),
                shows = showPayload.ToList()
            };

            var url = eventType == EventType.Add ? ReTrakUris.SyncCollectionAdd : ReTrakUris.SyncCollectionRemove;
            using (var response = await PostToReTrak(url, data, cancellationToken, retrakUser).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false);
            }
        }



        /// <summary>
        /// Add or remove a Show(Series) to/from the users retrak.tv library
        /// </summary>
        /// <param name="show">The show to remove</param>
        /// <param name="retrakUser">The user who's library is being updated</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <param name="eventType"></param>
        /// <returns>Task{ReTrakResponseDataContract}.</returns>
        public async Task<ReTrakSyncResponse> SendLibraryUpdateAsync(Series show, ReTrakUser retrakUser, CancellationToken cancellationToken, EventType eventType)
        {
            if (show == null)
                throw new ArgumentNullException("show");
            if (retrakUser == null)
                throw new ArgumentNullException("retrakUser");

            if (eventType == EventType.Update) return null;

            var showPayload = new List<ReTrakShowCollected>
            {
                new ReTrakShowCollected
                {
                    title = show.Name,
                    year = show.ProductionYear,
                    ids = new ReTrakShowId
                    {
                        tvdb = show.GetProviderId(MetadataProviders.Tvdb).ConvertToInt(),
                        imdb = show.GetProviderId(MetadataProviders.Imdb),
                        tvrage = show.GetProviderId(MetadataProviders.TvRage).ConvertToInt()
                    },
                }
            };

            var data = new ReTrakSyncCollected
            {
                shows = showPayload.ToList()
            };

            var url = eventType == EventType.Add ? ReTrakUris.SyncCollectionAdd : ReTrakUris.SyncCollectionRemove;
            using (var response = await PostToReTrak(url, data, cancellationToken, retrakUser).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<ReTrakSyncResponse>(response).ConfigureAwait(false);
            }
        }



        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Watched.ReTrakMovieWatched>> SendGetAllWatchedMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.WatchedMovies, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Watched.ReTrakMovieWatched>>(response).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Watched.ReTrakShowWatched>> SendGetWatchedShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.WatchedShows, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Watched.ReTrakShowWatched>>(response).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Collection.ReTrakMovieCollected>> SendGetAllCollectedMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.CollectedMovies, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Collection.ReTrakMovieCollected>>(response).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Collection.ReTrakShowCollected>> SendGetCollectedShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.CollectedShows, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Collection.ReTrakShowCollected>>(response).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Playback.ReTrakPlaybackMovie>> SendGetPlaybackMoviesRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.PlaybackMovies, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Playback.ReTrakPlaybackMovie>>(response).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="retrakUser"></param>
        /// <returns></returns>
        public async Task<List<DataContracts.Users.Playback.ReTrakPlaybackEpisode>> SendGetPlaybackShowsRequest(ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            using (var response = await GetFromReTrak(ReTrakUris.PlaybackShows, retrakUser, cancellationToken).ConfigureAwait(false))
            {
                return await _jsonSerializer.DeserializeFromStreamAsync<List<DataContracts.Users.Playback.ReTrakPlaybackEpisode>>(response).ConfigureAwait(false);
            }
        }

        private Task<Stream> GetFromReTrak(string url, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            return GetFromReTrak(url, cancellationToken, retrakUser);
        }

        private async Task<Stream> GetFromReTrak(string url, CancellationToken cancellationToken, ReTrakUser retrakUser)
        {
            var options = GetHttpRequestOptions();
            options.Url = url;
            options.CancellationToken = cancellationToken;

            if (retrakUser != null)
            {
                await SetRequestHeaders(options, retrakUser, cancellationToken).ConfigureAwait(false);
            }

            await Plugin.Instance.ReTrakResourcePool.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                return await Retry(async () => await _httpClient.Get(options).ConfigureAwait(false)).ConfigureAwait(false);
            }
            finally
            {
                Plugin.Instance.ReTrakResourcePool.Release();
            }
        }

        /// <summary>
        ///     Posts data to url, authenticating with <see cref="ReTrakUser"/>.
        /// </summary>
        /// <param name="retrakUser">If null, authentication headers not added.</param>
        private async Task<Stream> PostToReTrak(string url, object data, CancellationToken cancellationToken,
            ReTrakUser retrakUser)
        {
            var requestContent = data == null ? string.Empty : _jsonSerializer.SerializeToString(data);
            if (retrakUser != null && retrakUser.ExtraLogging) _logger.Debug("POST " + requestContent);
            var options = GetHttpRequestOptions();
            options.Url = url;
            options.CancellationToken = cancellationToken;
            options.RequestContent = requestContent.AsMemory();

            if (retrakUser != null)
            {
                await SetRequestHeaders(options, retrakUser, cancellationToken).ConfigureAwait(false);
            }

            await Plugin.Instance.ReTrakResourcePool.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                var retryResponse = await Retry(async () => await _httpClient.Post(options).ConfigureAwait(false)).ConfigureAwait(false);
                return retryResponse.Content;
            }
            finally
            {
                Plugin.Instance.ReTrakResourcePool.Release();
            }
        }

        private async Task<T> Retry<T>(Func<Task<T>> function)
        {
            try
            {
                return await function().ConfigureAwait(false);
            }
            catch { }
            await Task.Delay(500).ConfigureAwait(false);
            try
            {
                return await function().ConfigureAwait(false);
            }
            catch { }
            await Task.Delay(500).ConfigureAwait(false);
            return await function().ConfigureAwait(false);
        }

        private HttpRequestOptions GetHttpRequestOptions()
        {
            var options = new HttpRequestOptions
            {
                RequestContentType = "application/json",
                TimeoutMs = 120000,
                LogErrorResponseBody = false,
                LogRequest = true,
                BufferContent = false,
                EnableHttpCompression = false,
                EnableKeepAlive = false
            };
            return options;
        }

        private Task SetRequestHeaders(HttpRequestOptions options, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrEmpty(retrakUser.AccessToken))
            {
                options.RequestHeaders.Add("Authorization", "Bearer " + retrakUser.AccessToken);
            }
            return Task.CompletedTask;
        }
    }
}
