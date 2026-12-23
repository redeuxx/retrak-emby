using System;
using System.Globalization;
using MediaBrowser.Controller.Entities;

namespace ReTrak.Helpers
{
    /// <summary>
    /// Applies ReTrak states to Emby user data. Each method returns whether anything changed.
    /// </summary>
    internal static class PlayState
    {
        public static bool SetWatched(UserItemData userData, int plays, string lastWatchedAt)
        {
            var changed = false;
            var lastWatched = ParseDate(lastWatchedAt);

            if (!userData.Played)
            {
                userData.Played = true;
                changed = true;

                // It was finished elsewhere after it was last played here
                if (lastWatched > userData.LastPlayedDate)
                {
                    userData.PlaybackPositionTicks = 0;
                }

                if (lastWatched == null && userData.LastPlayedDate == null)
                {
                    userData.LastPlayedDate = DateTimeOffset.UtcNow;
                }
            }

            if (userData.PlayCount < plays)
            {
                userData.PlayCount = plays;
                changed = true;
            }

            if (lastWatched != null && (userData.LastPlayedDate == null || userData.LastPlayedDate < lastWatched))
            {
                userData.LastPlayedDate = lastWatched;
                changed = true;
            }

            return changed;
        }

        public static bool SetUnwatched(UserItemData userData)
        {
            if (!userData.Played)
            {
                return false;
            }

            userData.Played = false;
            userData.PlayCount = 0;
            userData.LastPlayedDate = null;
            return true;
        }

        /// <summary>
        /// Takes over the progress unless the item was played here more recently, or further.
        /// ReTrak only knows the last paused item, so a missing progress says nothing.
        /// </summary>
        public static bool SetProgress(UserItemData userData, long positionTicks, string pausedAt)
        {
            var paused = ParseDate(pausedAt);
            if (paused == null || positionTicks <= userData.PlaybackPositionTicks || userData.LastPlayedDate >= paused)
            {
                return false;
            }

            userData.PlaybackPositionTicks = positionTicks;
            userData.LastPlayedDate = paused;
            return true;
        }

        internal static DateTimeOffset? ParseDate(string value)
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
                ? date
                : (DateTimeOffset?)null;
        }
    }
}
