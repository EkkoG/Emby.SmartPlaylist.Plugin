using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class FavoriteParentCriteriaDefinition : UserCriteriaDefinition
    {
        private const int MaxParentDepth = 16;

        public override string Name => "Favorite (Tree Crawl)";
        public override CriteriaDefinitionType Type => new ListValueDefinitionType(Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Favorite]);
        public override Value[] Values => Getter.FavoriteLiked.Values.ToArray<Value>();

        public override Value GetValue(UserItem item)
        {
            if (item?.Item == null || item.User == null)
            {
                return Getter.FavoriteLiked[Getter.FavoriteLikedEnum.None];
            }

            var visited = new HashSet<BaseItem>();
            var current = item.Item;
            int depth = 0;
            while (current != null && depth++ < MaxParentDepth && visited.Add(current))
            {
                if (current.IsFavoriteOrLiked(item.User) && UserItem.TryGetUserItemData(out var userData, item.User, current))
                {
                    return userData.IsFavorite
                        ? Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Favorite]
                        : Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Liked];
                }
                current = current.Parent;
            }

            return Getter.FavoriteLiked[Getter.FavoriteLikedEnum.None];
        }
    }
}
