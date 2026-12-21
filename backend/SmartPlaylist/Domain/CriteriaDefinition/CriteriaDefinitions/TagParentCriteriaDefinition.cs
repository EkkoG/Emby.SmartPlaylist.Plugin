using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Extensions;
using System;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class TagParentCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Tag (Tree Crawl)";
        public override CriteriaDefinitionType Type => StringDefinitionType.Instance;

        private const int MaxParentDepth = 16;

        public override Value GetValue(UserItem item)
        {
            return ArrayValue<StringValue>.Create(CollectTags(item.Item).Select(StringValue.Create).ToArray());
        }

        private static HashSet<string> CollectTags(BaseItem start)
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var item = start;
            int depth = 0;
            while (item != null && depth++ < MaxParentDepth)
            {
                if (item.SupportsTags && item.Tags != null)
                {
                    foreach (var tag in item.Tags)
                    {
                        if (!string.IsNullOrEmpty(tag))
                        {
                            current.Add(tag);
                        }
                    }
                }
                item = item.Parent;
            }
            return current;
        }
    }
}