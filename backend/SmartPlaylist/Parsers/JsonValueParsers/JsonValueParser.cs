using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Parsers.JsonValueParsers
{
    public abstract class JsonValueParser
    {
        public abstract bool TryParse(string value, out Value val);

        /// <summary>
        /// Unwraps ServiceStack JSV quoting (surrounding double quotes with doubled internal quotes).
        /// </summary>
        protected static string UnquoteJsv(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length < 2)
            {
                return raw;
            }

            if (raw[0] == '"' && raw[raw.Length - 1] == '"')
            {
                return raw.Substring(1, raw.Length - 2).Replace("\"\"", "\"");
            }

            return raw;
        }
    }
}
