using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class ResolutionWidthCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Resolution Width";

        public override CriteriaDefinitionType Type => NumberDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            var streams = item.Item.GetMediaStreams();
            if (streams != null)
            {
                var widths = streams
                    .Where(x => x != null && x.Type == MediaStreamType.Video && x.Width.HasValue && x.Width.Value > 0)
                    .Select(x => x.Width.Value)
                    .Distinct()
                    .Select(x => NumberValue.Create(x))
                    .ToArray();

                if (widths.Length > 0)
                {
                    return ArrayValue<NumberValue>.Create(widths);
                }
            }

            if (item.Item is Video videoItem && videoItem.Width > 0)
                return NumberValue.Create(videoItem.Width);

            return Value.None;
        }
    }
}
