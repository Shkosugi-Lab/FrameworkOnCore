using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace System.Web.Util
{
    /// <summary>
    /// FrameworkNumbers' members of System.Web's alone (the rest: FrameworkOnCore.Compat's FrameworkNumbers.cs in
    /// experiments/wf4c/shims, which this project links), for what System.Web writes of bound values (DataBinder.Eval, the fields' and columns' formats, list items, the
    /// code of a page's data-binding expressions, HtmlTextWriter.Write) and reads (the ports' route constraints and model
    /// binding). Public: the pages' compiled code calls ConvertToString.
    /// </summary>
    public static partial class FrameworkNumbers
    {
        // The choice of .NET's text (the converter's floating-point: none): the switch FrameworkOnCore.FloatingPointText false.
        static readonly bool enabled = !AppContext.TryGetSwitch("FrameworkOnCore.FloatingPointText", out var on) || on;

        /// <summary>Visual Basic's conversion of a String to a Double or Single (CDbl, CSng) in what the server compiles:
        /// too large a number throws OverflowException, as on .NET Framework (.NET: infinity).</summary>
        public static double VisualBasicToDouble(string value)
        {
            var result = Microsoft.VisualBasic.CompilerServices.Conversions.ToDouble(value);
            if (enabled && double.IsInfinity(result) && !IsInfinitySymbol(value)) throw new OverflowException("Value was either too large or too small for a Double.");
            return result;
        }

        public static float VisualBasicToSingle(string value)
        {
            var result = Microsoft.VisualBasic.CompilerServices.Conversions.ToSingle(value);
            if (enabled && float.IsInfinity(result) && !IsInfinitySymbol(value)) throw new OverflowException("Value was either too large or too small for a Single.");
            return result;
        }

        /// <summary>Double.TryParse and Single.TryParse as .NET Framework: too large a number is not one (false; .NET:
        /// infinity). For the ports that read numbers from requests (MVC's and Web API's route constraints, Web Pages).</summary>
        public static bool TryParseDouble(string s, out double result) => TryParseDouble(s, NumberStyles.Float | NumberStyles.AllowThousands, null, out result);
        public static bool TryParseDouble(string s, NumberStyles style, IFormatProvider provider, out double result)
        {
            if (!double.TryParse(s, style, provider, out result)) return false;
            if (enabled && double.IsInfinity(result) && !IsInfinitySymbol(s, provider)) { result = 0; return false; }
            return true;
        }
        public static bool TryParseSingle(string s, out float result) => TryParseSingle(s, NumberStyles.Float | NumberStyles.AllowThousands, null, out result);
        public static bool TryParseSingle(string s, NumberStyles style, IFormatProvider provider, out float result)
        {
            if (!float.TryParse(s, style, provider, out result)) return false;
            if (enabled && float.IsInfinity(result) && !IsInfinitySymbol(s, provider)) { result = 0; return false; }
            return true;
        }

        /// <summary>
        /// A TypeConverter's ConvertFrom of text (MVC's and Web Pages' model binding, Web API's): a double or float too large
        /// fails as .NET Framework's DoubleConverter and SingleConverter failed ("... is not a valid value for Double.", the
        /// OverflowException inside; .NET: infinity, accepted). Anything else as the converter does it.
        /// </summary>
        public static object ConvertFrom(System.ComponentModel.TypeConverter converter, System.ComponentModel.ITypeDescriptorContext context, CultureInfo culture, object value)
        {
            var result = converter.ConvertFrom(context, culture, value);
            if (enabled && value is string text && !IsInfinitySymbol(text, culture ?? CultureInfo.CurrentCulture)
                && (result is double d && double.IsInfinity(d) || result is float f && float.IsInfinity(f)))
            {
                var type = result is double ? "Double" : "Single";
                throw new Exception(text + " is not a valid value for " + type + ".",
                    new OverflowException("Value was either too large or too small for a " + type + "."));
            }
            return result;
        }
        public static object ConvertFrom(System.ComponentModel.TypeConverter converter, object value) => ConvertFrom(converter, null, CultureInfo.CurrentCulture, value);

        static bool IsInfinitySymbol(string value, IFormatProvider provider)
        {
            var info = NumberFormatInfo.GetInstance(provider);
            var t = (value ?? "").Trim();
            return t == info.PositiveInfinitySymbol || t == info.NegativeInfinitySymbol;
        }

        static bool IsInfinitySymbol(string value)
        {
            var info = NumberFormatInfo.CurrentInfo;
            var t = (value ?? "").Trim();
            return t == info.PositiveInfinitySymbol || t == info.NegativeInfinitySymbol;
        }

        /// <summary>The values of a composite format (HyperLinkField's URL fields), each as Formattable.</summary>
        public static object[] Formattables(object[] values) => values?.Select(Formattable).ToArray();
    }
}
