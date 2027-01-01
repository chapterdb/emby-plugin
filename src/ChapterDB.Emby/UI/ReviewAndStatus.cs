using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Sync;
using ChapterDB.Emby.Tasks;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Elements;
using Emby.Web.GenericEdit.Elements.List;
using MediaBrowser.Model.Plugins.UI.Views;
using MediaBrowser.Model.Tasks;
using ItemStatusUi = Emby.Web.GenericEdit.Elements.ItemStatus;
using SyncStatus = ChapterDB.Emby.Core.Sync.ItemStatus;

namespace ChapterDB.Emby.UI
{
    public class ReviewUI : EditableOptionsBase
    {
        public override string EditorTitle => "Review";

        public override string EditorDescription =>
            "Matches that need your decision: lower-confidence matches, (if enabled) ChapterDB chapters for items that already have their own, "
            + "corrections that aren't verified, and ChapterDB revisions of entries you edited. "
            + "Open one to see exactly what would change. The item's last 10 changes are kept in its history and can be undone one at a time, newest first.";

        public LabelItem CountLabel { get; set; } = new LabelItem(string.Empty);

        public ButtonItem RefreshButton { get; set; } = new ButtonItem("Refresh") { Icon = IconNames.refresh, Data1 = "Refresh" };

        [DisplayName("Waiting for review")]
        public GenericItemList Items { get; set; } = new GenericItemList();
    }

    internal sealed class ReviewView : PageView
    {
        private const int MaxShown = 200;
        private readonly Plugin _plugin;

        public ReviewView(string pluginId, Plugin plugin)
            : base(pluginId)
        {
            _plugin = plugin;
            ShowSave = false;
            ContentData = new ReviewUI();
            Load();
        }

        private ReviewUI UI => (ReviewUI)ContentData;

        private void Load()
        {
            var state = _plugin.Service.State.Load();
            var waiting = state.Items.Values.Where(i => i.Status == SyncStatus.Review && i.Suggestion != null)
                .OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            UI.Items.Clear();
            foreach (var r in waiting.Take(MaxShown))
            {
                string id = r.Id.ToString(CultureInfo.InvariantCulture);
                UI.Items.Add(new GenericListItem
                {
                    PrimaryText = r.DisplayName ?? "Item " + id,
                    SecondaryText = r.Message,
                    Icon = IconNames.bookmarks,
                    IconMode = ItemListIconMode.SmallRegular,
                    Status = r.Suggestion.IsExactOrConfirmed ? ItemStatusUi.Succeeded : ItemStatusUi.Warning,
                    Button1 = new ButtonItem("Preview") { Icon = IconNames.visibility, Data1 = "Preview:" + id, Data2 = id },
                    Button2 = new ButtonItem("Dismiss") { Icon = IconNames.close, Data1 = "Dismiss:" + id, Data2 = id },
                });
            }

            UI.CountLabel.Text = waiting.Count == 0
                ? "Nothing is waiting for review."
                : waiting.Count + " item(s) waiting" + (waiting.Count > MaxShown ? " (showing the first " + MaxShown + ")" : string.Empty) + ".";
        }

        public override Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            var id = CommandId.Split(ref commandId, data);
            switch (commandId)
            {
                case "Refresh":
                    Load();
                    return Task.FromResult<IPluginUIView>(this);
                case "Preview":
                    var o = _plugin.Service.Settings.Get().ToSyncOptions();
                    return Task.FromResult<IPluginUIView>(new PreviewDialog(PluginId, _plugin, id, _plugin.Service.CreateEngine().Preview(id, o)));
                case "Dismiss":
                    _plugin.Service.CreateEngine().Dismiss(id);
                    Load();
                    return Task.FromResult<IPluginUIView>(this);
            }

            return base.RunCommand(itemId, commandId, data);
        }

