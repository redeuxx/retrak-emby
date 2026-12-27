
using ReTrak.Api.DataContracts.BaseModel;

namespace ReTrak.Api.DataContracts.Users.Collection
{
    
    public class ReTrakMovieCollected
    {
        public string collected_at { get; set; }

        public ReTrakMetadata metadata { get; set; }

        public ReTrakMovie movie { get; set; }

        /// <summary>
        /// Whether ReTrak keeps it because of a disc or tape. Null when the server doesn't know about those yet.
        /// </summary>
        public bool? physical { get; set; }
    }
}