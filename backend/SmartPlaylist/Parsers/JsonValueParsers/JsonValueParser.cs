using System;
using System.Collections.Generic;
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

        /// <summary>
        /// Strictly parses a flat JSV/JSON object literal ("{k:v,k2:v2}") into case-insensitive key/raw-value pairs.
        /// Rejects non-object strings, trailing text, nested braces, or unclosed quotes.
        /// </summary>
        protected static bool TryParseJsvObject(string value, out Dictionary<string, string> fields)
        {
            fields = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();
            if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
            {
                return false;
            }

            var inner = trimmed.Substring(1, trimmed.Length - 2);
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            int start = 0;
            bool inQuotes = false;
            for (int i = 0; i <= inner.Length; i++)
            {
                if (i < inner.Length)
                {
                    char c = inner[i];
                    if (c == '"')
                    {
                        if (inQuotes && i + 1 < inner.Length && inner[i + 1] == '"')
                        {
                            i++; // Escaped JSV quote ""
                            continue;
                        }
                        inQuotes = !inQuotes;
                        continue;
                    }

                    if (!inQuotes && (c == '{' || c == '}'))
                    {
                        return false;
                    }

                    if (!inQuotes && c != ',')
                    {
                        continue;
                    }

                    if (inQuotes)
                    {
                        continue;
                    }
                }
                else if (inQuotes)
                {
                    return false;
                }

                var segment = inner.Substring(start, i - start).Trim();
                start = i + 1;
                if (segment.Length == 0)
                {
                    if (dict.Count == 0 && i == inner.Length)
                    {
                        break;
                    }
                    return false;
                }

                int colonIdx = FindUnquotedColon(segment);
                if (colonIdx <= 0)
                {
                    return false;
                }

                var rawKey = segment.Substring(0, colonIdx).Trim();
                var rawVal = segment.Substring(colonIdx + 1).Trim();
                var key = UnquoteJsv(rawKey);
                if (string.IsNullOrEmpty(key) || dict.ContainsKey(key))
                {
                    return false;
                }

                dict[key] = rawVal;
            }

            fields = dict;
            return true;
        }

        private static int FindUnquotedColon(string segment)
        {
            bool inQuotes = false;
            for (int i = 0; i < segment.Length; i++)
            {
                char c = segment[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < segment.Length && segment[i + 1] == '"')
                    {
                        i++;
                        continue;
                    }
                    inQuotes = !inQuotes;
                }
                else if (c == ':' && !inQuotes)
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
