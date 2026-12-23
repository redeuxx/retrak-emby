using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using ReTrak.Api;
using ReTrak.Model;

namespace ReTrak.Helpers
{
    /// <summary>
    /// Collects library changes and sends them to ReTrak once the library has been quiet for a while.
    /// </summary>
    internal sealed class LibraryManagerEventsHelper : IDisposable
    {
        private static readonly TimeSpan _quietPeriod = TimeSpan.FromSeconds(20);

        private readonly object _lock = new object();
        private readonly Timer _timer;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;
        private readonly IUserManager _userManager;
        private Dictionary<Guid, LibraryEvent> _queuedEvents = new Dictionary<Guid, LibraryEvent>();

        public LibraryManagerEventsHelper(ILogger logger, ReTrakApi retrakApi, IUserManager userManager)
        {
            _logger = logger;
            _retrakApi = retrakApi;
            _userManager = userManager;
            _timer = new Timer(OnTimerCallback, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Queues a change. The last change of an item wins.
        /// </summary>
        public void QueueItem(BaseItem item, BaseItem parent, EventType eventType)
        {
            lock (_lock)
            {
                _queuedEvents[item.Id] = new LibraryEvent { Item = item, Parent = parent, EventType = eventType };
                _timer.Change(_quietPeriod, Timeout.InfiniteTimeSpan);
            }
        }

        public void Dispose()
        {
            _timer.Dispose();
        }

        private async void OnTimerCallback(object state)
        {
            try
            {
                await SendQueuedEvents().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Error sending library changes to ReTrak", ex);
            }
        }

        private async Task SendQueuedEvents()
        {
            List<LibraryEvent> events;
            lock (_lock)
            {
                events = _queuedEvents.Values.ToList();
                _queuedEvents = new Dictionary<Guid, LibraryEvent>();
            }

            foreach (var user in _userManager.Users)
            {
                var retrakUser = UserHelper.GetReTrakUser(user);
                if (retrakUser == null || !retrakUser.SyncCollection)
                {
                    continue;
                }

                var items = events
                    .Where(e => _retrakApi.CanSync(e.Item, retrakUser) && IsVisible(e, user))
                    .ToLookup(e => e.EventType, e => e.Item);

                // Removals go first, so that a replaced file ends up collected
                foreach (var eventType in new[] { EventType.Remove, EventType.Add })
                {
                    var movies = items[eventType].OfType<Movie>().ToList();
                    await Send(movies.Count, "movies", eventType, user, () => _retrakApi.SendLibraryUpdateAsync(movies, retrakUser, CancellationToken.None, eventType)).ConfigureAwait(false);

                    var episodes = items[eventType].OfType<Episode>().ToList();
                    await Send(episodes.Count, "episodes", eventType, user, () => _retrakApi.SendLibraryUpdateAsync(episodes, retrakUser, CancellationToken.None, eventType)).ConfigureAwait(false);
                }

                foreach (var show in items[EventType.Remove].OfType<Series>())
                {
                    await Send(1, "shows", EventType.Remove, user, () => _retrakApi.SendLibraryUpdateAsync(show, retrakUser, CancellationToken.None, EventType.Remove)).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Checks that a user may know about an item. A removed item is in no library anymore, so its parent decides.
        /// </summary>
        private static bool IsVisible(LibraryEvent libraryEvent, User user)
        {
            var item = libraryEvent.EventType == EventType.Remove ? libraryEvent.Parent : libraryEvent.Item;
            return item == null || item.IsVisibleStandalone(user);
        }

        private async Task Send(int count, string type, EventType eventType, User user, Func<Task> send)
        {
            if (count == 0)
            {
                return;
            }

            _logger.Info("Sending library changes of user {0} to ReTrak: {1} {2} ({3})", user.Name, count, type, eventType);
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Error sending library changes of user {0} to ReTrak", ex, user.Name);
            }
        }
    }

    internal class LibraryEvent
    {
        public BaseItem Item { get; set; }

        public BaseItem Parent { get; set; }

        public EventType EventType { get; set; }
    }

    public enum EventType
    {
        Add,
        Remove
    }
}
