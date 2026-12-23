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
    /// Collects items added to the library and adds them to the ReTrak collections once the library has been quiet for a while.
    /// </summary>
    internal sealed class LibraryManagerEventsHelper : IDisposable
    {
        private static readonly TimeSpan _quietPeriod = TimeSpan.FromSeconds(20);

        private readonly object _lock = new object();
        private readonly Timer _timer;
        private readonly ILogger _logger;
        private readonly ReTrakApi _retrakApi;
        private readonly IUserManager _userManager;
        private Dictionary<Guid, BaseItem> _queuedItems = new Dictionary<Guid, BaseItem>();

        public LibraryManagerEventsHelper(ILogger logger, ReTrakApi retrakApi, IUserManager userManager)
        {
            _logger = logger;
            _retrakApi = retrakApi;
            _userManager = userManager;
            _timer = new Timer(OnTimerCallback, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void QueueItem(BaseItem item)
        {
            lock (_lock)
            {
                _queuedItems[item.Id] = item;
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
                await SendQueuedItems().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Error adding library items to ReTrak", ex);
            }
        }

        private async Task SendQueuedItems()
        {
            List<BaseItem> queuedItems;
            lock (_lock)
            {
                queuedItems = _queuedItems.Values.ToList();
                _queuedItems = new Dictionary<Guid, BaseItem>();
            }

            foreach (var user in _userManager.Users)
            {
                var retrakUser = UserHelper.GetReTrakUser(user);
                if (retrakUser == null || !retrakUser.SyncCollection)
                {
                    continue;
                }

                var items = queuedItems.Where(item => _retrakApi.CanSync(item, retrakUser) && item.IsVisibleStandalone(user)).ToList();

                var movies = items.OfType<Movie>().ToList();
                await Send(movies.Count, "movies", user, () => _retrakApi.SendLibraryUpdateAsync(movies, retrakUser, CancellationToken.None)).ConfigureAwait(false);

                var episodes = items.OfType<Episode>().ToList();
                await Send(episodes.Count, "episodes", user, () => _retrakApi.SendLibraryUpdateAsync(episodes, retrakUser, CancellationToken.None)).ConfigureAwait(false);
            }
        }

        private async Task Send(int count, string type, User user, Func<Task> send)
        {
            if (count == 0)
            {
                return;
            }

            _logger.Info("Adding {0} {1} to the ReTrak collection of {2}", count, type, user.Name);
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Error adding {0} to the ReTrak collection of {1}", ex, type, user.Name);
            }
        }
    }
}
