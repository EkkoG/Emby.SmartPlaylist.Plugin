using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Extensions;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class GenreParentCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Genre (Tree Crawl)";
        public override CriteriaDefinitionType Type => StringDefinitionType.Instance;

        private const int MaxParentDepth = 16;

        public override Value GetValue(UserItem item)
        {
            return ArrayValue<StringValue>.Create(CollectGenres(item.Item).Select(StringValue.Create).ToArray());
        }

        private static HashSet<string> CollectGenres(BaseItem start)
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var item = start;
            int depth = 0;
            while (item != null && depth++ < MaxParentDepth)
            {
                if (item.SupportsGenres && item.Genres != null)
                {
                    foreach (var genre in item.Genres)
                    {
                        if (!string.IsNullOrEmpty(genre))
                        {
                            current.Add(genre);
                        }
                    }
                }
                item = item.Parent;
            }
            return current;
        }
    }
}