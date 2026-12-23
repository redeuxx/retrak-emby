using System;
using System.Collections.Generic;
using System.Threading;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using ReTrak.Configuration;
using System.IO;
using MediaBrowser.Model.Drawing;

namespace ReTrak
{
    public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasThumbImage
    {
        public SemaphoreSlim ReTrakResourcePool = new SemaphoreSlim(1, 1);

        public Plugin(IApplicationPaths appPaths, IXmlSerializer xmlSerializer)
            : base(appPaths, xmlSerializer)
        {
            Instance = this;
        }

        public override string Name => "ReTrak";

        private Guid _id = new Guid("4e2945d8-c6df-4613-bc75-c54d193d58ef");
        public override Guid Id
        {
            get { return _id; }
        }

        public override string Description
            => "Scrobbles playback to ReTrak, imports watched states, and syncs your collection";

        public static Plugin Instance { get; private set; }

        public PluginConfiguration PluginConfiguration => Configuration;

        public IEnumerable<PluginPageInfo> GetPages()
        {
            return new[]
            {
                // Admin plugin configuration page
                new PluginPageInfo
                {
                    Name = "ReTrak",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
                },
                new PluginPageInfo
                {
                    Name = "retrakjs",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.js"
                },
                // Per-user preferences page (appears in user preferences sidebar)
                new PluginPageInfo
                {
                    Name = "retrakuser",
                    DisplayName = "ReTrak",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.userPage.html",
                    EnableInMainMenu = true,
                    MenuSection = "user",
                    MenuIcon = "live_tv"
                },
                new PluginPageInfo
                {
                    Name = "retrakuserjs",
                    EmbeddedResourcePath = GetType().Namespace + ".Configuration.userPage.js"
                }
            };
        }

        public Stream GetThumbImage()
        {
            var type = GetType();
            return type.Assembly.GetManifestResourceStream(type.Namespace + ".thumb.png");
        }

        public ImageFormat ThumbImageFormat
        {
            get
            {
                return ImageFormat.Png;
            }
        }
    }
}
