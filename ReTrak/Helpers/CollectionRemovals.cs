using System;
using System.Collections.Generic;
using System.Linq;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Sync;
using ReTrak.Api.DataContracts.Sync.Collection;
using CollectedMovie = ReTrak.Api.DataContracts.Users.Collection.ReTrakMovieCollected;
using CollectedShow = ReTrak.Api.DataContracts.Users.Collection.ReTrakShowCollected;

namespace ReTrak.Helpers
{
    /// <summary>
    /// What Emby has of a show.
    /// </summary>
    internal sealed class LibraryShow
    {
        public List<string> Keys { get; } = new List<string>();

        public HashSet<(int Season, int Number)> Numbers { get; } = new HashSet<(int, int)>();

        /// <summary>
        /// The ids of the episodes, as the two sides can number them in another order.
        /// </summary>
        public HashSet<string> EpisodeKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public List<(List<(int Season, int Number)> Numbers, List<string> Keys)> Episodes { get; } = new List<(List<(int, int)>, List<string>)>();

        /// <summary>
        /// Whether some files don't say which episode they hold.
        /// </summary>
        public bool IsUncertain { get; set; }

        public void AddEpisode(List<(int Season, int Number)> numbers, List<string> keys)
        {
            Episodes.Add((numbers, keys));
            Numbers.UnionWith(numbers);
            EpisodeKeys.UnionWith(keys);
        }
    }

    /// <summary>
    /// Everything a user has in Emby, also what is not synced, so that none of it counts as missing.
    /// </summary>
    internal sealed class LibraryContents
    {
        private readonly Dictionary<string, List<LibraryShow>> _shows = new Dictionary<string, List<LibraryShow>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _movieKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<List<string>>> _movieIdsByTitle = new Dictionary<string, List<List<string>>>(StringComparer.OrdinalIgnoreCase);

        public bool HasMovies { get; set; }

        public bool HasEpisodes { get; set; }

        /// <summary>
        /// The keys of each movie without a TMDB id, the one that ReTrak always has.
        /// </summary>
        public List<List<string>> MoviesWithoutTmdb { get; } = new List<List<string>>();

        /// <summary>
        /// The ids and title key of each show without a TMDB id.
        /// </summary>
        public List<(List<string> Ids, string Title)> ShowsWithoutTmdb { get; } = new List<(List<string>, string)>();

        /// <summary>
        /// Adds a movie under its ids, and under the other keys it can be matched by.
        /// </summary>
        public void AddMovie(List<string> ids, IEnumerable<string> keys, string title)
        {
            HasMovies = true;
            var allKeys = keys.ToList();
            _movieKeys.UnionWith(allKeys);
            if (!IdTypes(ids).Contains("tmdb"))
            {
                MoviesWithoutTmdb.Add(allKeys);
            }

            foreach (var key in TitleKeys(title))
            {
                GetOrAdd(_movieIdsByTitle, key).Add(ids);
            }
        }

        public bool HasMovie(ReTrakMovie movie) => MatchKeys.ForMovie(movie).Any(_movieKeys.Contains);

        /// <summary>
        /// Whether there is a movie with the same title, and no id to tell the two apart by.
        /// </summary>
        public bool MayHaveMovie(ReTrakMovie movie)
        {
            var idTypes = IdTypes(MatchKeys.ForMovieIds(movie));
            return TitleKeys(movie.title).Any(key => _movieIdsByTitle.TryGetValue(key, out var all) && all.Any(ids => !idTypes.Overlaps(IdTypes(ids))));
        }

        /// <summary>
        /// Adds a show under its ids and its title.
        /// </summary>
        public void AddShow(LibraryShow show, IEnumerable<string> ids, string title)
        {
            HasEpisodes = true;
            show.Keys.AddRange(ids);
            if (!IdTypes(show.Keys).Contains("tmdb"))
            {
                ShowsWithoutTmdb.Add((show.Keys, TitleKeys(title).FirstOrDefault()));
            }

            foreach (var key in show.Keys.Concat(TitleKeys(title)))
            {
                GetOrAdd(_shows, key).Add(show);
            }
        }

