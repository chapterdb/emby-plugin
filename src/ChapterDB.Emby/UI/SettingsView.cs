using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using ChapterDB.Emby.Storage;
using ChapterDB.Emby.Tasks;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Common;
using Emby.Web.GenericEdit.Elements;
using Emby.Web.GenericEdit.Validation;
using MediaBrowser.Model.Attributes;
using MediaBrowser.Model.Plugins.UI.Views;
using MediaBrowser.Model.Tasks;
using ItemStatus = Emby.Web.GenericEdit.Elements.ItemStatus;

namespace ChapterDB.Emby.UI
{
    public class SettingsUI : EditableOptionsBase
    {
        public override string EditorTitle => "ChapterDB";

        public override string EditorDescription =>
            "Adds named chapters, intro and credits markers to your movies and episodes from the community database at chapterdb.net.\n"
            + "Files are recognised by a fingerprint computed on this server. Your media, file names and folder paths never leave it.";

        // Shown only when chapterdb.net lists a newer release (see ChapterDbService.Updates).
        public CaptionItem UpdateCaption { get; set; } = new CaptionItem("Update available") { IsVisible = false };

        public LabelItem UpdateNotes { get; set; } = new LabelItem(string.Empty) { IsVisible = false };

        public LabelItem UpdateHow { get; set; } = new LabelItem(
            "How to update: download the new ZIP from chapterdb.net (or GitHub), replace ChapterDB.Emby.dll in Emby's plugins folder, then restart Emby Server. Your settings and history are kept.")
        {
            HyperLink = UpdateIndex.DownloadPage,
            IsVisible = false,
        };

        public CaptionItem ConnectionCaption { get; set; } = new CaptionItem("1. Connect your ChapterDB account");

        [DisplayName("ChapterDB address")]
        [Description("Leave this as https://chapterdb.net unless you run your own ChapterDB server.")]
        public string ServerUrl { get; set; } = PluginSettings.DefaultServerUrl;

        [DisplayName("API key")]
        [Description("Create a key with the 'read' scope at chapterdb.net (Account > API keys), paste it here and press Save. It is stored on this server only and is never shown again. Leave empty to keep the saved key.")]
        [IsPassword]
        public string NewApiKey { get; set; }

        public StatusItem KeyStatus { get; set; } = new StatusItem("Saved key", "No key saved yet", ItemStatus.Warning);

        public ButtonItem TestButton { get; set; } = new ButtonItem("Test connection") { Icon = IconNames.wifi, Data1 = "TestConnection" };

        public StatusItem ConnectionStatus { get; set; } = new StatusItem("Connection", "Not tested yet", ItemStatus.None);

        public ButtonItem RemoveKeyButton { get; set; } = new ButtonItem("Remove saved key")
        {
            Icon = IconNames.delete,
            Data1 = "RemoveKey",
            ConfirmationPrompt = "Remove the saved ChapterDB API key from this server? Syncing stops until you add a key again.",
        };

        public SpacerItem Spacer1 { get; set; } = new SpacerItem();

        public CaptionItem WhatCaption { get; set; } = new CaptionItem("2. What the plugin adds");

        [DisplayName("When to change your library")]
        [Description("Recommended: items with no chapters (or no intro/credits markers) get exact matches automatically. Everything else, including any replacement of existing chapters, waits for you in the Review tab.")]
        public ApplyMode Mode { get; set; } = ApplyMode.FillEmptyExact;

        [DisplayName("Named chapters")]
        public bool WriteChapters { get; set; } = true;

        [DisplayName("Intro markers (Skip Intro)")]
        [Description("Added only where Emby has no intro markers yet, so Emby's own intro detection is never overwritten.")]
        public bool WriteIntroMarkers { get; set; } = true;

        [DisplayName("Credits markers")]
        [Description("Lets Emby apps offer 'Up next' or skip credits where supported.")]
        public bool WriteCreditsMarkers { get; set; } = true;

        [DisplayName("Apply verified corrections automatically")]
        [Description("When ChapterDB publishes a verified correction of a set the plugin applied, update the plugin's own entries, if nobody edited them. Every change is in the item's history and can be undone. Unverified or approximate corrections, a different set and anything you edited wait in the Review tab.")]
        public bool AutoCorrections { get; set; } = true;

        [DisplayName("Movies")]
        public bool IncludeMovies { get; set; } = true;

