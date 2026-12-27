using System.Collections.Generic;

using ReTrak.Api.DataContracts.BaseModel;

namespace ReTrak.Api.DataContracts.Users.Collection
{
    
    public class ReTrakShowCollected
    {
        public string last_collected_at { get; set; }

        public ReTrakShow show { get; set; }

        /// <summary>
        /// Whether the show was added as a whole, next to any episodes.
        /// </summary>
        public bool collected { get; set; }

        /// <summary>
        /// Whether ReTrak keeps it because of a disc or tape. Null when the server doesn't know about those yet.
        /// </summary>
        public bool? physical { get; set; }

        public List<ReTrakSeasonCollected> seasons { get; set; }

        
        public class ReTrakSeasonCollected
        {
            public int number { get; set; }

            /// <summary>
            /// Whether the season was added as a whole, next to any episodes.
            /// </summary>
            public bool collected { get; set; }

            /// <summary>
            /// Whether ReTrak keeps it because of a disc or tape. Null when the server doesn't know about those yet.
            /// </summary>
            public bool? physical { get; set; }

            public List<ReTrakEpisodeCollected> episodes { get; set; }

            
            public class ReTrakEpisodeCollected
            {
                public int number { get; set; }

                public ReTrakEpisodeId ids { get; set; }

                /// <summary>
                /// Whether ReTrak keeps it because of a disc or tape. Null when the server doesn't know about those yet.
                /// </summary>
                public bool? physical { get; set; }

                public string collected_at { get; set; }

                public ReTrakMetadata metadata { get; set; }
            }
        }
    }
}