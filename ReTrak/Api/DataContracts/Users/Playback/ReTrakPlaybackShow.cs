using System.Collections.Generic;
using System.Text;
using ReTrak.Api.DataContracts.BaseModel;

namespace ReTrak.Api.DataContracts.Users.Playback
{
    public class ReTrakPlaybackEpisode
    {
        public ReTrakShow show { get; set; }

        public ReTrakEpisode episode { get; set; }

        public float progress { get; set; }

        public string paused_at { get; set; }
    }
}