        [DisplayName("TV episodes")]
        public bool IncludeEpisodes { get; set; } = true;

        [DisplayName("Libraries")]
        [Description("Leave empty to include all movie and TV libraries.")]
        [EditMultilSelect]
        [SelectItemsSource(nameof(LibraryChoices))]
        public string Libraries { get; set; }

        [Browsable(false)]
        public IEnumerable<EditorSelectOption> LibraryChoices { get; set; } = new List<EditorSelectOption>();

        [DisplayName("Sync after each library scan")]
        [Description("New items get chapters shortly after Emby adds them. A daily sync also runs; change how often in Scheduled Tasks > ChapterDB. Extra runs don't use more of your allowance than the settings below allow.")]
        public bool RunAfterLibraryScan { get; set; } = true;

        public SpacerItem Spacer2 { get; set; } = new SpacerItem();

        public CaptionItem MatchingCaption { get; set; } = new CaptionItem("3. Matching");

        [DisplayName("Suggest matches from other releases of the same title")]
        [Description("Uses the runtime to find chapters recorded for a different copy of the same movie or episode. These suggestions are never applied without your review.")]
        public bool AllowApproximate { get; set; } = true;

        [DisplayName("Include chapter sets awaiting verification")]
        [Description("Newer community submissions that haven't been confirmed by enough people yet.")]
        public bool IncludePending { get; set; } = true;

        [DisplayName("Chapter name language")]
        [Description("A language code such as en, de or ja to use translated chapter names where available, or und for names as submitted.")]
        public string Language { get; set; } = "und";

        public SpacerItem Spacer3 { get; set; } = new SpacerItem();

        public CaptionItem BudgetCaption { get; set; } = new CaptionItem("4. ChapterDB allowance");

        public LabelItem BudgetLabel { get; set; } = new LabelItem(
            "Each lookup uses one request of your ChapterDB account's allowance. Items that already have chapters, items not due for a re-check and files answered from the plugin's saved results cost nothing. "
            + "New and unmatched files are looked up first.");

        // The last sync's upgrade offer from ChapterDB, when it stopped at the allowance (newer servers only).
        public LabelItem UpgradeLabel { get; set; } = new LabelItem(string.Empty) { IsVisible = false };

        // The server's plans (GET /v1/membership, no API key), or just the link until they're known.
        public LabelItem PlansLabel { get; set; } = new LabelItem("Compare plans") { HyperLink = UpgradeOffers.PlansUrl };

        [DisplayName("Spread lookups over the billing period")]
        [Description("Recommended. Uses an even daily share of what's left until your allowance resets, so a large library never uses a month's allowance in one night. A small backlog (up to a fifth of what's left) is done at once.")]
        public bool SpreadEvenly { get; set; } = true;

        [DisplayName("Monthly budget for this server")]
        [Description("Most lookups this server may use per billing period, for example to share one account between servers. 0 = your account's full allowance.")]
        [MinValue(0)]
        [MaxValue(10000000)]
        public int MonthlyBudget { get; set; }

        public SpacerItem Spacer5 { get; set; } = new SpacerItem();

        public CaptionItem AdvancedCaption { get; set; } = new CaptionItem("Advanced");

        [DisplayName("Offer ChapterDB chapters for items that already have chapters")]
        [Description("Costs one lookup per such item. Replacements always wait for your approval in the Review tab, and the previous chapters are kept for restore.")]
        [IsAdvanced]
        public bool OfferReplacements { get; set; }

        [DisplayName("Restore the previous chapters when ChapterDB withdraws a set")]
        [Description("Only for items the plugin changed and nobody edited since.")]
        [IsAdvanced]
        public bool RestoreOnRetraction { get; set; } = true;

        [DisplayName("Lookups per run")]
        [Description("A cap for each scheduled run, on top of the allowance settings. 0 means no cap.")]
        [MinValue(0)]
        [MaxValue(100000)]
        [IsAdvanced]
        public int MaxLookupsPerRun { get; set; } = 500;

        [DisplayName("Minimum time between requests (ms)")]
        [MinValue(100)]
        [MaxValue(10000)]
        [IsAdvanced]
        public int MinRequestIntervalMs { get; set; } = 250;

