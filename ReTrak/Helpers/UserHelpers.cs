using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using ReTrak.Model;

namespace ReTrak.Helpers
{
    internal static class UserHelper
    {
        /// <summary>
        /// Gets the user who sent a request.
        /// </summary>
        public static User GetSessionUser(this IAuthorizationContext authorizationContext, IRequest request)
        {
            // Server API keys are not tied to a user
            return authorizationContext.GetAuthorizationInfo(request)?.User
                ?? throw new SecurityException("Sign in as a user to manage ReTrak settings.", SecurityExceptionType.Unauthenticated);
        }

        /// <summary>
        /// Gets the settings of a user who has an API key, or null.
        /// </summary>
        public static ReTrakUser GetReTrakUser(User user)
        {
            var retrakUser = FindUser(user.Id);
            return string.IsNullOrWhiteSpace(retrakUser?.AccessToken) ? null : retrakUser;
        }

        /// <summary>
        /// Gets the settings of a user, with or without an API key, or null.
        /// </summary>
        public static ReTrakUser FindUser(Guid userId)
        {
            // An entry with an API key wins, in case a user was saved twice
            return Plugin.Instance.PluginConfiguration.ReTrakUsers?
                .Where(user => Guid.TryParse(user.LinkedMbUserId, out var linkedId) && linkedId == userId)
                .OrderBy(user => string.IsNullOrWhiteSpace(user.AccessToken))
                .FirstOrDefault();
        }
    }
}
