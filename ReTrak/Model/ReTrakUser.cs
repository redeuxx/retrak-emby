using System;

namespace ReTrak.Model
{
    public class ReTrakUser
    {
        public String AccessToken { get; set; }

        public String LinkedMbUserId { get; set; }

        public bool  SkipUnwatchedImportFromReTrak { get; set; }

        public bool SyncCollection { get; set; }

        public bool ExtraLogging { get; set; }

        public bool ExportMediaInfo { get; set; }

        public String[] LocationsExcluded { get; set; }

        public ReTrakUser()
        {
            SkipUnwatchedImportFromReTrak = true;
        }

        public ReTrakUser Copy() => (ReTrakUser)MemberwiseClone();
    }
}