        [DisplayName("Keep this many requests of your allowance unused")]
        [Description("Stops a run early so other tools using the same ChapterDB account keep some allowance. 0 uses it all.")]
        [MinValue(0)]
        [MaxValue(1000000)]
        [IsAdvanced]
        public int AllowanceReserve { get; set; }

        public SpacerItem Spacer4 { get; set; } = new SpacerItem();

        public CaptionItem SyncCaption { get; set; } = new CaptionItem("Sync");

        public ButtonItem ScanButton { get; set; } = new ButtonItem("Sync now") { Icon = IconNames.sync, Data1 = "ScanNow" };

        public StatusItem ScanStatus { get; set; } = new StatusItem("Sync", "Results appear in the Status & restore tab.", ItemStatus.None);

        public LabelItem PrivacyLabel { get; set; } = new LabelItem(
            "Sent to ChapterDB for each lookup: the file's fingerprint (OpenSubtitles hash), its size and runtime, and the TMDB/TVDB/IMDb/AniList IDs and season/episode numbers Emby has for it. Nothing else. No telemetry. Details: PRIVACY.md in the plugin's repository.");

        protected override void Validate(ValidationContext context)
        {
            try
            {
                ChapterDbClient.NormalizeBaseUrl(ServerUrl);
            }
            catch (ChapterDbException ex)
            {
                context.AddValidationError(nameof(ServerUrl), ex.Message);
            }

            if (!string.IsNullOrWhiteSpace(Language) && !Regex.IsMatch(Language.Trim(), "^[a-zA-Z]{2,8}(-[a-zA-Z0-9]{1,8})*$"))
            {
                context.AddValidationError(nameof(Language), "Use a language code such as en, pt-BR or ja-Latn, or und.");
            }

            if (!string.IsNullOrWhiteSpace(NewApiKey) && (NewApiKey.Trim().Length < 16 || NewApiKey.Trim().Any(char.IsWhiteSpace)))
            {
                context.AddValidationError(nameof(NewApiKey), "That doesn't look like a ChapterDB API key. Copy the whole key from chapterdb.net.");
            }
        }
    }

    internal sealed class SettingsView : PageView
    {
        private readonly Plugin _plugin;

        public SettingsView(string pluginId, Plugin plugin)
            : base(pluginId)
        {
            _plugin = plugin;
            var s = plugin.Service.Settings.Get();
            var ui = new SettingsUI
            {
                ServerUrl = s.ServerUrl,
                Mode = s.Mode,
                WriteChapters = s.WriteChapters,
                WriteIntroMarkers = s.WriteIntroMarkers,
                WriteCreditsMarkers = s.WriteCreditsMarkers,
                IncludeMovies = s.IncludeMovies,
                IncludeEpisodes = s.IncludeEpisodes,
                Libraries = string.Join(",", s.Libraries),
                RunAfterLibraryScan = s.RunAfterLibraryScan,
                AllowApproximate = s.AllowApproximate,
                IncludePending = s.IncludePending,
                Language = s.Language,
                OfferReplacements = s.OfferReplacements,
                RestoreOnRetraction = s.RestoreOnRetraction,
                MaxLookupsPerRun = s.MaxLookupsPerRun,
                MinRequestIntervalMs = s.MinRequestIntervalMs,
                AllowanceReserve = s.AllowanceReserve,
                AutoCorrections = s.AutoCorrections,
                MonthlyBudget = s.MonthlyBudget,
                SpreadEvenly = s.SpreadEvenly,
            };
            try
            {
                ui.LibraryChoices = plugin.Service.Library.LibraryNames().Select(n => new EditorSelectOption { Value = n, Name = n }).ToList();
            }
            catch (Exception ex)
            {
                plugin.Logger.ErrorException("ChapterDB: couldn't list libraries", ex);
            }

            ContentData = ui;
            ShowKeyStatus();
            ShowUpgrade(ui, plugin.Service.State.Load().LastRun?.Upgrade);
            ShowPlans(ui, plugin.Service.PlansInBackground(() => { ShowPlans(UI, plugin.Service.PlansInBackground()); RaiseUIViewInfoChanged(); }));
            ShowUpdate(ui, plugin.Service.Updates.Saved().Update);
            // Opening the page checks again when the last check is over an hour old. It runs in the background, so the
            // page never waits; a result that arrives after the page was sent shows on the next visit.
            plugin.Service.CheckForUpdateInBackground(TimeSpan.FromHours(1), () => { ShowUpdate(UI, plugin.Service.Updates.Saved().Update); RaiseUIViewInfoChanged(); });
        }

