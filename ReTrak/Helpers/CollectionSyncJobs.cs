using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Net;

namespace ReTrak.Helpers
{
    public enum CollectionSyncState
    {
        None,
        Comparing,
        Ready,
        Syncing,
        Done,
        Failed
    }

    /// <summary>
    /// The state of a collection sync, as shown to the user who started it.
    /// </summary>
    public class CollectionSyncStatus
    {
        /// <summary>
        /// Names the comparison, so that only the one the user has seen can be confirmed.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// A <see cref="CollectionSyncState"/>, as text.
        /// </summary>
        public string State { get; set; }

        public int MoviesToAdd { get; set; }

        public int MoviesToUpdate { get; set; }

        public int EpisodesToAdd { get; set; }

        public int MoviesToRemove { get; set; }

        public int EpisodesToRemove { get; set; }

        /// <summary>
        /// A line for each movie and show that something is removed of.
        /// </summary>
        public List<string> Removals { get; set; } = new List<string>();

        public List<string> Notes { get; set; } = new List<string>();

        public int Added { get; set; }

        public int Removed { get; set; }

        public int NotFound { get; set; }
    }

    /// <summary>
    /// Compares and syncs in the background, one at a time for each user. A sync needs a comparison that the user
    /// has seen, and removes nothing that wasn't in it.
    /// </summary>
    internal sealed class CollectionSyncJobs
    {
        // The library and the collection change, so an old list no longer shows what would happen
        private static readonly TimeSpan _confirmWithin = TimeSpan.FromMinutes(15);

        private readonly object _lock = new object();
        private readonly Dictionary<Guid, Job> _jobs = new Dictionary<Guid, Job>();
        private readonly Func<DateTime> _getNow;

        public static CollectionSyncJobs Instance { get; } = new CollectionSyncJobs(() => DateTime.UtcNow);

        public CollectionSyncJobs(Func<DateTime> getNow)
        {
            _getNow = getNow;
        }

        /// <summary>
        /// The work that is running for a user, for tests to wait on.
        /// </summary>
        internal Task GetTask(Guid userId)
        {
            lock (_lock)
            {
                return _jobs.TryGetValue(userId, out var job) ? job.Task : Task.CompletedTask;
            }
        }

        public CollectionSyncStatus GetStatus(Guid userId)
        {
            lock (_lock)
            {
                RemoveExpired();
                return _jobs.TryGetValue(userId, out var job) ? job.Status : new CollectionSyncStatus { State = nameof(CollectionSyncState.None) };
            }
        }

        /// <summary>
        /// Starts a comparison, unless something is running for the user already. The account is the API key and server
        /// that it is for.
        /// </summary>
        public CollectionSyncStatus Compare(Guid userId, string account, Func<Task<CollectionChanges>> compare, ILogger logger)
        {
            lock (_lock)
            {
                RemoveExpired();
                if (_jobs.TryGetValue(userId, out var current) && IsRunning(current))
                {
                    return current.Status;
                }

                var job = new Job { Account = account, Status = NewStatus(Guid.NewGuid().ToString("N"), CollectionSyncState.Comparing) };
                _jobs[userId] = job;
                job.Task = Task.Run(() => Run(job, logger, async () =>
                {
                    var changes = await compare().ConfigureAwait(false);
                    return (Describe(job.Status.Id, changes), changes.Removals);
                }));
                return job.Status;
            }
        }

        /// <summary>
        /// Starts the sync of a comparison. Gets null if that isn't the current one, was already used,
        /// or was for another account.
        /// </summary>
        public CollectionSyncStatus Sync(Guid userId, string account, string id, Func<Task<CollectionChanges>> compare, Func<CollectionChanges, Task<(int Added, int Removed, int NotFound)>> apply, ILogger logger)
        {
            lock (_lock)
            {
                RemoveExpired();
                if (!_jobs.TryGetValue(userId, out var job) || job.Status.Id != id || job.Account != account || job.Removals == null)
                {
                    return null;
                }

                var seen = job.Removals;
                job.Removals = null;
                job.Status = NewStatus(id, CollectionSyncState.Syncing);
                job.Task = Task.Run(() => Run(job, logger, async () =>
                {
                    // Compared again, so that what was added to Emby or marked as physical since stays
                    var changes = await compare().ConfigureAwait(false);
                    changes.Removals.IntersectWith(seen);
                    var result = await apply(changes).ConfigureAwait(false);
                    var status = NewStatus(id, CollectionSyncState.Done);
                    status.Added = result.Added;
                    status.Removed = result.Removed;
                    status.NotFound = result.NotFound;
                    return (status, null);
                }));
                return job.Status;
            }
        }

