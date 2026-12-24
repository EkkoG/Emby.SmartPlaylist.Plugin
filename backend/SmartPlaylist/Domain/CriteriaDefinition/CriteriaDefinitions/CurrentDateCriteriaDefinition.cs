using System;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class CurrentDateCriteriaDefinition : CriteriaDefinition
    {
        internal static Func<DateTimeOffset> Clock = () => DateTimeOffset.Now;

        public override string Name => "Current Date";

        public override CriteriaDefinitionType Type => DateDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            var now = (Clock ?? (() => DateTimeOffset.Now))();
            return DateValue.Create(now);
        }
    }
}
