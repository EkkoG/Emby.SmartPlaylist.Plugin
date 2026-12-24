using System;
using System.Linq;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class LibraryCriteriaDefinition : CriteriaDefinition
    {
        internal static Func<MediaBrowser.Controller.Entities.BaseItem, string[]> LibraryResolver;

        public override string Name => "Library";

        public override CriteriaDefinitionType Type => new ListValueDefinitionType(Getter.Libraries.First());

        public override Value[] Values => Getter.Libraries;

        public override Value GetValue(UserItem item)
        {
            if (item?.Item == null)
            {
                return Value.None;
            }

            var resolver = LibraryResolver ?? Getter.GetItemLibraryNames;
            var names = resolver(item.Item);
            if (names != null && names.Length > 0)
            {
                return ArrayValue<ListValue>.Create(names.Select(x => ListValue.Create(x)).ToArray());
            }

            return Value.None;
        }
    }
}
