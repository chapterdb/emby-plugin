using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ChapterDB.Emby.Core.Json;
using ChapterDB.Emby.Core.Sync;

namespace ChapterDB.Emby.Storage
{
    /// <summary>The plugin's settings, stored as JSON the plugin writes itself (independent of Emby's serializer).</summary>
    public sealed class PluginSettings
    {
        public const string DefaultServerUrl = "https://chapterdb.net";

        public string ServerUrl { get; set; } = DefaultServerUrl;

        public ApplyMode Mode { get; set; } = ApplyMode.FillEmptyExact;

        public bool WriteChapters { get; set; } = true;

        public bool WriteIntroMarkers { get; set; } = true;

        public bool WriteCreditsMarkers { get; set; } = true;

        public bool OfferReplacements { get; set; }

        public bool IncludeMovies { get; set; } = true;

        public bool IncludeEpisodes { get; set; } = true;

        public List<string> Libraries { get; set; } = new List<string>();

        public bool IncludePending { get; set; } = true;

        public bool AllowApproximate { get; set; } = true;

        public string Language { get; set; } = "und";

        public bool RunAfterLibraryScan { get; set; } = true;

        public int MaxLookupsPerRun { get; set; } = 500;

        public int MinRequestIntervalMs { get; set; } = 250;

        public int AllowanceReserve { get; set; }

        public bool RestoreOnRetraction { get; set; } = true;

        public bool AutoCorrections { get; set; } = true;

        public int MonthlyBudget { get; set; }

        public bool SpreadEvenly { get; set; } = true;

        public SyncOptions ToSyncOptions() => new SyncOptions
        {
            Mode = Mode,
            WriteChapters = WriteChapters,
            WriteIntroMarkers = WriteIntroMarkers,
            WriteCreditsMarkers = WriteCreditsMarkers,
            OfferReplacements = OfferReplacements,
            IncludeMovies = IncludeMovies,
            IncludeEpisodes = IncludeEpisodes,
            Libraries = new HashSet<string>(Libraries ?? new List<string>(), StringComparer.OrdinalIgnoreCase),
            IncludePending = IncludePending,
            AllowApproximate = AllowApproximate,
            Language = string.IsNullOrWhiteSpace(Language) ? "und" : Language.Trim(),
            MaxLookupsPerRun = Math.Max(0, MaxLookupsPerRun),
            MinRequestIntervalMs = Math.Max(100, MinRequestIntervalMs),
            AllowanceReserve = Math.Max(0, AllowanceReserve),
            RestoreOnRetraction = RestoreOnRetraction,
            AutoCorrections = AutoCorrections,
            MonthlyBudget = Math.Max(0, MonthlyBudget),
            SpreadEvenly = SpreadEvenly,
        };

        public string ToJson() => JsonText.Write(new Dictionary<string, object>
        {
            ["serverUrl"] = ServerUrl,
            ["mode"] = Mode.ToString(),
            ["writeChapters"] = WriteChapters,
            ["writeIntro"] = WriteIntroMarkers,
            ["writeCredits"] = WriteCreditsMarkers,
            ["offerReplacements"] = OfferReplacements,
            ["movies"] = IncludeMovies,
            ["episodes"] = IncludeEpisodes,
            ["libraries"] = (Libraries ?? new List<string>()).Cast<object>().ToList(),
            ["includePending"] = IncludePending,
            ["allowApproximate"] = AllowApproximate,
            ["language"] = Language,
            ["runAfterScan"] = RunAfterLibraryScan,
            ["maxLookups"] = MaxLookupsPerRun,
            ["minIntervalMs"] = MinRequestIntervalMs,
            ["reserve"] = AllowanceReserve,
            ["restoreOnRetraction"] = RestoreOnRetraction,
            ["autoCorrections"] = AutoCorrections,
            ["monthlyBudget"] = MonthlyBudget,
            ["spreadEvenly"] = SpreadEvenly,
        }, indent: true);

