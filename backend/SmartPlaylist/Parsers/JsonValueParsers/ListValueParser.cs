using System;
using System.Globalization;
using System.Text.RegularExpressions;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Parsers.JsonValueParsers
{
    public class ListValueParser : JsonValueParser
    {
        public static Regex ParseRegEx =
            new Regex(@"^\{numValue:(.*),kind:listValue,value:(.*)\}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public static Regex ParseRegExWithoutNumValue =
            new Regex(@"^\{kind:listValue,value:(.*)\}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public override bool TryParse(string value, out Value val)
        {
            val = null;
            if (TryParseJsvObject(value, out var fields)
                && fields.TryGetValue("kind", out var rawKind)
                && string.Equals(UnquoteJsv(rawKind), "listValue", StringComparison.OrdinalIgnoreCase)
                && fields.TryGetValue("value", out var rawVal))
            {
                if (fields.TryGetValue("numValue", out var rawNum))
                {
                    if (float.TryParse(UnquoteJsv(rawNum), NumberStyles.Any, CultureInfo.InvariantCulture, out var numValue))
                    {
                        val = new ListValue(UnquoteJsv(rawVal), numValue);
                        return true;
                    }
                    return false;
                }

                val = new ListValue(UnquoteJsv(rawVal));
                return true;
            }

            if (TryGetWithNumValue(value ?? string.Empty, out val)) return true;

            if (TryGetWithoutNumValue(value ?? string.Empty, out val)) return true;

            return false;
        }

        private static bool TryGetWithoutNumValue(string value, out Value val)
        {
            val = null;
            var match = ParseRegExWithoutNumValue.Match(value);
            if (match.Success && match.Groups[1].Value is string strValue)
            {
                val = new ListValue(UnquoteJsv(strValue));
                return true;
            }

            return false;
        }

        private static bool TryGetWithNumValue(string value, out Value val)
        {
            val = null;
            var match = ParseRegEx.Match(value);
            if (match.Success && match.Groups[2].Value is string strValue && float.TryParse(match.Groups[1].Value,
                    NumberStyles.Any, CultureInfo.InvariantCulture, out var numValue))
            {
                val = new ListValue(UnquoteJsv(strValue), numValue);
                return true;
            }

            return false;
        }
    }
}
