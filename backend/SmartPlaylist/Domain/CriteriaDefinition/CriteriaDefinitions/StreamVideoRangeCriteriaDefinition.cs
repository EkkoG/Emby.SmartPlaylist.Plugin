using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class StreamVideoRangeCriteriaDefinition : CriteriaDefinition
    {
        private static readonly PropertyInfo VideoRangeProp = typeof(MediaStream).GetProperty("VideoRange", BindingFlags.Public | BindingFlags.Instance);
        private static readonly PropertyInfo VideoRangeTypeProp = typeof(MediaStream).GetProperty("VideoRangeType", BindingFlags.Public | BindingFlags.Instance);

        public override string Name => "Stream: Video Range";

        public override CriteriaDefinitionType Type => new ListValueDefinitionType(Getter.VideoRanges.First());

        public override Value[] Values => Getter.VideoRanges;

        private static readonly HashSet<string> AttachedPicCodecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mjpeg", "png", "bmp", "gif", "webp", "tiff", "image2"
        };

        public override Value GetValue(UserItem item)
        {
            var streams = item?.Item?.GetMediaStreams();
            if (streams == null)
            {
                return Value.None;
            }

            var allVideoStreams = streams.Where(x => x != null && x.Type == MediaStreamType.Video).ToArray();
            if (allVideoStreams.Length == 0)
            {
                return Value.None;
            }

            var realVideoStreams = allVideoStreams
                .Where(x => string.IsNullOrWhiteSpace(x.Codec) || !AttachedPicCodecs.Contains(x.Codec.Trim()))
                .ToArray();
            var videoStreams = realVideoStreams.Length > 0 ? realVideoStreams : allVideoStreams;

            var ranges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var stream in videoStreams)
            {
                ExtractVideoRanges(stream, ranges);
            }

            if (ranges.Count == 0)
            {
                return Value.None;
            }

            return ArrayValue<ListValue>.Create(ranges.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(x => ListValue.Create(x)).ToArray());
        }

        internal static void ExtractVideoRanges(MediaStream stream, HashSet<string> target)
        {
            if (stream == null || target == null)
            {
                return;
            }

            var extType = stream.ExtendedVideoType.ToString();
            var videoRange = ReadStringProperty(VideoRangeProp, stream);
            var videoRangeType = ReadStringProperty(VideoRangeTypeProp, stream);
            var colorTransfer = stream.ColorTransfer ?? string.Empty;
            var displayTitle = stream.DisplayTitle ?? string.Empty;

            bool isHdr = false;

            if (ContainsToken(extType, "DolbyVision")
                || ContainsToken(videoRangeType, "DOVI")
                || ContainsToken(videoRange, "Dolby")
                || ContainsToken(displayTitle, "Dolby Vision")
                || ContainsToken(displayTitle, "DoVi"))
            {
                target.Add("Dolby Vision");
                isHdr = true;
            }

            if (ContainsToken(extType, "Hdr10Plus")
                || ContainsToken(videoRangeType, "HDR10Plus")
                || ContainsToken(displayTitle, "HDR10+"))
            {
                target.Add("HDR10+");
                target.Add("HDR10");
                isHdr = true;
            }
            else if (ContainsToken(extType, "Hdr10")
                || ContainsToken(videoRangeType, "HDR10")
                || ContainsToken(displayTitle, "HDR10")
                || string.Equals(colorTransfer, "smpte2084", StringComparison.OrdinalIgnoreCase))
            {
                target.Add("HDR10");
                isHdr = true;
            }

            if (ContainsToken(extType, "HyperLogGamma")
                || ContainsToken(videoRangeType, "HLG")
                || ContainsToken(displayTitle, "HLG")
                || string.Equals(colorTransfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase))
            {
                target.Add("HLG");
                isHdr = true;
            }

            if (!isHdr && (ContainsToken(videoRange, "HDR") || ContainsToken(displayTitle, "HDR")))
            {
                isHdr = true;
            }

            if (isHdr)
            {
                target.Add("HDR");
            }
            else
            {
                target.Add("SDR");
            }
        }

        private static string ReadStringProperty(PropertyInfo prop, object obj)
        {
            if (prop == null || obj == null)
            {
                return string.Empty;
            }

            try
            {
                return prop.GetValue(obj)?.ToString() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool ContainsToken(string source, string token)
        {
            return !string.IsNullOrEmpty(source)
                && source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