        public static PluginSettings FromJson(string json)
        {
            var o = JsonText.Parse(json);
            var d = new PluginSettings();
            d.ServerUrl = JsonGet.Str(o, "serverUrl") ?? d.ServerUrl;
            if (Enum.TryParse(JsonGet.Str(o, "mode"), out ApplyMode mode))
            {
                d.Mode = mode;
            }

            d.WriteChapters = JsonGet.Bool(o, "writeChapters") ?? d.WriteChapters;
            d.WriteIntroMarkers = JsonGet.Bool(o, "writeIntro") ?? d.WriteIntroMarkers;
            d.WriteCreditsMarkers = JsonGet.Bool(o, "writeCredits") ?? d.WriteCreditsMarkers;
            d.OfferReplacements = JsonGet.Bool(o, "offerReplacements") ?? d.OfferReplacements;
            d.IncludeMovies = JsonGet.Bool(o, "movies") ?? d.IncludeMovies;
            d.IncludeEpisodes = JsonGet.Bool(o, "episodes") ?? d.IncludeEpisodes;
            d.Libraries = (JsonGet.Arr(o, "libraries") ?? new List<object>()).OfType<string>().ToList();
            d.IncludePending = JsonGet.Bool(o, "includePending") ?? d.IncludePending;
            d.AllowApproximate = JsonGet.Bool(o, "allowApproximate") ?? d.AllowApproximate;
            d.Language = JsonGet.Str(o, "language") ?? d.Language;
            d.RunAfterLibraryScan = JsonGet.Bool(o, "runAfterScan") ?? d.RunAfterLibraryScan;
            d.MaxLookupsPerRun = (int)(JsonGet.Long(o, "maxLookups") ?? d.MaxLookupsPerRun);
            d.MinRequestIntervalMs = (int)(JsonGet.Long(o, "minIntervalMs") ?? d.MinRequestIntervalMs);
            d.AllowanceReserve = (int)(JsonGet.Long(o, "reserve") ?? d.AllowanceReserve);
            d.RestoreOnRetraction = JsonGet.Bool(o, "restoreOnRetraction") ?? d.RestoreOnRetraction;
            d.AutoCorrections = JsonGet.Bool(o, "autoCorrections") ?? d.AutoCorrections;
            d.MonthlyBudget = (int)(JsonGet.Long(o, "monthlyBudget") ?? d.MonthlyBudget);
            d.SpreadEvenly = JsonGet.Bool(o, "spreadEvenly") ?? d.SpreadEvenly;
            return d;
        }
    }

    public sealed class SettingsStore
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private PluginSettings _cached;
        private DateTime _cachedStamp;

        public SettingsStore(string path)
        {
            _path = path;
        }

        public PluginSettings Get()
        {
            lock (_lock)
            {
                var stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
                if (_cached == null || stamp != _cachedStamp)
                {
                    _cachedStamp = stamp; // picks up edits made to the file while the server runs
                    try
                    {
                        _cached = File.Exists(_path) ? PluginSettings.FromJson(File.ReadAllText(_path)) : new PluginSettings();
                    }
                    catch (Exception ex) when (ex is FormatException || ex is IOException)
                    {
                        _cached = new PluginSettings();
                    }
                }

                return _cached;
            }
        }

        public void Save(PluginSettings settings)
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                FileUtil.WriteAtomic(_path, settings.ToJson(), ownerOnly: false);
                _cached = settings;
                _cachedStamp = File.GetLastWriteTimeUtc(_path);
            }
        }
    }

    /// <summary>
    /// The API key, kept apart from the settings so it is never sent to the browser with the settings
    /// page. Stored in the Emby server's data folder; on Linux and macOS the file is made readable by the
    /// server account only.
    /// </summary>
    public sealed class CredentialStore
    {
        private readonly string _path;
        private readonly object _lock = new object();

        public CredentialStore(string path)
        {
            _path = path;
        }

        public string GetKey()
        {
            lock (_lock)
            {
                try
                {
                    return File.Exists(_path) ? JsonGet.Str(JsonText.Parse(File.ReadAllText(_path)), "apiKey") : null;
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException)
                {
                    return null;
                }
            }
        }

        /// <summary>"…a1b2" for display, or null when no key is stored.</summary>
        public string Hint()
        {
            var k = GetKey();
            return string.IsNullOrEmpty(k) ? null : "…" + k.Substring(Math.Max(0, k.Length - 4));
        }

        public void SetKey(string key)
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                FileUtil.WriteAtomic(_path, JsonText.Write(new Dictionary<string, object> { ["apiKey"] = key.Trim() }), ownerOnly: true);
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }
            }
        }
    }

    internal static class FileUtil
    {
        public static void WriteAtomic(string path, string content, bool ownerOnly)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            if (ownerOnly)
            {
                TryRestrictToOwner(tmp);
            }

            if (File.Exists(path))
            {
                File.Replace(tmp, path, null);
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        /// <summary>chmod 600 on Unix (File.SetUnixFileMode on .NET 7+, libc chmod before that); a no-op on Windows.</summary>
        private static void TryRestrictToOwner(string path)
        {
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Unix && Environment.OSVersion.Platform != PlatformID.MacOSX)
                {
                    return;
                }

                var modeType = Type.GetType("System.IO.UnixFileMode, System.Runtime") ?? typeof(File).Assembly.GetType("System.IO.UnixFileMode");
                var method = modeType == null ? null : typeof(File).GetMethod("SetUnixFileMode", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), modeType }, null);
                const int UserRead = 256, UserWrite = 128; // 0600
                if (method != null)
                {
                    method.Invoke(null, new object[] { path, Enum.ToObject(modeType, UserRead | UserWrite) });
                }
                else
                {
                    Chmod(path, UserRead | UserWrite); // runtimes older than .NET 7
                }
            }
            catch (Exception)
            {
                // best effort: the data folder is already private to the Emby server account on standard installs
            }
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
        private static extern int Chmod(string path, int mode);
    }
}
