using System;
using System.Linq;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using ReTrak.Helpers;
using ReTrak.Model;

namespace ReTrak.Api
{
    [Route("/ReTrak/Settings", "GET", Summary = "Gets the ReTrak settings of the signed-in user")]
    [Authenticated]
    public class GetUserSettings : IReturn<UserSettings>
    {
    }

    [Route("/ReTrak/Settings", "POST", Summary = "Saves the ReTrak settings of the signed-in user")]
    [Authenticated]
    public class UpdateUserSettings : UserSettings, IReturnVoid
    {
    }

    public class UserSettings
    {
        public string AccessToken { get; set; }

        public bool SkipUnwatchedImportFromReTrak { get; set; }

        public bool SyncCollection { get; set; }

        public bool ExtraLogging { get; set; }

        public bool ExportMediaInfo { get; set; }
    }

    /// <summary>
    /// Lets users manage their own settings. Emby only lets administrators read or write the plugin
    /// configuration, which holds the API keys of every user. The user always comes from the
    /// session, never from the request, so nobody can reach the settings of someone else.
    /// </summary>
    public class UserSettingsService : IService, IRequiresRequest
    {
        private const int MaxTokenLength = 512;

        private static readonly object _saveLock = new object();

        private readonly IAuthorizationContext _authorizationContext;

        public UserSettingsService(IAuthorizationContext authorizationContext)
        {
            _authorizationContext = authorizationContext;
        }

        public IRequest Request { get; set; }

        public object Get(GetUserSettings request)
        {
            var user = UserHelper.FindUser(GetSessionUserId());

            // Same defaults as the administrator page
            return user == null
                ? new UserSettings { AccessToken = string.Empty, SkipUnwatchedImportFromReTrak = true, SyncCollection = true }
                : new UserSettings
                {
                    AccessToken = user.AccessToken ?? string.Empty,
                    SkipUnwatchedImportFromReTrak = user.SkipUnwatchedImportFromReTrak,
                    SyncCollection = user.SyncCollection,
                    ExtraLogging = user.ExtraLogging,
                    ExportMediaInfo = user.ExportMediaInfo
                };
        }

        public void Post(UpdateUserSettings request)
        {
            var userId = GetSessionUserId();
            var accessToken = (request.AccessToken ?? string.Empty).Trim();
            if (!IsValidToken(accessToken))
            {
                throw new ArgumentException("The API key is not valid.");
            }

            lock (_saveLock)
            {
                var user = UserHelper.FindUser(userId);
                if (user == null)
                {
                    user = new ReTrakUser { LinkedMbUserId = userId.ToString("N"), LocationsExcluded = new string[0] };
                    var configuration = Plugin.Instance.PluginConfiguration;
                    configuration.ReTrakUsers = (configuration.ReTrakUsers ?? new ReTrakUser[0]).Concat(new[] { user }).ToArray();
                }

                user.AccessToken = accessToken;
                user.SkipUnwatchedImportFromReTrak = request.SkipUnwatchedImportFromReTrak;
                user.SyncCollection = request.SyncCollection;
                user.ExtraLogging = request.ExtraLogging;
                user.ExportMediaInfo = request.ExportMediaInfo;
                Plugin.Instance.SaveConfiguration();
            }
        }

        /// <summary>
        /// The key is sent as a header and stored as XML, so only printable ASCII without spaces is allowed.
        /// An empty key turns syncing off.
        /// </summary>
        internal static bool IsValidToken(string token)
        {
            return token.Length <= MaxTokenLength && token.All(c => c > ' ' && c <= '~');
        }

        private Guid GetSessionUserId()
        {
            // Server API keys are not tied to a user
            var user = _authorizationContext.GetAuthorizationInfo(Request)?.User;
            if (user == null)
            {
                throw new SecurityException("Sign in as a user to manage ReTrak settings.", SecurityExceptionType.Unauthenticated);
            }

            return user.Id;
        }
    }
}
