using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Services.SmartPlaylist
{
    public class SmartPlaylistValidator
    {
        private static readonly Regex HtmlTagRegex = new Regex(
            @"<[^>]+>",
            RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(250));

        public void Validate(SmartPlaylistDto smartPlaylist)
        {
            if (smartPlaylist == null)
            {
                throw new Exception("SmartPlaylist payload is missing.");
            }

            var errorProps = new List<string>();
            if (!ValidateId(smartPlaylist)) errorProps.Add("SmartPlaylistId");
            if (!ValidateName(smartPlaylist)) errorProps.Add("SmartPlaylistName");
            if (!ValidateCriteriaValue(smartPlaylist)) errorProps.Add("RuleCriteriaValue");
            if (!ValidateMaxItemsLimit(smartPlaylist)) errorProps.Add("MaxItemsLimit");
            if (!ValidateGroupOptions(smartPlaylist)) errorProps.Add("GroupOptions");
            if (!ValidateSourceNotSelf(smartPlaylist)) errorProps.Add("Source");

            if (errorProps.Any())
                throw new Exception(
                    $"Validation of {nameof(SmartPlaylistDto)} failed for: {string.Join(",", errorProps)}");

            smartPlaylist.Notes = SanitizeNotes(smartPlaylist.Notes);

            if (string.Equals(smartPlaylist.SmartType, "collection", StringComparison.OrdinalIgnoreCase))
            {
                smartPlaylist.SortJob = Contracts.SortJobDto.Default;
                smartPlaylist.NewItemOrder = Contracts.SmartPlaylistNewItemOrderDto.Default;
            }
            else if (string.Equals(smartPlaylist.UpdateType, "live", StringComparison.OrdinalIgnoreCase))
            {
                smartPlaylist.NewItemOrder = Contracts.SmartPlaylistNewItemOrderDto.Default;
            }
        }

        public static string SanitizeNotes(string notes)
        {
            if (string.IsNullOrEmpty(notes))
            {
                return string.Empty;
            }

            // Strip HTML tags so stored Notes cannot carry executable markup.
            var stripped = HtmlTagRegex.Replace(notes, string.Empty);
            stripped = WebUtility.HtmlDecode(stripped);
            stripped = HtmlTagRegex.Replace(stripped, string.Empty);
            return stripped.Length > 2000 ? stripped.Substring(0, 2000) : stripped;
        }

        private static bool ValidateId(SmartPlaylistDto smartPlaylist)
        {
            return !string.IsNullOrWhiteSpace(smartPlaylist.Id) && Guid.TryParse(smartPlaylist.Id, out _);
        }

        private static bool ValidateMaxItemsLimit(SmartPlaylistDto smartPlaylist)
        {
            if (smartPlaylist.Limit == null) return true;
            return smartPlaylist.Limit.HasLimit && smartPlaylist.Limit.MaxItems >= 1 || !smartPlaylist.Limit.HasLimit;
        }

        private static bool ValidateGroupOptions(SmartPlaylistDto smartPlaylist)
        {
            if (smartPlaylist.GroupOptions == null) return true;
            var groupBy = smartPlaylist.GroupOptions.GroupBy;
            var parsed = global::SmartPlaylist.Domain.GroupByMode.None;
            if (!string.IsNullOrWhiteSpace(groupBy))
            {
                if (!Enum.TryParse(groupBy, true, out parsed)
                    || !Enum.IsDefined(typeof(global::SmartPlaylist.Domain.GroupByMode), parsed))
                {
                    return false;
                }
            }

            if (parsed != global::SmartPlaylist.Domain.GroupByMode.None
                && smartPlaylist.GroupOptions.MaxItemsPerGroup < 1)
            {
                return false;
            }

            return true;
        }

        private static bool ValidateSourceNotSelf(SmartPlaylistDto smartPlaylist)
        {
            if (!string.Equals(smartPlaylist.SourceType, "Smart Playlist (Execute)", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (smartPlaylist.Source == null || string.IsNullOrWhiteSpace(smartPlaylist.Source.Id))
            {
                return true;
            }
            return !string.Equals(smartPlaylist.Source.Id, smartPlaylist.Id, StringComparison.OrdinalIgnoreCase);
        }

        public static bool ValidateCriteriaValue(SmartPlaylistDto smartPlaylist)
        {
            if (smartPlaylist?.RulesTree == null) return false;
            return smartPlaylist.RulesTree
                .Where(x => x?.Data?.Criteria != null)
                .All(x => x.Data.Criteria.Value is Value v && !v.IsNone);
        }

        public static bool ValidateCriteriaEmpty(SmartPlaylistDto smartPlaylist)
        {
            if (smartPlaylist?.RulesTree == null) return false;
            return smartPlaylist.RulesTree
                .Where(x => x?.Data?.Criteria != null)
                .All(x =>
                {
                    if (x.Data.Criteria.Value == null) return false;
                    if (x.Data.Criteria.Value is EmptyableValue emptyable) return !emptyable.IsEmpty;
                    return true;
                });
        }

        private static bool ValidateName(SmartPlaylistDto smartPlaylist)
        {
            return !string.IsNullOrWhiteSpace(smartPlaylist.Name);
        }
    }
}
