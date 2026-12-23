using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using ReTrak.Model;

namespace ReTrak.Helpers
{
    internal static class UserHelper
    {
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
