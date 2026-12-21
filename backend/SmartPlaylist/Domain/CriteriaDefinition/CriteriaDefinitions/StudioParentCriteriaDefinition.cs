
using System;
using MediaBrowser.Controller.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
using System.Linq;
using System.Collections.Generic;
using SmartPlaylist.Extensions;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class StudioParentCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Studio (Tree Crawl)";

        public override CriteriaDefinitionType Type => StringDefinitionType.Instance;

        private const int MaxParentDepth = 16;

        public override Value GetValue(UserItem item)
        {
            if (item.Item is Video video)
            {
                return ArrayValue<StringValue>.Create(CollectStudios(video).Select(StringValue.Create).ToArray());
            }

            return Value.None;
        }

        private static HashSet<string> CollectStudios(BaseItem start)
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var item = start;
            int depth = 0;
            while (item != null && depth++ < MaxParentDepth)
            {
                if (item.SupportsStudios && item.Studios != null)
                {
                    foreach (var studio in item.Studios)
                    {
                        if (!string.IsNullOrEmpty(studio))
                        {
                            current.Add(studio);
                        }
                    }
                }
                item = item.Parent;
            }
            return current;
        }
    }
}