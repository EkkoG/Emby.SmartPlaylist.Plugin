using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.Operator.Operators.StringOperators
{
    public class RegexMatchOperator : Operator
    {
        private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);
        private const int MaxCachedPatterns = 256;
        private static readonly ConcurrentDictionary<(string Pattern, bool CaseSensitive), Regex> RegexCache =
            new ConcurrentDictionary<(string Pattern, bool CaseSensitive), Regex>();

        public override string Name => "regular expression (match)";

        public override Value DefaultValue => RegexValue.Default;

        public override bool Compare(Value itemValue, Value value)
        {
            var regexValue = value as RegexValue;
            if (regexValue == null)
            {
                return false;
            }

            if (itemValue is StringValue strItemValue)
            {
                return CompareStrings(strItemValue, regexValue);
            }

            if (itemValue is ArrayValue<StringValue> arrayStrItemValue)
            {
                return CompareArrayToString(arrayStrItemValue, regexValue);
            }

            return false;
        }

        public override bool CanCompare(Value itemValue, Value value)
        {
            return value is RegexValue && !value.IsNone
                && (itemValue is StringValue || itemValue is ArrayValue<StringValue>);
        }

        public bool CompareArrayToString(ArrayValue<StringValue> itemValue, RegexValue value)
        {
            return itemValue?.Values != null
                && value != null
                && itemValue.Values.Any(x => x != null && IsMatch(x.Value, value.Value, value.CaseSensitive));
        }

        public bool CompareStrings(StringValue itemValue, RegexValue value)
        {
            return itemValue != null && value != null && IsMatch(itemValue.Value, value.Value, value.CaseSensitive);
        }

        private static bool IsMatch(string input, string pattern, bool caseSensitive)
        {
            if (input == null || pattern == null)
            {
                return false;
            }

            var regex = GetCompiledRegex(pattern, caseSensitive);
            if (regex == null)
            {
                return false;
            }

            try
            {
                return regex.IsMatch(input);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        private static Regex GetCompiledRegex(string pattern, bool caseSensitive)
        {
            var key = (pattern, caseSensitive);
            if (RegexCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            try
            {
                var options = caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                var compiled = new Regex(pattern, options, RegexMatchTimeout);
                if (RegexCache.Count >= MaxCachedPatterns)
                {
                    RegexCache.Clear();
                }
                RegexCache[key] = compiled;
                return compiled;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        public override bool Valueless => false;
    }
}
