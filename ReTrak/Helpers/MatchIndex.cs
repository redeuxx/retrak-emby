using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using ReTrak.Api.DataContracts.BaseModel;

namespace ReTrak.Helpers
{
    /// <summary>
    /// Looks items up by any of their keys, without scanning the whole list each time.
    /// </summary>
    internal sealed class MatchIndex<T> where T : class
    {
        private readonly Dictionary<string, T> _items = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);

        public MatchIndex(IEnumerable<T> items, Func<T, IEnumerable<string>> getKeys)
        {
            foreach (var item in items)
            {
                foreach (var key in getKeys(item))
                {
                    if (!_items.ContainsKey(key))
                    {
                        _items.Add(key, item);
                    }
                }
            }
        }

        /// <summary>
        /// Gets the item for the first key that is known, or null.
        /// </summary>
        public T Find(IEnumerable<string> keys)
        {
            foreach (var key in keys)
            {
                if (_items.TryGetValue(key, out var item))
                {
                    return item;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Gets the keys that Emby and ReTrak items are matched by, the most reliable first.
    /// </summary>
    internal static class MatchKeys
    {
        public static IEnumerable<string> ForMovie(BaseItem movie)
            => ForItem(movie).Concat(ForTitle(movie.Name, movie.ProductionYear));

        public static IEnumerable<string> ForMovie(ReTrakMovie movie)
            => ForMovieIds(movie).Concat(ForTitle(movie.title, movie.year));

        public static IEnumerable<string> ForMovieIds(ReTrakMovie movie)
            => ForIds(movie.ids?.imdb, movie.ids?.tmdb, null);

        public static IEnumerable<string> ForShow(ReTrakShow show)
            => ForIds(show.ids?.imdb, show.ids?.tmdb, show.ids?.tvdb);

        public static IEnumerable<string> ForEpisode(ReTrakEpisode episode)
            => ForIds(episode.ids?.imdb, episode.ids?.tmdb, episode.ids?.tvdb);

        public static IEnumerable<string> ForItem(BaseItem item)
            => ForIds(
                item.GetProviderId(MetadataProviders.Imdb),
                item.GetProviderId(MetadataProviders.Tmdb).ConvertToInt(),
                item.GetProviderId(MetadataProviders.Tvdb).ConvertToInt());

        private static IEnumerable<string> ForIds(string imdb, int? tmdb, int? tvdb)
        {
            if (!string.IsNullOrWhiteSpace(imdb))
            {
                yield return "imdb:" + imdb;
            }

            if (tmdb.HasValue)
            {
                yield return "tmdb:" + tmdb.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (tvdb.HasValue)
            {
                yield return "tvdb:" + tvdb.Value.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static IEnumerable<string> ForTitle(string title, int? year)
        {
            if (!string.IsNullOrWhiteSpace(title) && year.HasValue)
            {
                yield return "title:" + year.Value.ToString(CultureInfo.InvariantCulture) + ":" + title;
            }
        }
    }
}
