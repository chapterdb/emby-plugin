using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ChapterDB.Emby.Core.Api;
using ChapterDB.Emby.Core.Sync;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace ChapterDB.Emby
{
    /// <summary>Emby's side of <see cref="ILibraryAccess"/>: reads movies and episodes and their chapter lists.</summary>
    public sealed class EmbyLibrary : ILibraryAccess
    {
        private const int PageSize = 500;
        private readonly ILibraryManager _library;
        private readonly IItemRepository _items;

        public EmbyLibrary(ILibraryManager library, IItemRepository items)
        {
            _library = library;
            _items = items;
        }

        /// <summary>Movie and TV library names, for the settings page.</summary>
        public List<string> LibraryNames()
            => _library.GetVirtualFolders()
                .Where(f => f.CollectionType == null || f.CollectionType == "movies" || f.CollectionType == "tvshows" || f.CollectionType == "mixed" || f.CollectionType == "homevideos")
                .Select(f => f.Name)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

        public IEnumerable<LibraryVideo> GetVideos(SyncOptions options)
        {
            var types = new List<string>();
            if (options.IncludeMovies)
            {
                types.Add("Movie");
            }

            if (options.IncludeEpisodes)
            {
                types.Add("Episode");
            }

            if (types.Count == 0)
            {
                yield break;
            }

            var folders = _library.GetVirtualFolders()
                .Where(f => options.Libraries.Count == 0 || options.Libraries.Contains(f.Name))
                .ToList();
            var ancestorIds = folders.Select(f => _library.GetInternalId(f.ItemId)).Where(id => id != 0).ToArray();
            if (options.Libraries.Count > 0 && ancestorIds.Length == 0)
            {
                yield break; // the chosen libraries no longer exist
            }

            // Take the IDs once, then load items in batches by ID: offset paging could skip or repeat
            // items while Emby adds or removes some during a long sync.
            var idQuery = new InternalItemsQuery
            {
                IncludeItemTypes = types.ToArray(),
                Recursive = true,
                IsVirtualItem = false,
                EnableTotalRecordCount = false,
            };
            if (ancestorIds.Length > 0)
            {
                idQuery.AncestorIds = ancestorIds;
            }

            var ids = _library.GetInternalItemIds(idQuery).Distinct().OrderBy(id => id).ToArray();
            for (int start = 0; start < ids.Length; start += PageSize)
            {
                var batch = ids.Skip(start).Take(PageSize).ToArray();
                var page = _library.GetItemList(new InternalItemsQuery { ItemIds = batch, EnableTotalRecordCount = false })
                    .OrderBy(i => i.InternalId).ToArray();
                foreach (var item in page)
                {
                    var v = ToVideo(item, folders.FirstOrDefault()?.Name);
                    if (v != null)
                    {
                        yield return v;
                    }
                }


            }
        }

        public LibraryVideo GetVideo(long id) => ToVideo(_library.GetItemById(id), null);

        public List<ChapterEntry> GetChapters(long id)
        {
            var item = _library.GetItemById(id);
            if (item == null)
            {
                return null;
            }

            return (_items.GetChapters(item) ?? new List<ChapterInfo>()).Select(c => new ChapterEntry
            {
                StartTicks = c.StartPositionTicks,
                Name = c.Name,
                MarkerType = (int)c.MarkerType,
                ImagePath = c.ImagePath,
                ImageDateModified = c.ImageDateModified,
            }).ToList();
        }

        public void SaveChapters(long id, List<ChapterEntry> entries)
        {
            var list = new List<ChapterInfo>();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                list.Add(new ChapterInfo
                {
                    StartPositionTicks = e.StartTicks,
                    Name = e.Name,
                    MarkerType = (MarkerType)e.MarkerType,
                    ImagePath = e.ImagePath,
                    ImageDateModified = e.ImageDateModified,
                    ChapterIndex = i,
                });
            }

            _items.SaveChapters(id, list);
        }

        private static LibraryVideo ToVideo(BaseItem item, string libraryName)
        {
            if (!(item is Movie) && !(item is Episode))
            {
                return null;
            }

            bool local = !item.IsShortcut && (item.PathProtocol == null || item.PathProtocol == MediaProtocol.File) && !string.IsNullOrEmpty(item.Path);
            long size = item.Size;
            if (local && size <= 0)
            {
                try
                {
                    size = new FileInfo(item.Path).Length;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    size = 0;
                }
            }

            return new LibraryVideo
            {
                Id = item.InternalId,
                DisplayName = Display(item),
                Path = item.Path,
                Size = size,
                DateModifiedTicks = item.DateModified.UtcTicks,
                RunTimeTicks = item.RunTimeTicks,
                Title = Identify(item),
                LibraryName = libraryName,
                HasLocalFile = local,
            };
        }

        private static string Display(BaseItem item)
        {
            if (item is Episode ep)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} S{1:00}E{2:00} {3}", ep.SeriesName, ep.ParentIndexNumber ?? 0, ep.IndexNumber ?? 0, ep.Name).Trim();
            }

            return item.ProductionYear != null ? item.Name + " (" + item.ProductionYear + ")" : item.Name;
        }

        /// <summary>Only provider identifiers and episode numbers: never names or paths.</summary>
        internal static TitleIdentity Identify(BaseItem item)
        {
            if (item is Episode ep)
            {
                var series = ep.Series;
                return new TitleIdentity
                {
                    MediaType = "episode",
                    TmdbId = Int(series, "Tmdb"),
                    TvdbId = Int(series, "Tvdb"),
                    AnilistId = Int(series, "AniList"),
                    ImdbId = Str(series, "Imdb"),
                    Season = ep.ParentIndexNumber,
                    Episode = ep.IndexNumber,
                    EpisodeTmdbId = Int(ep, "Tmdb"),
                    EpisodeTvdbId = Int(ep, "Tvdb"),
                    EpisodeImdbId = Str(ep, "Imdb"),
                };
            }

            return new TitleIdentity
            {
                MediaType = "movie",
                TmdbId = Int(item, "Tmdb"),
                TvdbId = Int(item, "Tvdb"),
                AnilistId = Int(item, "AniList"),
                ImdbId = Str(item, "Imdb"),
            };
        }

        private static string Str(BaseItem item, string provider)
        {
            if (item?.ProviderIds == null)
            {
                return null;
            }

            return item.ProviderIds.TryGetValue(provider, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        }

        private static int? Int(BaseItem item, string provider)
            => int.TryParse(Str(item, provider), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : (int?)null;
    }
}
