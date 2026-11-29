using System.Text.RegularExpressions;

namespace FrameworkOnCore.Analysis;

/// <summary>
/// MSBuild's escapes (%XX: a character MSBuild takes for its own, written as its code), in one place. Undone, each %XX is the
/// one character of that code, as MSBuild's EscapingUtilities has it (Uri.UnescapeDataString, used once, reads %E3%81%82 as
/// one UTF-8 character): three copies of the regular expression did this, one more Uri's way. Escaped, what each context
/// takes for MSBuild's own: an item's name, a value on the command line, a path (only a '%' before two hexadecimal digits).
/// </summary>
public static class MSBuildText
{
    static readonly Regex escaped = new("%([0-9A-Fa-f]{2})", RegexOptions.Compiled);

    /// <summary>The text with MSBuild's escapes undone ("Copy%20%281%29.cs": "Copy (1).cs").</summary>
    public static string Unescape(string text) => escaped.Replace(text, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    /// <summary>An item's name as MSBuild writes names (its wildcards, separators, property and item references escaped).</summary>
    public static string EscapeItem(string name) => Regex.Replace(name, @"[%$@;?*'()]", m => "%" + ((int)m.Value[0]).ToString("X2"));

    /// <summary>A value on MSBuild's command line (-p:Name=value) as itself: the characters MSBuild takes there for its own, escaped.</summary>
    public static string EscapeValue(string value) => Regex.Replace(value, @"[%$@;,'()*?""]", m => "%" + ((int)m.Value[0]).ToString("X2"));

    /// <summary>A path as itself: a '%' that MSBuild would take for an escape (two hexadecimal digits after it) written "%25".</summary>
    public static string EscapePath(string path) => Regex.Replace(path, "%(?=[0-9A-Fa-f]{2})", "%25");
}
