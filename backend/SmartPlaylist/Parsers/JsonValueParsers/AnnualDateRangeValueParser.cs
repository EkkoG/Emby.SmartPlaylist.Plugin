using System;
using System.Globalization;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Parsers.JsonValueParsers
{
    public class AnnualDateRangeValueParser : JsonValueParser
    {
        public override bool TryParse(string value, out Value val)
        {
            val = null;
            if (!TryParseJsvObject(value, out var fields))
            {
                return false;
            }

            if (!fields.TryGetValue("kind", out var rawKind)
                || !string.Equals(UnquoteJsv(rawKind), "annualDateRange", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (fields.TryGetValue("fromMonth", out var fmRaw)
                && fields.TryGetValue("fromDay", out var fdRaw)
                && fields.TryGetValue("toMonth", out var tmRaw)
                && fields.TryGetValue("toDay", out var tdRaw)
                && int.TryParse(UnquoteJsv(fmRaw), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromMonth)
                && int.TryParse(UnquoteJsv(fdRaw), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromDay)
                && int.TryParse(UnquoteJsv(tmRaw), NumberStyles.Integer, CultureInfo.InvariantCulture, out var toMonth)
                && int.TryParse(UnquoteJsv(tdRaw), NumberStyles.Integer, CultureInfo.InvariantCulture, out var toDay))
            {
                val = AnnualDateRangeValue.Create(fromMonth, fromDay, toMonth, toDay);
                return true;
            }

            return false;
        }
    }
}
