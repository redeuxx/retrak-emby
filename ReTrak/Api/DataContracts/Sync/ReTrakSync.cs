using System.Collections.Generic;
using ReTrak.Api.DataContracts.BaseModel;
using ReTrak.Api.DataContracts.Sync.Collection;

namespace ReTrak.Api.DataContracts.Sync
{
    public class ReTrakSync<TMovie, TShow, TEpisode>
    {
        public List<TMovie> movies { get; set; }

        public List<TShow> shows { get; set; }

        public List<TEpisode> episodes { get; set; }
    }

    public class ReTrakSyncCollected : ReTrakSync<ReTrakMovieCollected, ReTrakShowCollected, ReTrakEpisodeCollected>
    {
    }

    public class ReTrakSyncUncollected : ReTrakSync<ReTrakMovie, ReTrakShowCollected, ReTrakEpisodeCollected>
    {
    }
}