        private static readonly Version Current = typeof(SettingsView).Assembly.GetName().Version;

        internal static void ShowUpdate(SettingsUI ui, UpdateInfo update)
        {
            bool show = UpdateIndex.IsNewer(update, Current);
            ui.UpdateCaption.IsVisible = ui.UpdateNotes.IsVisible = ui.UpdateHow.IsVisible = show;
            if (!show)
            {
                return;
            }

            ui.UpdateCaption.Caption = "Update available: ChapterDB " + update.Version + (update.Prerelease ? " (public beta)" : string.Empty)
                + (update.Date != null ? ", " + update.Date : string.Empty);
            ui.UpdateNotes.Text = "You have " + Current.ToString(3) + ". What's new: "
                + (update.Notes.Count > 0 ? string.Join(" · ", update.Notes) : "see the release notes.");
            ui.UpdateNotes.HyperLink = update.ReleaseUrl;
        }

        internal static void ShowUpgrade(SettingsUI ui, UpgradeOffer offer)
        {
            ui.UpgradeLabel.IsVisible = offer != null;
            ui.UpgradeLabel.Text = offer?.Message ?? string.Empty;
            ui.UpgradeLabel.HyperLink = offer?.Url;
        }

        internal static void ShowPlans(SettingsUI ui, List<MembershipPlan> plans)
        {
            string line = MembershipPlans.Describe(plans);
            ui.PlansLabel.Text = line == null ? "Compare plans" : line + " (compare plans)";
        }

        private SettingsUI UI => (SettingsUI)ContentData;

        public override Task<IPluginUIView> OnSaveCommand(string itemId, string commandId, string data)
        {
            var ui = UI;
            var s = new PluginSettings
            {
                ServerUrl = ChapterDbClient.NormalizeBaseUrl(ui.ServerUrl).ToString().TrimEnd('/'),
                Mode = ui.Mode,
                WriteChapters = ui.WriteChapters,
                WriteIntroMarkers = ui.WriteIntroMarkers,
                WriteCreditsMarkers = ui.WriteCreditsMarkers,
                IncludeMovies = ui.IncludeMovies,
                IncludeEpisodes = ui.IncludeEpisodes,
                Libraries = SplitList(ui.Libraries),
                RunAfterLibraryScan = ui.RunAfterLibraryScan,
                AllowApproximate = ui.AllowApproximate,
                IncludePending = ui.IncludePending,
                Language = string.IsNullOrWhiteSpace(ui.Language) ? "und" : ui.Language.Trim(),
                OfferReplacements = ui.OfferReplacements,
                RestoreOnRetraction = ui.RestoreOnRetraction,
                MaxLookupsPerRun = ui.MaxLookupsPerRun,
                MinRequestIntervalMs = ui.MinRequestIntervalMs,
                AllowanceReserve = ui.AllowanceReserve,
                AutoCorrections = ui.AutoCorrections,
                MonthlyBudget = ui.MonthlyBudget,
                SpreadEvenly = ui.SpreadEvenly,
            };
            _plugin.Service.Settings.Save(s);
            if (!string.IsNullOrWhiteSpace(ui.NewApiKey))
            {
                _plugin.Service.Credentials.SetKey(ui.NewApiKey);
                ui.NewApiKey = null; // never sent back to the browser
                ui.ConnectionStatus.StatusText = "New key saved. Press Test connection to check it.";
                ui.ConnectionStatus.Status = ItemStatus.None;
            }

            ui.ServerUrl = s.ServerUrl;
            ShowKeyStatus();
            return Task.FromResult<IPluginUIView>(this);
        }