        /// <summary>
        /// Gets the shows with a shared id. It is uncertain whether these are all of them if there is another show with
        /// the same title and no id to tell the two apart by.
        /// </summary>
        public List<LibraryShow> FindShows(ReTrakShow show, out bool isUncertain)
        {
            var keys = MatchKeys.ForShow(show).ToList();
            var found = Find(keys);
            var idTypes = IdTypes(keys);
            isUncertain = found.Any(s => s.IsUncertain) || Find(TitleKeys(show.title)).Except(found).Any(s => !idTypes.Overlaps(IdTypes(s.Keys)));
            return found;
        }

        public static HashSet<string> IdTypes(IEnumerable<string> keys) => new HashSet<string>(keys.Select(key => key.Substring(0, key.IndexOf(':'))));

        private List<LibraryShow> Find(IEnumerable<string> keys)
            => keys.SelectMany(key => _shows.TryGetValue(key, out var shows) ? shows : new List<LibraryShow>()).Distinct().ToList();

        private static List<T> GetOrAdd<T>(Dictionary<string, List<T>> lists, string key)
        {
            if (!lists.TryGetValue(key, out var list))
            {
                lists[key] = list = new List<T>();
            }

            return list;
        }

        public static IEnumerable<string> TitleKeys(string title)
            => string.IsNullOrWhiteSpace(title) ? Enumerable.Empty<string>() : new[] { "title:" + title.Trim() };
    }

    /// <summary>
    /// Items to remove from a ReTrak collection because Emby doesn't have them.
    /// </summary>
    internal sealed class CollectionRemovals
    {
        /// <summary>
        /// A collected episode. Without a number it is the season as a whole, and without a season the show.
        /// </summary>
        internal sealed class ShowItem
        {
            public ReTrakShow Show { get; set; }

            public int? Season { get; set; }

            public int? Number { get; set; }

            public ReTrakEpisodeId Ids { get; set; }

            public string Key => FormattableString.Invariant($"{MatchKeys.ForShow(Show).First()}:{Season}x{Number}");
        }

        public List<ReTrakMovie> Movies { get; private set; } = new List<ReTrakMovie>();

        public List<ShowItem> ShowItems { get; private set; } = new List<ShowItem>();

        /// <summary>
        /// The movies and episodes that Emby doesn't have, but that stay because of a disc or tape.
        /// </summary>
        public int PhysicalKept { get; private set; }

        /// <summary>
        /// The movies and episodes that stay because Emby may have them, without the ids to tell.
        /// </summary>
        public int UnclearKept { get; private set; }

        /// <summary>
        /// The movies and shows in Emby that match nothing on ReTrak, but may be there under another title.
        /// </summary>
        public int UnidentifiedCount { get; private set; }

        /// <summary>
        /// The shows that lose episodes and have others that only match by number, which is wrong if the order differs.
        /// </summary>
        public int NumberedShowCount { get; private set; }

        /// <summary>
        /// Whether ReTrak says which items are physical. Nothing is removed if it doesn't.
        /// </summary>
        public bool IsSupported { get; private set; } = true;

        public int EpisodeCount => ShowItems.Count(i => i.Number.HasValue);

        public bool IsEmpty => Movies.Count == 0 && ShowItems.Count == 0;

        public static CollectionRemovals Find(IReadOnlyCollection<CollectedMovie> movies, IReadOnlyCollection<CollectedShow> shows, LibraryContents library)
        {
            var movieKeys = new HashSet<string>(movies.SelectMany(m => MatchKeys.ForMovie(m.movie)), StringComparer.OrdinalIgnoreCase);
            var showKeys = new HashSet<string>(shows.SelectMany(s => MatchKeys.ForShow(s.show)), StringComparer.OrdinalIgnoreCase);
            var showsByTitle = shows.ToLookup(s => LibraryContents.TitleKeys(s.show.title).FirstOrDefault(), s => LibraryContents.IdTypes(MatchKeys.ForShow(s.show)), StringComparer.OrdinalIgnoreCase);
            var removals = new CollectionRemovals
            {
                UnidentifiedCount = library.MoviesWithoutTmdb.Count(keys => !keys.Any(movieKeys.Contains))
                    + library.ShowsWithoutTmdb.Count(show => !show.Ids.Any(showKeys.Contains)
                        // The same title is only the same show if no ids say otherwise, as in FindShows
                        && (show.Title == null || !showsByTitle[show.Title].Any(idTypes => !idTypes.Overlaps(LibraryContents.IdTypes(show.Ids)))))
            };
            if (library.HasMovies)
            {
                removals.AddMovies(movies, library);
            }

            if (library.HasEpisodes)
            {
                foreach (var show in shows.Where(s => MatchKeys.ForShow(s.show).Any()))
                {
                    removals.AddShow(show, library);
                }
            }

            return removals;
        }

