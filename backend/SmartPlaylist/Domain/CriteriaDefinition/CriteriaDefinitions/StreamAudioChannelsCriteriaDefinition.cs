using System.Linq;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class StreamAudioChannelsCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Stream: Audio Channels";

        public override CriteriaDefinitionType Type => NumberDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            var streams = item?.Item?.GetMediaStreams();
            if (streams == null)
            {
                return Value.None;
            }

            var channels = streams
                .Where(x => x != null && x.Type == MediaStreamType.Audio && x.Channels.HasValue && x.Channels.Value > 0)
                .Select(x => x.Channels.Value)
                .Distinct()
                .Select(x => NumberValue.Create(x))
                .ToArray();

            if (channels.Length > 0)
            {
                return ArrayValue<NumberValue>.Create(channels);
            }

            return Value.None;
        }
    }
}
