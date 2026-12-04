using System.Globalization;
using System.Reflection;
using System.Web.Util;

namespace FrameworkOnCore.Runtime.Tests.Util;

/// <summary>
/// .NET Framework's text of a double and a float is in two assemblies: System.Web (System.Web.Util.FrameworkNumbers: the
/// pages' compiled expressions, DataBinder) and FrameworkOnCore.Compat (FrameworkNumbers, FrameworkParsing: the
/// application's code, rewritten by the converter). A page and its code-behind would write the same number otherwise were
/// the two to drift. The text is one source compiled into both (Compat's FrameworkNumbers.cs, which WebFormsForCore.Web
/// links), each with a part of its own (System.Web's switch FrameworkOnCore.FloatingPointText); the parse is each one's
/// own code (System.Web's TryParseDouble, Compat's FrameworkParsing). Held: the same text and the same parse, for values
/// at the edges and of random bits, in several formats and cultures. Compat's assembly is beside the tests' (copied, not
/// referenced) and called by reflection.
/// </summary>
public sealed class FrameworkNumbersTwinTests
{
    static readonly Assembly compat = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.Compat.dll"));
    static readonly Type numbers = compat.GetType("FrameworkOnCore.FrameworkNumbers", true)!;
    static readonly Type parsing = compat.GetType("FrameworkOnCore.FrameworkParsing", true)!;

    static object? Call(Type type, string name, Type[] parameters, params object?[] arguments) =>
        type.GetMethod(name, parameters)!.Invoke(null, arguments);

    static IEnumerable<double> Doubles()
    {
        double[] edges = { 0, -0.0, 0.1, 0.2, 0.1 + 0.2, 1.0 / 3, 2.0 / 3, 1e15, 1e16, 1e17, 123456789012345678, 1e-5, 1e-7, 1.5e-300, double.Epsilon,
            double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0.5, 1.5, 2.5, -2.5, 9.995, 1234.5678, 100, 1e21, 4.35, 0.000123 };
        foreach (var d in edges) yield return d;
        var random = new Random(20261129);
        for (var i = 0; i < 1500; i++) yield return BitConverter.Int64BitsToDouble(random.NextInt64());
        for (var i = 0; i < 1500; i++) yield return Math.Round(random.NextDouble() * Math.Pow(10, random.Next(-8, 18)), random.Next(0, 8));
    }

    static readonly string?[] Formats = { null, "", "G", "R", "G15", "G17", "N2", "F3", "E", "0.##", "#,##0.00", "C", "P" };
    static readonly CultureInfo[] Cultures = { CultureInfo.InvariantCulture, new("ja-JP"), new("de-DE"), new("fr-FR"), new("en-US") };

    [Fact]
    public void A_double_and_a_float_are_written_the_same_by_both()
    {
        var differ = new List<string>();
        var doubleParameters = new[] { typeof(double), typeof(string), typeof(IFormatProvider) };
        var floatParameters = new[] { typeof(float), typeof(string), typeof(IFormatProvider) };
        foreach (var culture in Cultures)
            foreach (var format in Formats)
                foreach (var d in Doubles())
                {
                    var web = FrameworkNumbers.ToString(d, format, culture);
                    var other = (string?)Call(numbers, "ToString", doubleParameters, d, format, culture);
                    if (web != other) differ.Add($"double {d:R} [{format}] {culture.Name}: System.Web {web} / Compat {other}");
                    var f = (float)d;
                    web = FrameworkNumbers.ToString(f, format, culture);
                    other = (string?)Call(numbers, "ToString", floatParameters, f, format, culture);
                    if (web != other) differ.Add($"float {f:R} [{format}] {culture.Name}: System.Web {web} / Compat {other}");
                }
        foreach (var value in new object?[] { 0.1 + 0.2, 1.1f, 3m, 7, "x", null, DBNull.Value })
        {
            var web = FrameworkNumbers.ConvertToString(value, CultureInfo.InvariantCulture);
            var other = (string?)Call(numbers, "ConvertToString", new[] { typeof(object), typeof(IFormatProvider) }, value, CultureInfo.InvariantCulture);
            if (web != other) differ.Add($"ConvertToString({value}): System.Web {web} / Compat {other}");
        }
        Assert.True(differ.Count == 0, differ.Count + " differ:\n" + string.Join("\n", differ.Take(40)));
    }

    [Fact]
    public void A_text_is_parsed_the_same_by_both()
    {
        var texts = new[] { "1", "0.1", "1e400", "-1e400", "Infinity", "-Infinity", "∞", "NaN", "1,000.5", "1.000,5", " 2 ", "", "abc", "1e-400", "3.4e38", "3.5e38", "0x10" };
        const NumberStyles style = NumberStyles.Float | NumberStyles.AllowThousands;
        var differ = new List<string>();
        foreach (var culture in Cultures)
            foreach (var text in texts)
            {
                var a = FrameworkNumbers.TryParseDouble(text, style, culture, out var webDouble);
                var arguments = new object?[] { text, style, culture, 0.0 };
                var b = (bool)parsing.GetMethod("TryParseDouble", new[] { typeof(string), typeof(NumberStyles), typeof(IFormatProvider), typeof(double).MakeByRefType() })!.Invoke(null, arguments)!;
                if (a != b || !webDouble.Equals((double)arguments[3]!)) differ.Add($"double '{text}' {culture.Name}: System.Web {a} {webDouble:R} / Compat {b} {arguments[3]:R}");
                a = FrameworkNumbers.TryParseSingle(text, style, culture, out var webSingle);
                arguments = new object?[] { text, style, culture, 0f };
                b = (bool)parsing.GetMethod("TryParseSingle", new[] { typeof(string), typeof(NumberStyles), typeof(IFormatProvider), typeof(float).MakeByRefType() })!.Invoke(null, arguments)!;
                if (a != b || !webSingle.Equals((float)arguments[3]!)) differ.Add($"float '{text}' {culture.Name}: System.Web {a} {webSingle:R} / Compat {b} {arguments[3]:R}");
            }
        Assert.True(differ.Count == 0, string.Join("\n", differ));
    }
}
