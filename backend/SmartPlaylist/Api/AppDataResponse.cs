using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.CriteriaDefinition;

namespace SmartPlaylist.Api
{
    public class AppDataResponse
    {
        public SmartPlaylistDto[] Playlists { get; set; }

        public CriteriaDefinition[] RulesCriteriaDefinitions { get; set; } = DefinedCriteriaDefinitions.All;

        public string[] LimitOrdersBy => DefinedOrders.AllNames;

        public SourceDto[] Sources { get; set; } = SourceDto.All;

        public UserDto[] Users { get; set; } = UserDto.All;

        public bool IsAdmin { get; set; }
    }
}
