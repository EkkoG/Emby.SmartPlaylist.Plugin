using System;

namespace SmartPlaylist.Domain.Values
{
    public class AnnualDateRangeValue : EmptyableValue
    {
        public static readonly AnnualDateRangeValue Default =
            new AnnualDateRangeValue(12, 1, 12, 31);

        public AnnualDateRangeValue(int fromMonth, int fromDay, int toMonth, int toDay)
        {
            FromMonth = ClampMonth(fromMonth);
            FromDay = ClampDay(FromMonth, fromDay);
            ToMonth = ClampMonth(toMonth);
            ToDay = ClampDay(ToMonth, toDay);
        }

        public override string Kind => "annualDateRange";

        public int FromMonth { get; }
        public int FromDay { get; }
        public int ToMonth { get; }
        public int ToDay { get; }

        internal override bool IsEmpty => IsNone;

        internal override string Friendly => $"{FromMonth:D2}-{FromDay:D2} to {ToMonth:D2}-{ToDay:D2}";

        public static AnnualDateRangeValue Create(int fromMonth, int fromDay, int toMonth, int toDay)
        {
            return new AnnualDateRangeValue(fromMonth, fromDay, toMonth, toDay);
        }

        public bool Contains(DateTime date)
        {
            int key = date.Month * 100 + date.Day;
            int fromKey = FromMonth * 100 + FromDay;
            int toKey = ToMonth * 100 + ToDay;

            if (fromKey <= toKey)
            {
                return key >= fromKey && key <= toKey;
            }

            // Year-wrapping annual range (e.g. Dec 15 .. Feb 15)
            return key >= fromKey || key <= toKey;
        }

        private static int ClampMonth(int month)
        {
            if (month < 1) return 1;
            if (month > 12) return 12;
            return month;
        }

        private static int ClampDay(int month, int day)
        {
            // Use leap year 2024 so Feb 29 is preserved as a valid annual date.
            int maxDay = DateTime.DaysInMonth(2024, month);
            if (day < 1) return 1;
            if (day > maxDay) return maxDay;
            return day;
        }

        protected bool Equals(AnnualDateRangeValue other)
        {
            return other != null
                && FromMonth == other.FromMonth
                && FromDay == other.FromDay
                && ToMonth == other.ToMonth
                && ToDay == other.ToDay;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((AnnualDateRangeValue)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hashCode = FromMonth;
                hashCode = (hashCode * 397) ^ FromDay;
                hashCode = (hashCode * 397) ^ ToMonth;
                hashCode = (hashCode * 397) ^ ToDay;
                return hashCode;
            }
        }

        public static bool operator ==(AnnualDateRangeValue left, AnnualDateRangeValue right)
        {
            return Equals(left, right);
        }

        public static bool operator !=(AnnualDateRangeValue left, AnnualDateRangeValue right)
        {
            return !Equals(left, right);
        }
    }
}