        /// <summary>
        /// Keeps what is in the other removals as well.
        /// </summary>
        public void IntersectWith(CollectionRemovals other)
        {
            var movies = new HashSet<string>(other.Movies.Select(m => MatchKeys.ForMovie(m).First()));
            var showItems = new HashSet<string>(other.ShowItems.Select(i => i.Key));
            Movies = Movies.Where(m => movies.Contains(MatchKeys.ForMovie(m).First())).ToList();
            ShowItems = ShowItems.Where(i => showItems.Contains(i.Key)).ToList();
        }

        public IEnumerable<ReTrakSyncCollected> ToRequests(int size)
        {
            foreach (var chunk in Movies.ToChunks(size))
            {
                yield return NewRequest(chunk.Select(m => new ReTrakMovieCollected { title = m.title, year = m.year, ids = m.ids }).ToList(), null);
            }

            // Whole shows and seasons go by themselves, as ReTrak takes the lack of episodes for "all of it"
            foreach (var chunk in ShowItems.Where(i => i.Number.HasValue).ToList().ToChunks(size))
            {
                yield return NewRequest(null, ToShows(chunk));
            }

            foreach (var chunk in ShowItems.Where(i => i.Season.HasValue && !i.Number.HasValue).ToList().ToChunks(size))
            {
                yield return NewRequest(null, ToShows(chunk));
            }

            foreach (var chunk in ShowItems.Where(i => !i.Season.HasValue).ToList().ToChunks(size))
            {
                yield return NewRequest(null, ToShows(chunk));
            }
        }

        /// <summary>
        /// Gets a line for each movie and show, for the user to check.
        /// </summary>
        public List<string> Describe()
        {
            var lines = Movies.Select(m => Title(m.title, m.year)).OrderBy(line => line, StringComparer.CurrentCultureIgnoreCase).ToList();
            lines.AddRange(ShowItems
                .GroupBy(i => i.Show)
                .Select(show => Title(show.Key.title, show.Key.year) + ": " + DescribeShow(show.ToList()))
                .OrderBy(line => line, StringComparer.CurrentCultureIgnoreCase));
            return lines;
        }

        private static string DescribeShow(List<ShowItem> items)
        {
            var parts = new List<string>();
            if (items.Any(i => !i.Season.HasValue))
            {
                parts.Add("the show");
            }

            parts.AddRange(items.Where(i => i.Season.HasValue && !i.Number.HasValue).Select(i => FormattableString.Invariant($"season {i.Season}")));

            var episodes = items.Where(i => i.Number.HasValue).ToList();
            if (episodes.Count > 5)
            {
                parts.Add(FormattableString.Invariant($"{episodes.Count} episodes"));
            }
            else
            {
                parts.AddRange(episodes.Select(i => FormattableString.Invariant($"S{i.Season:00}E{i.Number:00}")));
            }

            return string.Join(", ", parts);
        }

        private static string Title(string title, int? year)
            => (string.IsNullOrWhiteSpace(title) ? "Untitled" : title) + (year.HasValue ? FormattableString.Invariant($" ({year})") : string.Empty);

        private void AddMovies(IEnumerable<CollectedMovie> movies, LibraryContents library)
        {
            // ReTrak needs an id to find a movie, so one without can't be removed
            foreach (var movie in movies.Where(m => MatchKeys.ForMovieIds(m.movie).Any() && !library.HasMovie(m.movie)))
            {
                if (CanRemove(movie.physical, library.MayHaveMovie(movie.movie), true))
                {
                    Movies.Add(movie.movie);
                }
            }
        }

