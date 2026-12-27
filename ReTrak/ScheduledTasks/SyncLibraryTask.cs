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
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using ReTrak.Api;
using ReTrak.Helpers;
using ReTrak.Model;

namespace ReTrak.ScheduledTasks
{
    /// <summary>
    /// Adds what is in the libraries of each user to their ReTrak collection, if they have that turned on. It never
    /// removes anything: that takes a sync that the user has seen and confirmed, see <see cref="CollectionSyncService"/>.
    /// Emby ties the schedule of a task to the name of its class, so a rename loses the schedules admins have set.
    /// </summary>
    public class SyncLibraryTask : IScheduledTask
    {
        private readonly IUserManager _userManager;
        private readonly ILogger _logger;
        private readonly CollectionSync _collectionSync;

        public SyncLibraryTask(
            ILogManager logManager,
            IJsonSerializer jsonSerializer,
            IUserManager userManager,
            IHttpClient httpClient,
            IServerApplicationHost appHost,
            IFileSystem fileSystem,
            ILibraryManager libraryManager)
        {
            _userManager = userManager;
            _logger = logManager.GetLogger("ReTrak");
            var retrakApi = new ReTrakApi(jsonSerializer, _logger, httpClient, appHost, fileSystem);
            _collectionSync = new CollectionSync(libraryManager, jsonSerializer, _logger, retrakApi);
        }

        public string Key => "ReTrakSyncLibraryTask";

        public string Name => "Add libraries to ReTrak collections";

        public string Category => "ReTrak";

        public string Description => "Adds what is missing to the ReTrak collection of each user who has Sync collection turned on. Nothing is removed.";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new List<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var users = _userManager.Users.Where(u => UserHelper.GetReTrakUser(u)?.SyncCollection == true).ToList();
            var failedUsers = new List<string>();

            for (var i = 0; i < users.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Read again, as the user may have turned it off while the others were synced
                var retrakUser = UserHelper.GetReTrakUser(users[i])?.Copy();
                if (retrakUser?.SyncCollection == true)
                {
                    try
                    {
                        await AddMissing(users[i], retrakUser, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.ErrorException("Error adding to the ReTrak collection of user {0}", ex, users[i].Name);
                        failedUsers.Add(users[i].Name);
                    }
                }

                progress.Report(100d * (i + 1) / users.Count);
            }

            if (failedUsers.Count > 0)
            {
                throw new InvalidOperationException("Adding to the ReTrak collection failed for: " + string.Join(", ", failedUsers) + ". See the server log for details.");
            }
        }

        private async Task AddMissing(User user, ReTrakUser retrakUser, CancellationToken cancellationToken)
        {
            var changes = await _collectionSync.Compare(user, retrakUser, cancellationToken).ConfigureAwait(false);
            var movies = new CollectionChanges { MoviesToAdd = changes.MoviesToAdd, MoviesToUpdate = changes.MoviesToUpdate, EpisodesToAdd = new List<Episode>() };
            var episodes = new CollectionChanges { MoviesToAdd = new List<Movie>(), EpisodesToAdd = changes.EpisodesToAdd };
            try
            {
                await _collectionSync.Add(movies, user, retrakUser, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Logged here, as an error with the episodes would replace it
                _logger.ErrorException("Error adding movies to the ReTrak collection of user {0}", ex, user.Name);
                throw;
            }
            finally
            {
                // Movies that ReTrak refuses each time must not keep the episodes out
                await _collectionSync.Add(episodes, user, retrakUser, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
