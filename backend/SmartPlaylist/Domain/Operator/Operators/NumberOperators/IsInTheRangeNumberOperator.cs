using System.Linq;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.Operator.Operators.NumberOperators
{
    public class IsInTheRangeNumberOperator : OperatorGen<NumberValue, NumberRangeValue>
    {
        public override string Name => "is in the range";
        public override Value DefaultValue => NumberRangeValue.Default;

        public override bool Compare(Value itemValue, Value value)
        {
            if (itemValue is ArrayValue<NumberValue> arrayValues)
            {
                return Compare(arrayValues, value as NumberRangeValue);
            }
            return Compare(itemValue as NumberValue, value as NumberRangeValue);
        }

        public override bool Compare(NumberValue itemValue, NumberRangeValue value)
        {
            return itemValue != null && value != null && itemValue.IsInRange(value);
        }

        public override bool Compare(ArrayValue<NumberValue> itemValues, NumberRangeValue value)
        {
            return itemValues != null && value != null && itemValues.Values.Any(x => x != null && x.IsInRange(value));
        }
    }
}
