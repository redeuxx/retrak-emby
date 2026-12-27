using System;
using System.Threading;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;
using ReTrak.Helpers;
using ReTrak.Model;

namespace ReTrak.Api
{
    [Route("/ReTrak/CollectionSync", "GET", Summary = "Gets the state of the collection sync of the signed-in user")]
    [Authenticated]
    public class GetCollectionSync : IReturn<CollectionSyncStatus>
    {
    }

    [Route("/ReTrak/CollectionSync/Compare", "POST", Summary = "Compares the libraries of the signed-in user with their ReTrak collection, without changing anything")]
    [Authenticated]
    public class CompareCollection : IReturn<CollectionSyncStatus>
    {
    }

    [Route("/ReTrak/CollectionSync/Run", "POST", Summary = "Applies a comparison to the ReTrak collection of the signed-in user")]
    [Authenticated]
    public class RunCollectionSync : IReturn<CollectionSyncStatus>
    {
        /// <summary>
        /// The id of the comparison that the user confirmed.
        /// </summary>
        public string Id { get; set; }
    }

    /// <summary>
    /// Lets users sync their own collection. The user always comes from the session, never from the request.
    /// </summary>
    public class CollectionSyncService : IService, IRequiresRequest
    {
        private readonly IAuthorizationContext _authorizationContext;
        private readonly ILogger _logger;
        private readonly CollectionSync _collectionSync;

        public CollectionSyncService(
            IAuthorizationContext authorizationContext,
            ILogManager logManager,
            IJsonSerializer jsonSerializer,
            IHttpClient httpClient,
            IServerApplicationHost appHost,
            IFileSystem fileSystem,
            ILibraryManager libraryManager)
        {
            _authorizationContext = authorizationContext;
            _logger = logManager.GetLogger("ReTrak");
            var retrakApi = new ReTrakApi(jsonSerializer, _logger, httpClient, appHost, fileSystem);
            _collectionSync = new CollectionSync(libraryManager, jsonSerializer, _logger, retrakApi);
        }

        public IRequest Request { get; set; }

        public object Get(GetCollectionSync request)
            => CollectionSyncJobs.Instance.GetStatus(_authorizationContext.GetSessionUser(Request).Id);

        public object Post(CompareCollection request)
        {
            var user = _authorizationContext.GetSessionUser(Request);
            var retrakUser = GetReTrakUser(user);
            return CollectionSyncJobs.Instance.Compare(user.Id, GetAccount(retrakUser), () => _collectionSync.Compare(user, retrakUser, CancellationToken.None), _logger);
        }

        public object Post(RunCollectionSync request)
        {
            var user = _authorizationContext.GetSessionUser(Request);
            var retrakUser = GetReTrakUser(user);
            return CollectionSyncJobs.Instance.Sync(
                user.Id,
                GetAccount(retrakUser),
                request.Id,
                () => _collectionSync.Compare(user, retrakUser, CancellationToken.None),
                changes => _collectionSync.Apply(changes, user, retrakUser, CancellationToken.None),
                _logger)
                ?? throw new ArgumentException("This comparison is out of date. Compare again.");
        }

        // A copy, so that settings saved during a sync don't send the rest of it to another account
        private static ReTrakUser GetReTrakUser(User user)
            => UserHelper.GetReTrakUser(user)?.Copy() ?? throw new ArgumentException("Save your ReTrak API key first.");

        private static string GetAccount(ReTrakUser retrakUser)
            => retrakUser.AccessToken + " " + Plugin.Instance.PluginConfiguration.ReTrakUrl;
    }
}
