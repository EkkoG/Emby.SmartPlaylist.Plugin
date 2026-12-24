using System.Linq;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class HasSubtitlesCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Has Subtitles";

        public override CriteriaDefinitionType Type => BoolValueDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            var streams = item?.Item?.GetMediaStreams();
            bool hasSubs = streams != null && streams.Any(x => x != null && x.Type == MediaStreamType.Subtitle);
            return BoolValue.Create(hasSubs);
        }
    }
}
