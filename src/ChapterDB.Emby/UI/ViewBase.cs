using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Events;
using MediaBrowser.Model.GenericEdit;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Plugins.UI;
using MediaBrowser.Model.Plugins.UI.Views;
using MediaBrowser.Model.Plugins.UI.Views.Enums;

namespace ChapterDB.Emby.UI
{
    /// <summary>Minimal base for Emby's declarative plugin UI views (MediaBrowser.Model.Plugins.UI).</summary>
    internal abstract class ViewBase : IPluginUIView, IPluginViewWithOptions
    {
        protected ViewBase(string pluginId)
        {
            PluginId = pluginId;
        }

        public event EventHandler<GenericEventArgs<IPluginUIView>> UIViewInfoChanged;

        public virtual string Caption => ContentData.EditorTitle;

        public virtual string SubCaption => ContentData.EditorDescription;

        public string PluginId { get; }

        public IEditableObject ContentData { get; set; }

        public UserDto User { get; set; }

        public string RedirectViewUrl { get; set; }

        public Uri HelpUrl { get; set; }

        public QueryCloseAction QueryCloseAction { get; set; }

        public WizardHidingBehavior WizardHidingBehavior { get; set; }

        public CompactViewAppearance CompactViewAppearance { get; set; }

        public DialogSize DialogSize { get; set; }

        public string OKButtonCaption { get; set; }

        public DialogAction PrimaryDialogAction { get; set; }

        public virtual PluginViewOptions ViewOptions => new PluginViewOptions
        {
            HelpUrl = HelpUrl,
            CompactViewAppearance = CompactViewAppearance,
            QueryCloseAction = QueryCloseAction,
            DialogSize = DialogSize,
            OKButtonCaption = OKButtonCaption,
            PrimaryDialogAction = PrimaryDialogAction,
            WizardHidingBehavior = WizardHidingBehavior,
        };

        public virtual bool IsCommandAllowed(string commandKey) => true;

        public virtual Task<IPluginUIView> RunCommand(string itemId, string commandId, string data) => Task.FromResult<IPluginUIView>(null);

        public virtual Task Cancel() => Task.CompletedTask;

        public virtual void OnDialogResult(IPluginUIView dialogView, bool completedOk, object data)
        {
        }

        protected void RaiseUIViewInfoChanged() => UIViewInfoChanged?.Invoke(this, new GenericEventArgs<IPluginUIView>(this));

        /// <summary>Runs slow work off the request thread and pushes the updated page when done.</summary>
        protected void RunInBackground(Func<Task> work)
        {
            Task.Run(async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Plugin.Instance?.Logger.ErrorException("ChapterDB page action failed", ex);
                }

                RaiseUIViewInfoChanged();
            });
        }
    }

    internal abstract class PageView : ViewBase, IPluginPageView
    {
        protected PageView(string pluginId)
            : base(pluginId)
        {
        }

        public bool ShowSave { get; set; } = true;

        public bool ShowBack { get; set; }

        public bool AllowSave { get; set; } = true;

        public bool AllowBack { get; set; } = true;

        public virtual Task<IPluginUIView> OnSaveCommand(string itemId, string commandId, string data) => Task.FromResult<IPluginUIView>(this);
    }

    internal abstract class DialogView : ViewBase, IPluginDialogView
    {
        protected DialogView(string pluginId)
            : base(pluginId)
        {
        }

        public bool AllowCancel { get; set; } = true;

        public bool AllowOk { get; set; } = true;

        public virtual bool ShowDialogFullScreen => false;

        public virtual Task OnCancelCommand() => Task.CompletedTask;

        public virtual Task OnOkCommand(string providerId, string commandId, string data) => Task.CompletedTask;
    }

    internal sealed class TabController : IPluginUIPageController
    {
        private readonly Func<IPluginUIView> _factory;

        public TabController(string pluginId, string name, string displayName, Func<IPluginUIView> factory)
        {
            PluginId = pluginId;
            _factory = factory;
            PageInfo = new PluginPageInfo { Name = name, DisplayName = displayName };
        }

        public PluginPageInfo PageInfo { get; }

        public string PluginId { get; }

        public Task Initialize(CancellationToken token) => Task.CompletedTask;

        public Task<IPluginUIView> CreateDefaultPageView() => Task.FromResult(_factory());
    }

    internal sealed class MainPageController : IPluginUIPageController, IHasTabbedUIPages
    {
        private readonly Plugin _plugin;
        private readonly List<IPluginUIPageController> _tabs;

        public MainPageController(PluginInfo info, Plugin plugin)
        {
            _plugin = plugin;
            PluginId = info.Id;
            PageInfo = new PluginPageInfo
            {
                Name = "ChapterDB",
                DisplayName = "ChapterDB",
                EnableInMainMenu = true,
                MenuIcon = "bookmarks",
                IsMainConfigPage = true,
            };
            _tabs = new List<IPluginUIPageController>
            {
                new TabController(PluginId, "ChapterDBReview", "Review", () => new ReviewView(PluginId, _plugin)),
                new TabController(PluginId, "ChapterDBStatus", "Status & restore", () => new StatusView(PluginId, _plugin)),
            };
        }

        public PluginPageInfo PageInfo { get; }

        public string PluginId { get; }

        public IReadOnlyList<IPluginUIPageController> TabPageControllers => _tabs.AsReadOnly();

        public Task Initialize(CancellationToken token) => Task.CompletedTask;

        public Task<IPluginUIView> CreateDefaultPageView() => Task.FromResult<IPluginUIView>(new SettingsView(PluginId, _plugin));
    }
}