        private void AddShow(CollectedShow collected, LibraryContents library)
        {
            var found = library.FindShows(collected.show, out var isUncertain);
            var seasons = collected.seasons ?? new List<CollectedShow.ReTrakSeasonCollected>();
            var episodes = seasons
                .SelectMany(s => (s.episodes ?? new List<CollectedShow.ReTrakSeasonCollected.ReTrakEpisodeCollected>())
                    .Select(e => (Number: (s.number, e.number), e.ids, e.physical, Keys: MatchKeys.ForEpisode(new ReTrakEpisode { ids = e.ids }).ToList())))
                .ToList();

            // An episode that is only in Emby can be one that ReTrak has under another number, unless their ids differ
            var numbers = new HashSet<(int, int)>(episodes.Select(e => e.Number));
            var keys = new HashSet<string>(episodes.SelectMany(e => e.Keys), StringComparer.OrdinalIgnoreCase);
            var unmatchedIdTypes = found
                .SelectMany(s => s.Episodes)
                .Where(e => !e.Numbers.Any(numbers.Contains) && !e.Keys.Any(keys.Contains))
                .Select(e => string.Join(",", LibraryContents.IdTypes(e.Keys).OrderBy(type => type)))
                .Distinct()
                .Select(types => types.Split(','))
                .ToList();

            var removedBefore = EpisodeCount;
            var seasonsInLibrary = new HashSet<int>(found.SelectMany(s => s.Numbers).Select(n => n.Season));
            foreach (var episode in episodes)
            {
                if (found.Any(s => s.Numbers.Contains(episode.Number) || episode.Keys.Any(s.EpisodeKeys.Contains)))
                {
                    seasonsInLibrary.Add(episode.Number.Item1);
                    continue;
                }

                var idTypes = LibraryContents.IdTypes(episode.Keys);
                if (CanRemove(episode.physical, isUncertain || unmatchedIdTypes.Any(types => !idTypes.Overlaps(types)), true))
                {
                    ShowItems.Add(new ShowItem { Show = collected.show, Season = episode.Number.Item1, Number = episode.Number.Item2, Ids = episode.ids });
                }
            }

            if (EpisodeCount > removedBefore
                && found.SelectMany(s => s.Episodes).Any(e => e.Numbers.Any(numbers.Contains) && !e.Keys.Any(keys.Contains)))
            {
                NumberedShowCount++;
            }

            foreach (var season in seasons.Where(s => s.collected && !seasonsInLibrary.Contains(s.number)))
            {
                if (CanRemove(season.physical, isUncertain || unmatchedIdTypes.Count > 0, false))
                {
                    ShowItems.Add(new ShowItem { Show = collected.show, Season = season.number });
                }
            }

            if (collected.collected && found.Count == 0 && CanRemove(collected.physical, isUncertain, false))
            {
                ShowItems.Add(new ShowItem { Show = collected.show });
            }
        }

        private bool CanRemove(bool? physical, bool isUnclear, bool isCounted)
        {
            IsSupported &= physical.HasValue;
            if (isCounted && physical == true)
            {
                PhysicalKept++;
            }
            else if (isCounted && isUnclear)
            {
                UnclearKept++;
            }

            return physical == false && !isUnclear;
        }

        private static List<ReTrakShowCollected> ToShows(IEnumerable<ShowItem> items)
        {
            return items
                .GroupBy(i => i.Show)
                .Select(show => new ReTrakShowCollected
                {
                    title = show.Key.title,
                    year = show.Key.year,
                    ids = show.Key.ids,
                    seasons = show
                        .Where(i => i.Season.HasValue)
                        .GroupBy(i => i.Season.Value)
                        .Select(season => new ReTrakShowCollected.ReTrakSeasonCollected
                        {
                            number = season.Key,
                            episodes = season
                                .Where(i => i.Number.HasValue)
                                .Select(i => new ReTrakEpisodeCollected { season = i.Season, number = i.Number, ids = i.Ids })
                                .ToList()
                        })
                        .ToList()
                })
                .ToList();
        }

        private static ReTrakSyncCollected NewRequest(List<ReTrakMovieCollected> movies, List<ReTrakShowCollected> shows)
        {
            return new ReTrakSyncCollected
            {
                movies = movies ?? new List<ReTrakMovieCollected>(),
                shows = shows ?? new List<ReTrakShowCollected>(),
                episodes = new List<ReTrakEpisodeCollected>()
            };
        }
    }
}
