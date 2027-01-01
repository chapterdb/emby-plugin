using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using ChapterDB.Emby.Storage;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Logging;

namespace ChapterDB.Emby
{
    /// <summary>Everything the tasks and pages share: stores, the HTTP client and a way to build the sync engine.</summary>
    public sealed class ChapterDbService
    {
        // One client for the process: no redirects (the key must never follow one), no cookies, 30 s timeout.
        private static readonly HttpClient Http = new HttpClient(ChapterDbClient.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = ChapterDbClient.MaxResponseBytes };

        private readonly ILogger _logger;

        public ChapterDbService(IApplicationPaths paths, ILibraryManager libraryManager, IItemRepository itemRepository, ILogger logger)
        {
            _logger = logger;
            var dataDir = Path.Combine(paths.DataPath, "chapterdb");
            Settings = new SettingsStore(Path.Combine(paths.PluginConfigurationsPath, "ChapterDB.json"));
            Credentials = new CredentialStore(Path.Combine(dataDir, "credentials.json"));
            State = new StateStore(Path.Combine(dataDir, "state.json"));
            Library = new EmbyLibrary(libraryManager, itemRepository);
        }

        public SettingsStore Settings { get; }

        public CredentialStore Credentials { get; }

        public StateStore State { get; }

        public EmbyLibrary Library { get; }

        public string Version => typeof(ChapterDbService).Assembly.GetName().Version.ToString(3);

        public ChapterDbClient CreateClient()
        {
            var s = Settings.Get();
            return new ChapterDbClient(Http, s.ServerUrl, Credentials.GetKey(), Version, TimeSpan.FromMilliseconds(Math.Max(100, s.MinRequestIntervalMs)));
        }

        public SyncEngine CreateEngine(IMatchApi api = null)
            => new SyncEngine(Library, api ?? CreateClient(), State, new Log(_logger));

        /// <summary>Set by "Sync now without daily pacing"; the next run of the sync task uses it once.</summary>
        public bool NextRunIgnoresPacing { get; set; }

        public async Task<RunSummary> RunAsync(IProgress<double> progress, CancellationToken ct, long[] onlyIds = null)
        {
            var settings = Settings.Get();
            var client = CreateClient();
            bool ignorePacing = NextRunIgnoresPacing;
            NextRunIgnoresPacing = false;
            var summary = await CreateEngine(client).RunAsync(settings.ToSyncOptions(), progress, ct, onlyIds, ignorePacing).ConfigureAwait(false);
            if (client.RequestsSent > 0)
            {
                var st = State.Load();
                st.LifetimeRequests += client.RequestsSent;
                State.Save(st);
            }

            return summary;
        }

        private sealed class Log : ISyncLog
        {
            private readonly ILogger _logger;

            public Log(ILogger logger)
            {
                _logger = logger;
            }

            public void Info(string message) => _logger.Info("{0}", message);

            public void Warn(string message) => _logger.Warn("{0}", message);
        }
    }
}
