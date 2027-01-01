using System;
using System.Collections.Generic;
using System.IO;
using ChapterDB.Emby.UI;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Plugins.UI;

namespace ChapterDB.Emby
{
    /// <summary>ChapterDB for Emby: named chapters, intro and credits markers from chapterdb.net.</summary>
    public class Plugin : BasePlugin, IHasThumbImage, IHasUIPages, IHasPluginConfiguration
    {
        public static readonly Guid PluginId = new Guid("6f3c5a1e-2b7d-4c3e-9a51-c4d8e0b7f213");

        private readonly IServerApplicationHost _appHost;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private ChapterDbService _service;
        private List<IPluginUIPageController> _pages;

        public Plugin(IServerApplicationHost appHost, ILogManager logManager)
        {
            _appHost = appHost;
            _logger = logManager.GetLogger("ChapterDB");
            Instance = this;
        }

        public static Plugin Instance { get; private set; }

        public override string Name => "ChapterDB";

        public override string Description => "Named chapters, intro and credits markers from ChapterDB.net, matched by file fingerprint. Never overwrites existing chapters without your approval.";

        public override Guid Id => PluginId;

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public ILogger Logger => _logger;

        public ChapterDbService Service
        {
            get
            {
                lock (_lock)
                {
                    return _service ?? (_service = new ChapterDbService(
                        _appHost.Resolve<IApplicationPaths>(),
                        _appHost.Resolve<ILibraryManager>(),
                        _appHost.Resolve<IItemRepository>(),
                        _logger));
                }
            }
        }

        public IServerApplicationHost AppHost => _appHost;

        public IReadOnlyCollection<IPluginUIPageController> UIPageControllers
        {
            get
            {
                lock (_lock)
                {
                    return (_pages ?? (_pages = new List<IPluginUIPageController> { new MainPageController(GetPluginInfo(), this) })).AsReadOnly();
                }
            }
        }

        // The settings live in the plugin's own store (see Storage/Stores.cs); this satisfies Emby's plugin contract.
        public Type ConfigurationType => typeof(BasePluginConfiguration);

        public BasePluginConfiguration Configuration { get; } = new BasePluginConfiguration();

        public Stream GetThumbImage() => GetType().Assembly.GetManifestResourceStream("ChapterDB.Emby.thumb.png");

        public void UpdateConfiguration(BasePluginConfiguration configuration)
        {
        }

        public void SetStartupInfo(Action<string> directoryCreateFn)
        {
        }

        public override void OnUninstalling()
        {
            // Chapters the plugin wrote stay in the library (they are ordinary Emby chapters). Use
            // "Restore all" on the plugin page before uninstalling to remove them. The stored API key is
            // deleted here; the state file with restore backups is kept, so a reinstall can still restore.
            try
            {
                Service.Credentials.Clear();
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Couldn't remove the stored ChapterDB key", ex);
            }

            base.OnUninstalling();
        }
    }
}
