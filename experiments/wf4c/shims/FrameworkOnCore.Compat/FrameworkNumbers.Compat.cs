using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrameworkOnCore
{
    /// <summary>
    /// FrameworkNumbers' members of FrameworkOnCore.Compat's alone (the rest: FrameworkNumbers.cs, compiled into
    /// FrameworkOnCore's System.Web too).
    /// </summary>
    public static partial class FrameworkNumbers
    {
        // .NET Framework's text always: the converter rewrites the application's code to these only where the choice is
        // .NET Framework's (System.Web's twin reads the switch FrameworkOnCore.FloatingPointText instead).
        const bool enabled = true;

        /// <summary>XmlConvert.ToString as .NET Framework's: INF, -INF, -0, else R (17 digits where 15 do not round-trip: 0.70000000000000007).</summary>
        public static string XmlText(double value) => double.IsPositiveInfinity(value) ? "INF" : double.IsNegativeInfinity(value) ? "-INF" : value == 0 && double.IsNegative(value) ? "-0" : Format(value, "R", System.Globalization.NumberFormatInfo.InvariantInfo);
        public static string XmlText(float value) => float.IsPositiveInfinity(value) ? "INF" : float.IsNegativeInfinity(value) ? "-INF" : value == 0 && float.IsNegative(value) ? "-0" : Format(value, "R", System.Globalization.NumberFormatInfo.InvariantInfo);

        /// <summary>The value as the decimal of its 15 significant digits (a float's 7), which a fixed format (N2, C0, F)
        /// rounds as .NET Framework rounded the double; beyond a decimal's range (or NaN, infinity) the value itself.</summary>
        public static object AsDecimal(double value) => DecimalOf(value, false) ?? (object)value;
        public static object AsDecimal(float value) => DecimalOf(value, true) ?? (object)value;

        static decimal? DecimalOf(double value, bool single)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            if (value == 0) return 0m;
            var precision = single ? 7 : 15;
            var mantissa = Digits(value, single, precision, precision, out var exponent).TrimEnd('0');
            if (mantissa.Length == 0) return 0m;
            var scale = mantissa.Length - 1 - exponent;
            if (exponent >= 28 || scale > 28) return null;
            var number = scale <= 0
                ? decimal.Parse(mantissa + new string('0', -scale), NumberStyles.None, CultureInfo.InvariantCulture)
                : Decimal(ulong.Parse(mantissa, NumberStyles.None, CultureInfo.InvariantCulture), (byte)scale);
            return value < 0 ? -number : number;
        }
    }
}
