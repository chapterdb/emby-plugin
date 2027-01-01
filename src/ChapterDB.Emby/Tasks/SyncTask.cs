using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;

namespace ChapterDB.Emby.Tasks
{
    /// <summary>Dashboard → Scheduled Tasks → ChapterDB → "Sync chapters from ChapterDB".</summary>
    public class SyncTask : IScheduledTask
    {
        public string Name => "Sync chapters from ChapterDB";

        public string Key => "ChapterDBSync";

        public string Description => "Looks up movies and episodes on ChapterDB.net and adds named chapters, intro and credits markers where the item has none. Lower-confidence matches and replacements wait for your review on the plugin page.";

        public string Category => "ChapterDB";

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var plugin = Plugin.Instance;
            if (plugin == null)
            {
                return;
            }

            // At most once a day, in the background: never delays or stops the sync.
            plugin.Service.CheckForUpdateInBackground(TimeSpan.FromHours(24));

            if (string.IsNullOrEmpty(plugin.Service.Credentials.GetKey()))
            {
                plugin.Logger.Info("No API key set; nothing to do. Add a key on the plugin page.");
                progress.Report(100);
                return;
            }

            await plugin.Service.RunAsync(progress, cancellationToken).ConfigureAwait(false);
        }

        // Daily at 03:30 server time. Items are only asked about when due, so daily runs are cheap.
        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
        {
            new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(3.5).Ticks },
        };
    }

    /// <summary>Queues the sync task after each library scan, when enabled, so new items get chapters soon.</summary>
    public class PostScanTask : ILibraryPostScanTask
    {
        private readonly ITaskManager _tasks;

        public PostScanTask(ITaskManager tasks)
        {
            _tasks = tasks;
        }

        public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        {
            var plugin = Plugin.Instance;
            if (plugin != null && plugin.Service.Settings.Get().RunAfterLibraryScan && !string.IsNullOrEmpty(plugin.Service.Credentials.GetKey()))
            {
                _tasks.QueueIfNotRunning<SyncTask>();
            }

            progress.Report(100);
            return Task.CompletedTask;
        }
    }
}
