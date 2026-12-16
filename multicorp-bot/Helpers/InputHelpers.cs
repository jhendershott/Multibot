using System.Globalization;

namespace multicorp_bot.Helpers
{
    public static class InputHelpers
    {
        /// <summary>
        /// Parses user-typed whole numbers (commas allowed, e.g. "1,500") and
        /// returns false for null, non-numeric, or non-positive input instead of throwing.
        /// </summary>
        public static bool TryParsePositiveInt(string input, out int value)
        {
            value = 0;
            var cleaned = input?.Trim().Replace(",", "");
            return int.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value > 0;
        }
    }
}
