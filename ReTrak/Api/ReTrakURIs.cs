using System;

namespace ReTrak.Api
{
    public static class ReTrakUris
    {
        private static string BaseUrl
        {
            get
            {
                var configUrl = Plugin.Instance?.PluginConfiguration?.ReTrakUrl;
                if (string.IsNullOrWhiteSpace(configUrl))
                {
                    return "https://retrak.tv/api";
                }
                configUrl = configUrl.Trim().TrimEnd('/');
                if (!configUrl.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
                {
                    configUrl += "/api";
                }
                return configUrl;
            }
        }

        #region POST URI's

        public static string SyncCollectionAdd => $"{BaseUrl}/sync/collection";
        public static string SyncCollectionRemove => $"{BaseUrl}/sync/collection/remove";

        public static string ScrobbleStart => $"{BaseUrl}/scrobble/start";
        public static string ScrobblePause => $"{BaseUrl}/scrobble/pause";
        public static string ScrobbleStop => $"{BaseUrl}/scrobble/stop";
        #endregion

        #region GET URI's

        public static string WatchedMovies => $"{BaseUrl}/sync/watched/movies";
        public static string WatchedShows => $"{BaseUrl}/sync/watched/shows";
        public static string CollectedMovies => $"{BaseUrl}/sync/collection/movies?extended=metadata";
        public static string CollectedShows => $"{BaseUrl}/sync/collection/shows?extended=metadata";
        public static string PlaybackMovies => $"{BaseUrl}/sync/playback/movies";
        public static string PlaybackShows => $"{BaseUrl}/sync/playback/episodes";
        #endregion
    }
}
