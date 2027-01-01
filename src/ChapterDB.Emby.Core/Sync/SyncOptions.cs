using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace ChapterDB.Emby.Core.Sync
{
    public enum ApplyMode
    {
        /// <summary>Nothing is written automatically; every match waits in the review list.</summary>
        [Description("Preview only: nothing changes until I approve it")]
        ReviewEverything = 0,

        /// <summary>Default. Exact and confirmed matches fill items that have no chapters or markers of that
        /// kind yet; everything else waits in the review list.</summary>
        [Description("Fill empty items with exact matches; I review the rest (recommended)")]
        FillEmptyExact = 1,
    }

    /// <summary>The settings the sync engine runs with (the plugin page maps onto this).</summary>
    public sealed class SyncOptions
    {
        public ApplyMode Mode { get; set; } = ApplyMode.FillEmptyExact;

        public bool WriteChapters { get; set; } = true;

        public bool WriteIntroMarkers { get; set; } = true;

        public bool WriteCreditsMarkers { get; set; } = true;

        /// <summary>Also look up items that already have their own chapters and offer ChapterDB's
        /// version in the review list. Off by default: it costs lookups and such items rarely need it.</summary>
        public bool OfferReplacements { get; set; }

        public bool IncludeMovies { get; set; } = true;

        public bool IncludeEpisodes { get; set; } = true;

        /// <summary>Library names to scan; empty means all movie and TV libraries.</summary>
        public HashSet<string> Libraries { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IncludePending { get; set; } = true;

        /// <summary>Ask for runtime-based candidates too. They are never applied without review.</summary>
        public bool AllowApproximate { get; set; } = true;

        public string Language { get; set; } = "und";

        /// <summary>Lookups per run; 0 = no cap. The rest continue on the next run.</summary>
        public int MaxLookupsPerRun { get; set; } = 500;

        public int MinRequestIntervalMs { get; set; } = 250;

        /// <summary>Stop a run when the reported allowance left drops to this, keeping some for other tools.</summary>
        public int AllowanceReserve { get; set; }

        /// <summary>When ChapterDB withdraws a set the plugin applied (and nobody edited it since), put back what was there before.</summary>
        public bool RestoreOnRetraction { get; set; } = true;

        public int AppliedRecheckDays { get; set; } = 60;

        /// <summary>Update the plugin's own, unedited entries when ChapterDB publishes a verified correction.</summary>
        public bool AutoCorrections { get; set; } = true;

        /// <summary>Lookups this server may make per billing window; 0 = the account's allowance.</summary>
        public int MonthlyBudget { get; set; }

        /// <summary>Spread lookups evenly over the days left until the allowance resets.</summary>
        public bool SpreadEvenly { get; set; } = true;

        public int ReviewRecheckDays { get; set; } = 7;

        /// <summary>Applied when the server gives no hint: days to wait after 1, 2, 3, ... consecutive misses.</summary>
        public int[] MissScheduleDays { get; set; } = { 1, 3, 7, 14, 30 };
    }
}
