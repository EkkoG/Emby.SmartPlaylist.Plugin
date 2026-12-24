using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Contracts;

namespace SmartPlaylist.Domain
{
    public enum GroupByMode
    {
        None = 0,
        Series = 1,
        Album = 2,
        Artist = 3,
        Director = 4,
        Genre = 5,
        Studio = 6
    }

    public class SmartPlaylistGroupOptions
    {
        internal static Func<User, BaseItem, bool> IsPlayedResolver;
        internal static Func<BaseItem, string> DirectorResolver;

        public static readonly SmartPlaylistGroupOptions Default = new SmartPlaylistGroupOptions();

        public SmartPlaylistGroupOptions()
        {
            SkipSpecialsInNextUp = true;
            GroupBy = GroupByMode.None;
        }

        public SmartPlaylistGroupOptions(SmartPlaylistGroupOptionsDto dto)
        {
            if (dto == null)
            {
                SkipSpecialsInNextUp = true;
                GroupBy = GroupByMode.None;
                return;
            }

            NextUpPerSeries = dto.NextUpPerSeries;
            SkipSpecialsInNextUp = dto.SkipSpecialsInNextUp;
            GroupBy = Enum.TryParse(dto.GroupBy ?? "None", true, out GroupByMode parsed)
                && Enum.IsDefined(typeof(GroupByMode), parsed)
                ? parsed
                : GroupByMode.None;
            MaxItemsPerGroup = dto.MaxItemsPerGroup > 0 ? dto.MaxItemsPerGroup : 0;
        }

        public bool NextUpPerSeries { get; }
        public bool SkipSpecialsInNextUp { get; }
        public GroupByMode GroupBy { get; }
        public int MaxItemsPerGroup { get; }

        public bool HasPerGroupCap => GroupBy != GroupByMode.None && MaxItemsPerGroup > 0;
        public bool HasAnyGrouping => NextUpPerSeries || HasPerGroupCap;

        public SmartPlaylistGroupOptionsDto ToDto()
        {
            return new SmartPlaylistGroupOptionsDto
            {
                NextUpPerSeries = NextUpPerSeries,
                SkipSpecialsInNextUp = SkipSpecialsInNextUp,
                GroupBy = GroupBy.ToString(),
                MaxItemsPerGroup = MaxItemsPerGroup
            };
        }

