using MediaBrowser.Controller.Entities.TV;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Extensions;
using SmartPlaylist.Parsers.JsonValueParsers;
using Xunit;

namespace SmartPlaylist.Tests
{
    public class EnumAndParserTests
    {
        [Theory]
        [InlineData("Series", CollectionMode.Series)]
        [InlineData("season", CollectionMode.Season)]
        [InlineData("ITEM", CollectionMode.Item)]
        [InlineData("999", CollectionMode.Item)]
        [InlineData("", CollectionMode.Item)]
        [InlineData("   ", CollectionMode.Item)]
        [InlineData(null, CollectionMode.Item)]
        [InlineData("invalid", CollectionMode.Item)]
        public void ConvertFromString_ValidatesDefinedValuesAndFallsBackToDefault(string raw, CollectionMode expected)
        {
            var actual = CollectionMode.Item.ConvertFromString(raw, CollectionMode.Item);
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void GetAttributeOfType_ReturnsAttributeForDefinedAndNullForUndefined()
        {
            var seriesAttr = CollectionMode.Series.GetAttributeOfType<EpimodeAttribute>();
            Assert.NotNull(seriesAttr);
            Assert.Equal(typeof(Series), seriesAttr.MediaType);

            var seasonAttr = CollectionMode.Season.GetAttributeOfType<EpimodeAttribute>();
            Assert.NotNull(seasonAttr);
            Assert.Equal(typeof(Season), seasonAttr.MediaType);

            var undefinedAttr = ((CollectionMode)999).GetAttributeOfType<EpimodeAttribute>();
            Assert.Null(undefinedAttr);
        }

        [Fact]
        public void ValueParser_ParsesSupportedJsonValueFormats()
        {
            var strVal = Assert.IsType<StringValue>(ValueParser.Parse("{kind:string,value:Inception}"));
            Assert.Equal("Inception", strVal.Value);

            var numVal = Assert.IsType<NumberValue>(ValueParser.Parse("{kind:number,value:2024}"));
            Assert.Equal(2024f, numVal.Value);

            var rangeVal = Assert.IsType<NumberRangeValue>(ValueParser.Parse("{kind:numberRange,from:2020,to:2024}"));
            Assert.Equal(2020f, rangeVal.From);
            Assert.Equal(2024f, rangeVal.To);

            var boolVal = Assert.IsType<BoolValue>(ValueParser.Parse("{kind:bool,value:true}"));
            Assert.True(boolVal.Value);

            var regexVal = Assert.IsType<RegexValue>(ValueParser.Parse("{caseSensitive:true,kind:regex,value:^Test$}"));
            Assert.Equal("^Test$", regexVal.Value);
            Assert.True(regexVal.CaseSensitive);

            var listVal = Assert.IsType<ListValue>(ValueParser.Parse("{kind:listValue,value:Favorite}"));
            Assert.Equal("Favorite", listVal.Value);

            var listMapVal = Assert.IsType<ListMapValue>(ValueParser.Parse("{map:Episode,value:Episode,kind:listMapValue}"));
            Assert.Equal("Episode", listMapVal.Value);
            Assert.Equal("Episode", listMapVal.Map);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{kind:unknown,value:foo}")]
        [InlineData("{kind:number,value:not-a-number}")]
        public void ValueParser_InvalidInput_ReturnsNone(object input)
        {
            var parsed = ValueParser.Parse(input);
            Assert.True(parsed.IsNone);
        }
    }
}