        private async Task Run(Job job, ILogger logger, Func<Task<(CollectionSyncStatus Status, CollectionRemovals Removals)>> work)
        {
            CollectionSyncStatus status;
            CollectionRemovals removals = null;
            try
            {
                (status, removals) = await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger?.ErrorException("Error syncing a ReTrak collection", ex);
                status = NewStatus(job.Status.Id, CollectionSyncState.Failed);
                if (ex is HttpException http && (http.StatusCode == HttpStatusCode.Unauthorized || http.StatusCode == HttpStatusCode.Forbidden))
                {
                    status.Notes.Add("ReTrak refused access. Check your API key, and that your ReTrak account can use library syncs.");
                }
            }

            lock (_lock)
            {
                job.Status = status;
                job.Removals = removals;
                job.FinishedAt = _getNow();
            }
        }

        private static CollectionSyncStatus Describe(string id, CollectionChanges changes)
        {
            var status = NewStatus(id, CollectionSyncState.Ready);
            status.MoviesToAdd = changes.MoviesToAdd.Count;
            status.MoviesToUpdate = changes.MoviesToUpdate.Count;
            status.EpisodesToAdd = changes.EpisodesToAdd.Count;
            status.MoviesToRemove = changes.Removals.Movies.Count;
            status.EpisodesToRemove = changes.Removals.EpisodeCount;
            status.Removals = changes.Removals.Describe();

            var wholeCount = changes.Removals.ShowItems.Count - changes.Removals.EpisodeCount;
            if (wholeCount > 0)
            {
                status.Notes.Add("Also removes " + wholeCount + " shows or seasons that were added to ReTrak as a whole.");
            }

            if (changes.Removals.PhysicalKept > 0)
            {
                status.Notes.Add(changes.Removals.PhysicalKept + " movies and episodes are not in Emby but stay, because you own them on disc or tape.");
            }

            if (changes.Removals.UnclearKept > 0)
            {
                status.Notes.Add(changes.Removals.UnclearKept + " movies and episodes stay because Emby may have them under another number or without an id.");
            }

            if (changes.Removals.UnidentifiedCount > 0 && !changes.Removals.IsEmpty)
            {
                status.Notes.Add("Check the list below: " + changes.Removals.UnidentifiedCount + " movies and shows in Emby have no TMDB id and match nothing on ReTrak, so they may be in the list under another title.");
            }

            if (changes.Removals.NumberedShowCount > 0)
            {
                status.Notes.Add("Check the list below: the episodes of " + changes.Removals.NumberedShowCount + " shows were compared by number. If Emby has them in another order than ReTrak, such as DVD order, the wrong ones may be in the list.");
            }

            if (!changes.HasMovies)
            {
                status.Notes.Add("Emby lists no movies, so no movies are removed.");
            }

            if (!changes.HasEpisodes)
            {
                status.Notes.Add("Emby lists no episodes, so no shows or episodes are removed.");
            }

            if (!changes.Removals.IsSupported)
            {
                status.Notes.Add("This ReTrak server does not support physical copies yet, so nothing is removed.");
            }

            return status;
        }

        private static CollectionSyncStatus NewStatus(string id, CollectionSyncState state)
            => new CollectionSyncStatus { Id = id, State = state.ToString() };

        private static bool IsRunning(Job job)
            => job.FinishedAt == null || job.Status.State == nameof(CollectionSyncState.Syncing);

        private void RemoveExpired()
        {
            foreach (var userId in _jobs.Where(j => !IsRunning(j.Value) && _getNow() - j.Value.FinishedAt > _confirmWithin).Select(j => j.Key).ToList())
            {
                _jobs.Remove(userId);
            }
        }

        private sealed class Job
        {
            public CollectionSyncStatus Status { get; set; }

            public string Account { get; set; }

            /// <summary>
            /// The removals of a comparison that can still be confirmed.
            /// </summary>
            public CollectionRemovals Removals { get; set; }

            public DateTime? FinishedAt { get; set; }

            public Task Task { get; set; }
        }
    }
}
