using System;
using System.Text.RegularExpressions;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Parsers.JsonValueParsers
{
    public class ListMapValueParser : JsonValueParser
    {
        public static Regex ParseRegEx =
            new Regex(@"^\{map:(.*),value:(.*),kind:listMapValue\}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public override bool TryParse(string value, out Value val)
        {
            val = null;
            if (TryParseJsvObject(value, out var fields)
                && fields.TryGetValue("kind", out var rawKind)
                && string.Equals(UnquoteJsv(rawKind), "listMapValue", StringComparison.OrdinalIgnoreCase)
                && fields.TryGetValue("map", out var rawMap)
                && fields.TryGetValue("value", out var rawVal))
            {
                val = new ListMapValue(UnquoteJsv(rawVal), UnquoteJsv(rawMap));
                return true;
            }

            var match = ParseRegEx.Match(value ?? string.Empty);
            if (match.Success && match.Groups[2].Value is string strValue && match.Groups[1].Value is string strMap)
            {
                val = new ListMapValue(UnquoteJsv(strValue), UnquoteJsv(strMap));
                return true;
            }

            return false;
        }
    }
}