        public override Task<IPluginUIView> RunCommand(string itemId, string commandId, string data)
        {
            var ui = UI;
            var typedKey = ui.NewApiKey;
            if (commandId == "TestConnection" || commandId == "RemoveKey" || commandId == "ScanNow")
            {
                ui.NewApiKey = null; // the page these commands return must never carry a key back to the browser
            }

            switch (commandId)
            {
                case "TestConnection":
                    // Answered in the request itself (at most 15 s): a page update pushed from a background task
                    // can arrive before Emby has attached the page and then be lost.
                    return TestAndReturnAsync(typedKey);
                case "RemoveKey":
                    _plugin.Service.Credentials.Clear();
                    ui.ConnectionStatus.Status = ItemStatus.None;
                    ui.ConnectionStatus.StatusText = "Key removed.";
                    ShowKeyStatus();
                    return Task.FromResult<IPluginUIView>(this);
                case "ScanNow":
                    if (string.IsNullOrEmpty(_plugin.Service.Credentials.GetKey()))
                    {
                        ui.ScanStatus.Status = ItemStatus.Warning;
                        ui.ScanStatus.StatusText = "Save an API key first.";
                        return Task.FromResult<IPluginUIView>(this);
                    }

                    _plugin.AppHost.Resolve<ITaskManager>().QueueIfNotRunning<SyncTask>();
                    ui.ScanStatus.Status = ItemStatus.InProgress;
                    ui.ScanStatus.StatusText = "Sync started. Progress: Scheduled Tasks > ChapterDB. Results: the Status & restore tab.";
                    return Task.FromResult<IPluginUIView>(this);
            }

            return base.RunCommand(itemId, commandId, data);
        }

        private async Task<IPluginUIView> TestAndReturnAsync(string typedKey)
        {
            await TestAsync(typedKey).ConfigureAwait(false);
            return this;
        }

        private async Task TestAsync(string typedKey)
        {
            var ui = UI;
            try
            {
                string saved = _plugin.Service.Credentials.GetKey();
                bool unsaved = !string.IsNullOrWhiteSpace(typedKey) && typedKey.Trim() != saved;
                string key = unsaved ? typedKey.Trim() : saved;
                var client = new ChapterDbClient(TestHttp, ui.ServerUrl, key, _plugin.Service.Version, TimeSpan.Zero);
                var info = await client.CheckKeyAsync(CancellationToken.None).ConfigureAwait(false);
                bool canRead = info.Scopes.Contains("read");
                ui.ConnectionStatus.Status = canRead ? ItemStatus.Succeeded : ItemStatus.Warning;
                ui.ConnectionStatus.StatusText = "Connected as " + info.Username + " (key \"" + info.KeyName + "\", scopes: " + string.Join(", ", info.Scopes) + ")."
                    + (canRead ? string.Empty : " This key lacks the 'read' scope the plugin needs: create a key with 'read'.")
                    + Allowance(client.LastUsage ?? _plugin.Service.State.Load().Usage)
                    + (unsaved ? " This was the key you typed: press Save to keep it." : string.Empty);
            }
            catch (ChapterDbException ex)
            {
                ui.ConnectionStatus.Status = ItemStatus.Failed;
                ui.ConnectionStatus.StatusText = ex.Message;
            }
            catch (Exception ex)
            {
                _plugin.Logger.ErrorException("ChapterDB connection test failed", ex);
                ui.ConnectionStatus.Status = ItemStatus.Failed;
                ui.ConnectionStatus.StatusText = "Couldn't reach ChapterDB: " + ex.Message;
            }
            finally
            {
                ui.TestButton.IsEnabled = true;
            }
        }

        private static readonly System.Net.Http.HttpClient TestHttp = new System.Net.Http.HttpClient(ChapterDbClient.CreateHandler()) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = ChapterDbClient.MaxResponseBytes };

        internal static string Allowance(UsageSnapshot u)
        {
            if (u?.Limit == null || u.Remaining == null)
            {
                return string.Empty;
            }

            string window = u.Window == "month" ? "this month" : u.Window == "day" ? "today" : "in this period";
            return " Allowance: " + u.Remaining.Value.ToString("N0", CultureInfo.InvariantCulture) + " of " + u.Limit.Value.ToString("N0", CultureInfo.InvariantCulture)
                + " requests left " + window + (u.ResetsAt != null ? " (resets " + u.ResetsAt.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC)" : string.Empty) + ".";
        }

        private void ShowKeyStatus()
        {
            var hint = _plugin.Service.Credentials.Hint();
            UI.KeyStatus.Status = hint == null ? ItemStatus.Warning : ItemStatus.Succeeded;
            UI.KeyStatus.StatusText = hint == null ? "No key saved yet" : "Key ending " + hint + " is saved on this server";
            UI.RemoveKeyButton.IsEnabled = hint != null;
        }

        internal static List<string> SplitList(string value)
            => (value ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
    }
}