        /// <summary>
        /// For Episode items, selects the single next unwatched episode per series
        /// (first unwatched episode after the highest watched episode, or earliest unwatched episode).
        /// Non-Episode items pass through untouched.
        /// </summary>
        public BaseItem[] ApplyNextUpPerSeries(BaseItem[] items, User user)
        {
            if (!NextUpPerSeries || items == null || items.Length == 0)
            {
                return items ?? Array.Empty<BaseItem>();
            }

            var result = new List<BaseItem>();
            var episodesBySeries = new Dictionary<string, List<Episode>>(StringComparer.OrdinalIgnoreCase);
            var seriesOrder = new List<string>();

            foreach (var item in items)
            {
                if (item == null) continue;
                if (item is Episode ep)
                {
                    if (SkipSpecialsInNextUp && ep.ParentIndexNumber.HasValue && ep.ParentIndexNumber.Value == 0)
                    {
                        continue;
                    }

                    var key = GetSeriesGroupKey(ep);
                    if (!episodesBySeries.TryGetValue(key, out var list))
                    {
                        list = new List<Episode>();
                        episodesBySeries[key] = list;
                        seriesOrder.Add(key);
                    }
                    list.Add(ep);
                }
                else
                {
                    result.Add(item);
                }
            }

            foreach (var key in seriesOrder)
            {
                var ordered = episodesBySeries[key]
                    .OrderBy(e => e.ParentIndexNumber ?? int.MaxValue)
                    .ThenBy(e => e.IndexNumber ?? int.MaxValue)
                    .ThenBy(e => e.PremiereDate ?? DateTimeOffset.MaxValue)
                    .ThenBy(e => e.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int lastWatchedIdx = -1;
                (int Season, int Ep)? lastWatchedNumbered = null;
                bool hasNumberedEpisodes = false;
                var playedFlags = new bool[ordered.Count];
                for (int i = 0; i < ordered.Count; i++)
                {
                    var ep = ordered[i];
                    playedFlags[i] = ResolveIsPlayed(user, ep);
                    bool isNumbered = ep.ParentIndexNumber.HasValue && ep.IndexNumber.HasValue;
                    if (isNumbered)
                    {
                        hasNumberedEpisodes = true;
                    }

                    if (playedFlags[i])
                    {
                        if (isNumbered)
                        {
                            lastWatchedNumbered = (ep.ParentIndexNumber.Value, ep.IndexNumber.Value);
                            lastWatchedIdx = i;
                        }
                        else if (!hasNumberedEpisodes)
                        {
                            lastWatchedIdx = i;
                        }
                    }
                }

                Episode nextUp = null;
                if (lastWatchedNumbered.HasValue)
                {
                    var watchedKey = lastWatchedNumbered.Value;
                    for (int i = lastWatchedIdx + 1; i < ordered.Count; i++)
                    {
                        if (playedFlags[i]) continue;
                        var cand = ordered[i];
                        // Skip duplicate multi-version copies of the exact same watched episode.
                        if (cand.ParentIndexNumber.HasValue && cand.IndexNumber.HasValue
                            && cand.ParentIndexNumber.Value == watchedKey.Season
                            && cand.IndexNumber.Value == watchedKey.Ep)
                        {
                            continue;
                        }
                        nextUp = cand;
                        break;
                    }
                }
                else if (lastWatchedIdx >= 0)
                {
                    for (int i = lastWatchedIdx + 1; i < ordered.Count; i++)
                    {
                        if (!playedFlags[i])
                        {
                            nextUp = ordered[i];
                            break;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        if (!playedFlags[i])
                        {
                            nextUp = ordered[i];
                            break;
                        }
                    }
                }

                if (nextUp != null)
                {
                    result.Add(nextUp);
                }
            }

            return result.ToArray();
        }

        /// <summary>
        /// Caps the number of items per group while preserving the input ordering.
        /// Call AFTER sorting or shuffling and BEFORE Limit.Take(MaxItems).
        /// </summary>
        public BaseItem[] ApplyPerGroupCap(BaseItem[] items, int? maxTotalItems = null)
        {
            if (!HasPerGroupCap || items == null || items.Length == 0)
            {
                return items ?? Array.Empty<BaseItem>();
            }

            if (maxTotalItems.HasValue && maxTotalItems.Value <= 0)
            {
                return Array.Empty<BaseItem>();
            }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<BaseItem>(maxTotalItems.HasValue ? Math.Min(items.Length, maxTotalItems.Value) : items.Length);

            foreach (var item in items)
            {
                if (item == null) continue;
                var key = GetGroupKey(item, GroupBy);
                counts.TryGetValue(key, out var count);
                if (count < MaxItemsPerGroup)
                {
                    counts[key] = count + 1;
                    kept.Add(item);
                    if (maxTotalItems.HasValue && kept.Count >= maxTotalItems.Value)
                    {
                        break;
                    }
                }
            }

            return kept.ToArray();
        }

        private static bool ResolveIsPlayed(User user, BaseItem item)
        {
            var resolver = IsPlayedResolver;
            if (resolver != null)
            {
                return resolver(user, item);
            }

            if (user == null || item == null || BaseItem.UserDataManager == null)
            {
                return false;
            }

            var ud = BaseItem.UserDataManager.GetUserData(user, item);
            return ud != null && ud.Played;
        }

        private static string GetSeriesGroupKey(Episode ep)
        {
            if (ep.SeriesId > 0)
            {
                return "series-id:" + ep.SeriesId;
            }

            if (!string.IsNullOrWhiteSpace(ep.SeriesName))
            {
                return "series-name:" + ep.SeriesName.Trim();
            }

            var parentName = ep.Parent?.Name;
            if (!string.IsNullOrWhiteSpace(parentName))
            {
                return "parent:" + parentName.Trim();
            }

            return $"__ungrouped:{ep.InternalId}:{ep.Id}";
        }

        private static string GetGroupKey(BaseItem item, GroupByMode mode)
        {
            string uniqueFallback = $"__ungrouped:{item.InternalId}:{item.Id}";

            switch (mode)
            {
                case GroupByMode.Series:
                    if (item is Episode ep)
                    {
                        return GetSeriesGroupKey(ep);
                    }
                    if (item is Season season && season.SeriesId > 0)
                    {
                        return "series-id:" + season.SeriesId;
                    }
                    return uniqueFallback;

                case GroupByMode.Album:
                    if (!string.IsNullOrWhiteSpace(item.Album))
                    {
                        return "album:" + item.Album.Trim();
                    }
                    return uniqueFallback;

                case GroupByMode.Artist:
                    if (item is Audio audio)
                    {
                        var artist = audio.Artists?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                                     ?? audio.AlbumArtists?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                        if (!string.IsNullOrWhiteSpace(artist))
                        {
                            return "artist:" + artist.Trim();
                        }
                    }
                    return uniqueFallback;

                case GroupByMode.Director:
                    var director = ResolvePrimaryDirector(item);
                    return !string.IsNullOrWhiteSpace(director) ? "director:" + director.Trim() : uniqueFallback;

                case GroupByMode.Genre:
                    var genre = item.Genres?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                    return !string.IsNullOrWhiteSpace(genre) ? "genre:" + genre.Trim() : uniqueFallback;

                case GroupByMode.Studio:
                    var studio = item.Studios?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                    return !string.IsNullOrWhiteSpace(studio) ? "studio:" + studio.Trim() : uniqueFallback;

                default:
                    return uniqueFallback;
            }
        }

        private static string ResolvePrimaryDirector(BaseItem item)
        {
            var resolver = DirectorResolver;
            if (resolver != null)
            {
                return resolver(item);
            }

            try
            {
                var lm = Plugin.Instance?.LibraryManager;
                if (lm != null)
                {
                    var people = lm.GetItemPeople(item);
                    var dir = people?.FirstOrDefault(p => p != null && p.Type == PersonType.Director && !string.IsNullOrWhiteSpace(p.Name));
                    if (dir != null)
                    {
                        return dir.Name;
                    }
                }
            }
            catch
            {
                // Ignore transient lookup failures and treat item as ungrouped.
            }

            return null;
        }
    }
}
