using System.Linq;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class FavoriteCriteriaDefinition : UserCriteriaDefinition
    {
        public override string Name => "Favorite";
        public override CriteriaDefinitionType Type => new ListValueDefinitionType(Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Favorite]);
        public override Value[] Values => Getter.FavoriteLiked.Values.ToArray<Value>();

        public override Value GetValue(UserItem item)
        {
            if (item?.Item != null && item.TryGetUserItemData(out var userData))
            {
                if (userData.IsFavorite) return Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Favorite];
                if (item.User != null && item.Item.IsFavoriteOrLiked(item.User)) return Getter.FavoriteLiked[Getter.FavoriteLikedEnum.Liked];
            }

            return Getter.FavoriteLiked[Getter.FavoriteLikedEnum.None];
        }
    }
}