        public override void OnDialogResult(IPluginUIView dialogView, bool completedOk, object data)
        {
            Load();
            RaiseUIViewInfoChanged();
        }
    }

    public class PreviewUI : EditableOptionsBase
    {
        public override string EditorTitle => "Apply ChapterDB chapters?";

        public override string EditorDescription => "Review the change below. Apply writes it; the item's current list is saved in its history first, so it can be undone.";

        [DisplayName("What would change")]
        public GenericItemList Lines { get; set; } = new GenericItemList();
    }

    internal sealed class PreviewDialog : DialogView
    {
        private readonly Plugin _plugin;
        private readonly long _id;

        public PreviewDialog(string pluginId, Plugin plugin, long id, string preview)
            : base(pluginId)
        {
            _plugin = plugin;
            _id = id;
            OKButtonCaption = "Apply";
            var ui = new PreviewUI();
            foreach (var line in preview.Split('\n').Where(l => l.Trim().Length > 0))
            {
                bool replaces = line.Contains("REPLACES");
                ui.Lines.Add(new GenericListItem
                {
                    PrimaryText = line.Trim(),
                    IconMode = ItemListIconMode.NoIcons,
                    Status = replaces ? ItemStatusUi.Warning : ItemStatusUi.None,
                });
            }

            ContentData = ui;
        }

        public override Task OnOkCommand(string providerId, string commandId, string data)
        {
            var result = _plugin.Service.CreateEngine().ApplySuggestion(_id, _plugin.Service.Settings.Get().ToSyncOptions());
            _plugin.Logger.Info("ChapterDB review: item {0}: {1}", _id, result.Message);
            return Task.CompletedTask;
        }
    }

    public class StatusUI : EditableOptionsBase
    {
        public override string EditorTitle => "Status & restore";

        public override string EditorDescription => "What the plugin did, your ChapterDB allowance, and a way to undo the plugin's changes.";

        public StatusItem Connection { get; set; } = new StatusItem("API key", string.Empty);

        public StatusItem Allowance { get; set; } = new StatusItem("ChapterDB allowance", "Shown after the first lookup.");

        public StatusItem Budget { get; set; } = new StatusItem("This server's use", "Shown after the first sync.");

        public StatusItem Paused { get; set; } = new StatusItem("Sync", "Ready");

        public StatusItem LastRun { get; set; } = new StatusItem("Last sync", "Not run yet");

        public LabelItem Upgrade { get; set; } = new LabelItem(string.Empty) { IsVisible = false };

        public LabelItem Totals { get; set; } = new LabelItem(string.Empty);

        public ButtonItem ScanButton { get; set; } = new ButtonItem("Sync now") { Icon = IconNames.sync, Data1 = "ScanNow" };

        public ButtonItem RefreshButton { get; set; } = new ButtonItem("Refresh") { Icon = IconNames.refresh, Data1 = "Refresh" };

        public ButtonItem ScanUnpacedButton { get; set; } = new ButtonItem("Sync now without daily pacing")
        {
            Icon = IconNames.warning,
            Data1 = "ScanUnpaced",
            ConfirmationPrompt = "This sync ignores today's share and can use all of your remaining ChapterDB allowance at once.",
        };

        public SpacerItem Spacer1 { get; set; } = new SpacerItem();

        public CaptionItem ChangedCaption { get; set; } = new CaptionItem("Changed by the plugin");

        [DisplayName("Most recent first")]
        public GenericItemList Changed { get; set; } = new GenericItemList();

        public ButtonItem RestoreAllButton { get; set; } = new ButtonItem("Restore all originals")
        {
            Icon = IconNames.restore,
            Data1 = "RestoreAll",
            ConfirmationPrompt = "Put back the chapters every item had before the plugin first changed it? Items edited since then are left as they are.",
        };

        public ButtonItem ForceRestoreAllButton { get; set; } = new ButtonItem("Restore all, including edited items")
        {
            Icon = IconNames.warning,
            Data1 = "ForceRestoreAll",
            ConfirmationPrompt = "This also undoes later edits to chapters the plugin added (by you, Emby or other plugins). Continue?",
        };

        public StatusItem RestoreResult { get; set; } = new StatusItem("Restore", "Before uninstalling the plugin, use Restore all if you want its chapters removed.");
    }

    internal sealed class StatusView : PageView
    {
        private const int MaxShown = 200;
        private readonly Plugin _plugin;

        public StatusView(string pluginId, Plugin plugin)
            : base(pluginId)
        {
            _plugin = plugin;
            ShowSave = false;
            ContentData = new StatusUI();
            Load();
        }

        private StatusUI UI => (StatusUI)ContentData;

        private void Load()
        {
            var ui = UI;
            var state = _plugin.Service.State.Load();
            var hint = _plugin.Service.Credentials.Hint();
            ui.Connection.Status = hint == null ? ItemStatusUi.Warning : ItemStatusUi.Succeeded;
            ui.Connection.StatusText = hint == null ? "No key saved: add one on the ChapterDB settings page." : "Key ending " + hint + " (" + _plugin.Service.Settings.Get().ServerUrl + ")";

            var usageText = SettingsView.Allowance(state.Usage).Trim();
            ui.Allowance.StatusText = usageText.Length == 0 ? "Shown after the first lookup." : usageText + " Observed " + When(state.Usage.ObservedAt) + ".";
            ui.Allowance.Status = state.Usage?.Remaining is long left && state.Usage.Limit is long lim && lim > 0 && left < lim / 10 ? ItemStatusUi.Warning : ItemStatusUi.None;

            if (state.PausedUntil is DateTimeOffset until && until > DateTimeOffset.UtcNow)
            {
                ui.Paused.Status = ItemStatusUi.Warning;
                ui.Paused.StatusText = state.PausedReason;
            }
            else
            {
                ui.Paused.Status = ItemStatusUi.Succeeded;
                ui.Paused.StatusText = "Ready. Runs daily and after library scans (Scheduled Tasks > ChapterDB).";
            }

            var b = state.Budget;
            var settings = _plugin.Service.Settings.Get();
            ui.Budget.StatusText = b?.Window == null
                ? "Shown after the first sync."
                : (b.UsedThisWindow + " lookups this billing period" + (settings.MonthlyBudget > 0 ? " of this server's budget of " + settings.MonthlyBudget : string.Empty)
                    + (settings.SpreadEvenly && b.DayShare != null ? "; today's share " + b.DayShare + ", " + b.UsedToday + " used" : "; " + b.UsedToday + " today")
                    + ". New and unmatched files go first.");
            ui.ScanUnpacedButton.ConfirmationPrompt = UnpacedWarning(state, settings);
            ui.ScanUnpacedButton.IsVisible = settings.SpreadEvenly || settings.MaxLookupsPerRun > 0;

            var run = state.LastRun;
            if (run != null)
            {
                ui.LastRun.Status = run.StoppedReason != null ? ItemStatusUi.Warning : run.Errors > 0 ? ItemStatusUi.Warning : ItemStatusUi.Succeeded;
                ui.LastRun.StatusText = When(run.StartedAt) + ": " + run.Considered + " items checked, " + run.Lookups + " lookups (" + run.Requests + " requests), "
                    + run.Applied + " filled, " + run.Updated + " updated, " + run.Reapplied + " re-applied, " + run.QueuedForReview + " for review, "
                    + run.NoMatch + " not in ChapterDB yet, " + run.SkippedHasOwnData + " already had their own, " + run.SkippedNotDue + " not due, "
                    + run.Errors + " errors." + (run.CacheHits > 0 ? " " + run.CacheHits + " answered from saved results." : string.Empty)
                    + (run.IgnoredPacing ? " Run without daily pacing." : string.Empty)
                    + (run.StoppedReason != null ? " Stopped: " + run.StoppedReason : string.Empty);
            }

            ui.Upgrade.IsVisible = run?.Upgrade != null;
            ui.Upgrade.Text = run?.Upgrade?.Message ?? string.Empty;
            ui.Upgrade.HyperLink = run?.Upgrade?.Url;

            var items = state.Items.Values;
            ui.Totals.Text = string.Format(CultureInfo.InvariantCulture,
                "Library: {0} items changed by the plugin, {1} waiting for review, {2} not in ChapterDB yet, {3} with their own chapters, {4} can't be matched (no local file or runtime). Requests sent by this server in total: {5}.",
                items.Count(i => i.Owned.Count > 0), items.Count(i => i.Status == SyncStatus.Review), items.Count(i => i.Status == SyncStatus.NoMatch),
                items.Count(i => i.Status == SyncStatus.HasOwnData), items.Count(i => i.Status == SyncStatus.NotIdentifiable), state.LifetimeRequests);

            ui.Changed.Clear();
            // Items with the plugin's entries, and items whose latest change was a restore (so it can still be undone).
            var changed = items.Where(i => i.Owned.Count > 0 || i.History.LastOrDefault(h => !h.Reverted && h.Action != "Undone") is HistoryEntry h && !h.IsWrite);
            foreach (var r in changed.OrderByDescending(i => i.History.LastOrDefault()?.At ?? i.AppliedAt ?? DateTimeOffset.MinValue).Take(MaxShown))
            {
                string id = r.Id.ToString(CultureInfo.InvariantCulture);
                ui.Changed.Add(new GenericListItem
                {
                    PrimaryText = r.DisplayName ?? "Item " + id,
                    SecondaryText = (r.AppliedAt != null ? When(r.AppliedAt.Value) + " - " : string.Empty) + r.Message,
                    Icon = IconNames.bookmark,
                    IconMode = ItemListIconMode.SmallRegular,
                    Status = ItemStatusUi.Succeeded,
                    Button1 = new ButtonItem("History") { Icon = IconNames.history, Data1 = "History:" + id, Data2 = id },
                    Button2 = r.Owned.Count > 0 ? new ButtonItem("Restore original") { Icon = IconNames.restore, Data1 = "Restore:" + id, Data2 = id } : null,
                });
            }

            ui.RestoreAllButton.IsEnabled = items.Any(i => i.Owned.Count > 0);
            ui.ForceRestoreAllButton.IsEnabled = items.Any(i => i.Owned.Count > 0);
        }

        internal static string When(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        private static string UnpacedWarning(PluginState state, Storage.PluginSettings s)
        {
            var u = state.Usage;
            string left = u?.Remaining is long r
                ? "up to " + Math.Max(0, r - s.AllowanceReserve).ToString("N0", CultureInfo.InvariantCulture) + " of the " + r.ToString("N0", CultureInfo.InvariantCulture) + " requests left on your ChapterDB account"
                : "all of your remaining ChapterDB allowance";
            string budget = s.MonthlyBudget > 0 ? " (at most this server's monthly budget of " + s.MonthlyBudget + ")" : string.Empty;
            return "This sync ignores today's share and the per-run cap and can use " + left + budget
                + " right away. Later syncs this billing period then have less to work with. The reserve you set is still kept. Continue?";
        }

        public override Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            var engine = _plugin.Service.CreateEngine();
            var id = CommandId.Split(ref commandId, data);
            switch (commandId)
            {
                case "Refresh":
                    break;
                case "ScanNow":
                    if (string.IsNullOrEmpty(_plugin.Service.Credentials.GetKey()))
                    {
                        UI.Paused.Status = ItemStatusUi.Warning;
                        UI.Paused.StatusText = "Save an API key on the settings page first.";
                        return Task.FromResult<IPluginUIView>(this);
                    }

                    _plugin.AppHost.Resolve<ITaskManager>().QueueIfNotRunning<SyncTask>();
                    UI.Paused.Status = ItemStatusUi.InProgress;
                    UI.Paused.StatusText = "Sync started. Press Refresh to see results.";
                    return Task.FromResult<IPluginUIView>(this);
                case "ScanUnpaced":
                    if (string.IsNullOrEmpty(_plugin.Service.Credentials.GetKey()))
                    {
                        UI.Paused.Status = ItemStatusUi.Warning;
                        UI.Paused.StatusText = "Save an API key on the settings page first.";
                        return Task.FromResult<IPluginUIView>(this);
                    }

                    var tasks = _plugin.AppHost.Resolve<ITaskManager>();
                    if (tasks.ScheduledTasks.Any(t => t.ScheduledTask is SyncTask && t.State != TaskState.Idle))
                    {
                        UI.Paused.Status = ItemStatusUi.Warning;
                        UI.Paused.StatusText = "A sync is already running. Try again when it has finished.";
                        return Task.FromResult<IPluginUIView>(this);
                    }

                    _plugin.Service.RequestUnpacedRun();
                    tasks.QueueIfNotRunning<SyncTask>();
                    _plugin.Logger.Info("ChapterDB: sync without daily pacing requested by an administrator.");
                    UI.Paused.Status = ItemStatusUi.InProgress;
                    UI.Paused.StatusText = "Sync without daily pacing started. Press Refresh to see results.";
                    return Task.FromResult<IPluginUIView>(this);
                case "History":
                    return Task.FromResult<IPluginUIView>(new HistoryDialog(PluginId, _plugin, id));
                case "Restore":
                    Show(engine.Restore(id, force: false));
                    break;
                case "RestoreAll":
                    Show(engine.RestoreAll(force: false));
                    break;
                case "ForceRestoreAll":
                    Show(engine.RestoreAll(force: true));
                    break;
                default:
                    return base.RunCommand(itemId, commandId, data);
            }

            Load();
            return Task.FromResult<IPluginUIView>(this);
        }

        public override void OnDialogResult(IPluginUIView dialogView, bool completedOk, object data)
        {
            if (dialogView is HistoryDialog h && h.Result != null)
            {
                Show(h.Result);
            }

            Load();
            RaiseUIViewInfoChanged();
        }

        private void Show(SyncEngine.ActionResult r)
        {
            UI.RestoreResult.Status = r.Ok ? ItemStatusUi.Succeeded : ItemStatusUi.Warning;
            UI.RestoreResult.StatusText = r.Message;
            _plugin.Logger.Info("ChapterDB restore: {0}", r.Message);
        }
    }

    public class HistoryUI : EditableOptionsBase
    {
        public override string EditorTitle => "Change history";

        public override string EditorDescription =>
            "Every change the plugin made to this item, newest first. Undo puts the entries of the latest change back exactly as they were just before it, "
            + "including edits an approved replacement overwrote. Restore original (on the Status tab) goes back to before the plugin's first change.";

        [DisplayName("Changes")]
        public GenericItemList Entries { get; set; } = new GenericItemList();

        [DisplayName("Undo even if the entries were changed since")]
        [Description("Normally entries that were edited after the plugin's change are left alone.")]
        public bool Force { get; set; }
    }

    internal sealed class HistoryDialog : DialogView
    {
        private readonly Plugin _plugin;
        private readonly long _id;

        public HistoryDialog(string pluginId, Plugin plugin, long id)
            : base(pluginId)
        {
            _plugin = plugin;
            _id = id;
            OKButtonCaption = "Undo latest change";
            var ui = new HistoryUI();
            var history = plugin.Service.CreateEngine().History(id);
            foreach (var h in history)
            {
                ui.Entries.Add(new GenericListItem
                {
                    PrimaryText = StatusView.When(h.At) + " - " + h.Action + (h.Reverted ? " (undone)" : string.Empty),
                    SecondaryText = h.Summary + (h.IsWrite ? " (ChapterDB set " + h.SetId + " rev " + h.Revision + ")" : string.Empty),
                    IconMode = ItemListIconMode.NoIcons,
                    Status = h.Reverted || h.Action == "Undone" ? ItemStatusUi.None : h.IsWrite ? ItemStatusUi.Succeeded : ItemStatusUi.Warning,
                });
            }

            if (history.Count == 0)
            {
                ui.Entries.Add(new GenericListItem { PrimaryText = "No changes recorded.", IconMode = ItemListIconMode.NoIcons });
            }

            AllowOk = history.Any(h => !h.Reverted && h.Action != "Undone");
            ContentData = ui;
        }

        public SyncEngine.ActionResult Result { get; private set; }

        public override Task OnOkCommand(string providerId, string commandId, string data)
        {
            Result = _plugin.Service.CreateEngine().Undo(_id, ((HistoryUI)ContentData).Force);
            _plugin.Logger.Info("ChapterDB undo: item {0}: {1}", _id, Result.Message);
            return Task.CompletedTask;
        }
    }

    /// <summary>List buttons carry their item as "Command:123"; Emby passes only Data1 to RunCommand for list-item buttons.</summary>
    internal static class CommandId
    {
        public static long Split(ref string commandId, string data)
        {
            long id = 0;
            var i = commandId?.IndexOf(':') ?? -1;
            if (i > 0)
            {
                long.TryParse(commandId.Substring(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
                commandId = commandId.Substring(0, i);
            }
            else
            {
                long.TryParse(data, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            }

            return id;
        }
    }
}
