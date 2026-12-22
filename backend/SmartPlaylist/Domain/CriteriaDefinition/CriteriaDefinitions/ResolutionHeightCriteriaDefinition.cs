using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class ResolutionHeightCriteriaDefinition : CriteriaDefinition
    {
        public override string Name => "Resolution Height";

        public override CriteriaDefinitionType Type => NumberDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            var streams = item.Item.GetMediaStreams();
            if (streams != null)
            {
                var heights = streams
                    .Where(x => x != null && x.Type == MediaStreamType.Video && x.Height.HasValue && x.Height.Value > 0)
                    .Select(x => x.Height.Value)
                    .Distinct()
                    .Select(x => NumberValue.Create(x))
                    .ToArray();

                if (heights.Length > 0)
                {
                    return ArrayValue<NumberValue>.Create(heights);
                }
            }

            if (item.Item is Video videoItem && videoItem.Height > 0)
                return NumberValue.Create(videoItem.Height);

            return Value.None;
        }
    }
}
