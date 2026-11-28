using System.Drawing;
using System.Reflection;
using System.Web.UI.WebControls;

namespace FrameworkOnCore.Runtime.Tests.Web.ControlSweep;

/// <summary>
/// The values a property is swept at, as markup writes them: by type (every enum value; booleans both; numbers 0, 3, -1;
/// units, colors, font sizes, dates at a typical value, an edge and empty), and for strings by what the name says the
/// string is (a URL, another control's ID, a format, a data field, a validation group...: its typical values and edges),
/// else empty, plain, two with HTML's special characters and Japanese, and a very long one.
/// </summary>
static class SweepValues
{
    /// <summary>Within single quotes (it has double ones): HTML's special characters, an entity, Japanese.</summary>
    public const string Special = "<i>\"A&amp;B\"</i> 日本語";
    /// <summary>Within double quotes: an apostrophe, an ampersand, a script element.</summary>
    public const string Special2 = "O'Neil & <script>x()</script>";
    public static readonly string Long = string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet ", 12)).TrimEnd();

    public static bool Sweepable(Type type) =>
        type == typeof(string) || type == typeof(bool) || type == typeof(int) || type == typeof(short) || type == typeof(double) || type == typeof(decimal)
        || type.IsEnum || type == typeof(Unit) || type == typeof(Color) || type == typeof(FontUnit) || type == typeof(DateTime) || type == typeof(char)
        || type == typeof(string[]);

    static readonly string[] IdReferences = { "ControlToValidate", "ControlToCompare", "DefaultButton", "DefaultFocus", "AssociatedControlID", "AssociatedUpdatePanelID", "TargetControlID" };

    public static IReadOnlyList<string> Of(PropertyInfo property, bool html)
    {
        var type = property.PropertyType;
        var name = property.Name;
        if (type == typeof(bool)) return new[] { "True", "False" };
        if (type == typeof(int) || type == typeof(short)) return new[] { "0", "3", "-1" };
        if (type == typeof(double) || type == typeof(decimal)) return new[] { "0", "1.5", "-1" };
        if (type.IsEnum) return Enum.GetNames(type);
        if (type == typeof(Unit)) return new[] { "120px", "50%", "-1px", "" };
        if (type == typeof(Color)) return new[] { "Red", "#336699", "Transparent", "" };
        if (type == typeof(FontUnit)) return new[] { "Large", "14pt", "" };
        if (type == typeof(DateTime)) return new[] { "2024-05-15", "" };
        if (type == typeof(char)) return new[] { "/", "" };
        if (type == typeof(string[])) return new[] { "Code", "Code,Name", "" };
        // Strings, by their kind.
        if (name.EndsWith("Url", StringComparison.Ordinal) || (html && name is "Src" or "HRef" or "Action")) return new[] { "", "~/img/a b.png", "http://example.com/a?b=1&c=<2>", "javascript:alert('x')" };
        if (IdReferences.Contains(name) || name.EndsWith("ControlID", StringComparison.Ordinal)) return new[] { "", "v", "missing" };
        if (name.EndsWith("FormatString", StringComparison.Ordinal) || name == "DataFormatString") return new[] { "", "[{0}]", "{0:C}", "{bad" };
        if (name.EndsWith("Field", StringComparison.Ordinal) || name.EndsWith("Fields", StringComparison.Ordinal)) return new[] { "", "Name", "Missing" };
        if (name == "AccessKey") return new[] { "", "k", "kk" };
        if (name is "ValidationGroup" or "GroupName" or "Name") return new[] { "", "g1" };
        if (name == "ValidationExpression" || name.EndsWith("RegularExpression", StringComparison.Ordinal)) return new[] { "", @"\d+", "[" };
        if (name is "ValueToCompare" or "MinimumValue" or "MaximumValue" or "InitialValue") return new[] { "", "5", "abc" };
        if (name == "Target") return new[] { "", "_blank", "frame1" };
        if (name is "CssClass" or "Class") return new[] { "", "probe-class", "a b" };
        if (name.StartsWith("OnClient", StringComparison.Ordinal) || name == "ClientValidationFunction") return new[] { "", "return confirm('x');", "alert(\"<&>\")" };
        if (name == "DataMember") return new[] { "", "x" };
        return new[] { "", "Probe text", Special, Special2, Long };
    }

    /// <summary>
    /// One typical value of a style's own property (a style's sub-properties are many: its BackColor, CssClass and Font-Bold
    /// are swept, and each property of its own class at one value that is not its default), or none.
    /// </summary>
    public static string Typical(PropertyInfo property, object style)
    {
        var type = property.PropertyType;
        object current = null;
        try { if (style != null) current = property.GetValue(style); } catch (Exception) { }
        if (type == typeof(bool)) return current is true ? "False" : "True";
        if (type == typeof(int) || type == typeof(short)) return "2";
        if (type.IsEnum) return Enum.GetNames(type).FirstOrDefault(n => current == null || !Equals(Enum.Parse(type, n), current));
        if (type == typeof(Unit)) return "5px";
        if (type == typeof(Color)) return "Blue";
        if (type == typeof(FontUnit)) return "Small";
        if (type == typeof(string)) return property.Name.EndsWith("Url", StringComparison.Ordinal) ? "~/img.png" : "probe";
        return null;
    }
}
