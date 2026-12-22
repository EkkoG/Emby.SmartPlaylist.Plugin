using System;
using System.Text.RegularExpressions;

namespace SmartPlaylist.Infrastructure
{
    public class DataUrl
    {
        // Reject uploads larger than ~3 MB decoded (~4 MB base64) to prevent memory DoS.
        public const int MaxDataUrlLength = 4 * 1024 * 1024;
        private static readonly Regex DataUrlRegex = new Regex(
            @"^data:(?<type>[^;,\s]+);base64,(?<data>.+)$",
            RegexOptions.Singleline | RegexOptions.Compiled,
            TimeSpan.FromSeconds(1));

        public string ContentType { get; }

        public byte[] FileData { get; }

        public DataUrl(string dataUrl)
        {
            if (string.IsNullOrWhiteSpace(dataUrl))
            {
                throw new ArgumentException("Uploaded file data is empty.");
            }

            if (dataUrl.Length > MaxDataUrlLength)
            {
                throw new ArgumentException("Uploaded file exceeds the maximum allowed size.");
            }

            var match = DataUrlRegex.Match(dataUrl);
            if (!match.Success)
            {
                throw new FormatException("Invalid DataUrl format.");
            }

            ContentType = match.Groups["type"].Value;
            FileData = Convert.FromBase64String(match.Groups["data"].Value);
        }
    }
}
