using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace MVRSharp.Types
{
    /// <summary>
    /// Parsing and formatting of the MVR value types that GDTF does not have or writes differently.
    /// Everything is culture invariant. The rest comes from <see cref="GDTFSharp.Types.GdtfFormat"/>.
    /// </summary>
    public static class MvrFormat
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        /// <summary>Parses a finite number; infinities and NaN are not permitted in MVR.</summary>
        public static bool TryParseDouble(string? value, out double result) =>
            double.TryParse(value?.Trim(), NumberStyles.Float, Invariant, out result) && !double.IsNaN(result) && !double.IsInfinity(result);

        /// <summary>Shortest round-trippable representation, without exponent unless the number is too large for that.</summary>
        public static string FormatDouble(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "MVR does not permit infinities and NaN.");
            var text = value.ToString("R", Invariant);
            if (text.IndexOf('E') < 0) return text;
            return Math.Abs(value) < 7.9e27 ? decimal.Parse(text, NumberStyles.Float, Invariant).ToString(Invariant) : text.Replace("E+", "e");
        }

        /// <summary>Parses an integer. Whole numbers written with decimals (<c>12.000000</c>) are accepted.</summary>
        public static bool TryParseInt(string? value, out int result)
        {
            if (int.TryParse(value?.Trim(), NumberStyles.AllowLeadingSign, Invariant, out result)) return true;
            if (!TryParseDouble(value, out var number) || number != Math.Floor(number) || Math.Abs(number) > int.MaxValue) return false;
            result = (int)number;
            return true;
        }

        /// <summary>Parses <c>true</c>/<c>false</c> and the variants <c>1</c>/<c>0</c>, <c>on</c>/<c>off</c> and <c>yes</c>/<c>no</c>.</summary>
        public static bool TryParseBool(string? value, out bool result)
        {
            result = false;
            switch (value?.Trim().ToLowerInvariant())
            {
                case "true":
                case "1":
                case "on":
                case "yes":
                    result = true;
                    return true;
                case "false":
                case "0":
                case "off":
                case "no":
                    return true;
                default:
                    return false;
            }
        }

        public static string FormatBool(bool value) => value ? "true" : "false";

        /// <summary>Parses a UUID. Also accepts braces, missing dashes and the old notation of space-separated bytes.</summary>
        public static bool TryParseUuid(string? value, out Guid result)
        {
            result = Guid.Empty;
            return value != null && Guid.TryParse(string.Concat(value.Where(c => !char.IsWhiteSpace(c))), out result);
        }

        public static string FormatUuid(Guid value) => value.ToString("D").ToUpperInvariant();

        internal static bool TryParseIPv4(string? value, out IPAddress result) => TryParseAddress(value, AddressFamily.InterNetwork, out result);

        internal static bool TryParseIPv6(string? value, out IPAddress result) => TryParseAddress(value, AddressFamily.InterNetworkV6, out result);

        private static bool TryParseAddress(string? value, AddressFamily family, out IPAddress result) =>
            IPAddress.TryParse(value?.Trim(), out result!) && result.AddressFamily == family &&
            (family != AddressFamily.InterNetwork || value!.Count(c => c == '.') == 3);
    }
}
