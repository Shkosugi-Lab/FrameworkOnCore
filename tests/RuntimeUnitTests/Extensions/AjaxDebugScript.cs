using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FrameworkOnCore.Runtime.Tests.Extensions;

/// <summary>
/// The debug scripts of System.Web.Extensions (MicrosoftAjax.debug.js and the others) made from the scripts' sources
/// (WebFormsForCore.Web.Extensions/Script: the .jsa files and the .js files they include; Microsoft's reference source,
/// github.com/microsoft/referencesource, MIT), as Microsoft's build made the ones .NET Framework 4.8 serves with
/// &lt;compilation debug="true"&gt; (what it does found by comparing its output with theirs, AjaxDebugScriptTests):
/// <list type="bullet">
/// <item>the preprocessor: #include, #if DEBUG (defined; COPYRIGHT and DEBUGINTERNAL not) / #else / #endif, ##DEBUG lines
/// (Sys.Debug.isDebug true, the debug checks), ##DEBUGINTERNAL lines' indentation only, the .jsa's "//!" header as "//";</item>
/// <item>the comments out (line comments, block comments: a block of lines one empty line), the empty lines out (the lines
/// of spaces stay), the documentation comments without their text;</item>
/// <item>each documented function's checks of its arguments from its documentation (Function._validateParams; a setter's
/// from its getter's value; Error.parameterCount for one that takes none; validationOptions);</item>
/// <item>the functions named after what they are assigned to (Sys.Component.create: Sys$Component$create), a prototype's
/// functions taken out before it (function Sys$Component$get_id() ... and get_id: Sys$Component$get_id in it).</item>
/// </list>
/// </summary>
static class AjaxDebugScript
{
    /// <summary>The debug script of a .jsa (its name without the folder), its lines joined by CR LF as Microsoft's are.</summary>
    public static string Generate(string scriptFolder, string jsa)
    {
        var lines = new List<string>();
        lastIndent = null;
        lastName = null;
        Expand(scriptFolder, jsa, lines);
        lines = Comments(lines);
        lines = Functions(lines);
        return string.Join("\r\n", lines) + "\r\n";
    }

    // ---- the preprocessor

    static void Expand(string folder, string file, List<string> output)
    {
        var path = Path.Combine(folder, file.Replace('\\', Path.DirectorySeparatorChar));
        var conditions = new Stack<(bool Active, bool Taken)>();
        bool Active() => conditions.All(c => c.Active);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.TrimStart('﻿');
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#if ", StringComparison.Ordinal))
            {
                var value = trimmed[4..].Trim() == "DEBUG";
                conditions.Push((value, value));
                continue;
            }
            if (trimmed.StartsWith("#else", StringComparison.Ordinal))
            {
                var (_, taken) = conditions.Pop();
                conditions.Push((!taken, true));
                continue;
            }
            if (trimmed.StartsWith("#endif", StringComparison.Ordinal)) { conditions.Pop(); continue; }
            if (!Active()) continue;
            if (trimmed.StartsWith("#include ", StringComparison.Ordinal))
            {
                Expand(folder, trimmed[9..].Trim().Trim('"'), output);
                continue;
            }
            // (its indentation stays, as Microsoft's)
            if (trimmed.StartsWith("##DEBUGINTERNAL", StringComparison.Ordinal)) { output.Add(Indent(line)); continue; }
            if (trimmed.StartsWith("##DEBUG ", StringComparison.Ordinal)) { output.Add(Indent(line) + trimmed[8..]); continue; }
            // (a .jsa's header: the debug script's)
            if (line.StartsWith("//!", StringComparison.Ordinal)) { output.Add("\u0001//" + line[3..]); continue; }
            output.Add(line);
        }
    }

    // ---- the comments

    static List<string> Comments(List<string> lines)
    {
        var output = new List<string>();
        var block = false;
        foreach (var line in lines)
        {
            if (line.StartsWith('\u0001')) { output.Add(line[1..]); continue; }
            if (block)
            {
                var close = line.IndexOf("*/", StringComparison.Ordinal);
                if (close < 0) continue;
                block = false;
                var after = line[(close + 2)..];
                if (after.Trim().Length > 0) output.Add(after);
                continue;
            }
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("///", StringComparison.Ordinal)) { output.Add(line.TrimEnd()); continue; }
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
            // (a line of spaces only stays: the one after each source file's copyright, as Microsoft's; a line's own
            // trailing spaces too)
            if (line.Length == 0) continue;
            if (line.Trim().Length == 0) { output.Add(line); continue; }
            var code = WithoutComments(line, out var opens);
            if (opens)
            {
                block = true;
                // (a block of comment lines: one line, what is before it, as Microsoft's)
                if (code.Trim().Length == 0) { output.Add(code); continue; }
            }
            if (code.Trim().Length == 0) continue;
            output.Add(code);
        }
        return output;
    }

    // The line without its comments ("//" to its end, "/* */" in it; opens: a "/*" not closed on it), not in a string
    // nor a regular expression.
    static string WithoutComments(string line, out bool opens)
    {
        opens = false;
        var result = new System.Text.StringBuilder(line.Length);
        char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                result.Append(c);
                if (c == '\\' && i + 1 < line.Length) { result.Append(line[++i]); continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'') { quote = c; result.Append(c); continue; }
            if (c == '/' && i + 1 < line.Length)
            {
                if (line[i + 1] == '/') return result.ToString();
                if (line[i + 1] == '*')
                {
                    var close = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (close < 0) { opens = true; return result.ToString(); }
                    i = close + 1;
                    continue;
                }
                // A regular expression where a value starts (after "(", ",", "=", ":", "[", "!", "&", "|", "?", "{", ";", "return").
                var before = result.ToString().TrimEnd();
                if (before.Length == 0 || "(,=:[!&|?{};".Contains(before[^1]) || before.EndsWith("return", StringComparison.Ordinal))
                {
                    var start = i;
                    for (i++; i < line.Length && line[i] != '/'; i++)
                    {
                        if (line[i] == '\\') i++;
                        else if (line[i] == '[')
                            for (i++; i < line.Length && line[i] != ']'; i++) if (line[i] == '\\') i++;
                    }
                    result.Append(line, start, Math.Min(i + 1, line.Length) - start);
                    continue;
                }
            }
            result.Append(c);
        }
        return result.ToString();
    }

    // ---- the functions

    static readonly Regex Assigned = new(@"^(?<indent>\s*)(?<head>(?:var\s+[\w$]+\s*=\s*)?(?:[\w$]+(?:\.[\w$]+)+\s*=\s*)+)function\s*(?<rest>\((?<args>[^)]*)\)\s*\{.*)$");
    static readonly Regex Prototype = new(@"^(?<lead>\s*)(?<name>[\w$]+(?:\.[\w$]+)*)\.prototype\s*=\s*\{\s*$");
    static readonly Regex Anonymous = new(@"function\s*\((?<args>[^)]*)\)\s*\{\s*$");

    // The name of the last function documented: an anonymous one's summary has it (Microsoft's build's).
    [ThreadStatic] static string lastName;
    static readonly Regex Member = new(@"^    (?<name>[\w$]+)\s*:\s*function\s*(?<rest>\((?<args>[^)]*)\)\s*\{\s*)$");
    static readonly Regex MemberEnd = new(@"^    \}");
    static readonly Regex Named = new(@"^\s*function\s+(?<name>[\w$]+)\s*\((?<args>[^)]*)\)\s*\{\s*$");

    // The indentation of the last documentation written: the checks of a function without one are written at it (Microsoft's
    // build's: an event's handler check, a setter's from its getter).
    [ThreadStatic] static string lastIndent;

    static string Dollars(string dotted) => dotted.Replace(".prototype.", ".").Replace('.', '$');

    static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

    static List<string> Functions(List<string> lines)
    {
        var output = new List<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var prototype = Prototype.Match(line);
            if (prototype.Success)
            {
                var end = lines.FindIndex(i + 1, l => l.StartsWith('}'));
                if (end > i && TakeOut(lines, i, end, prototype.Groups["name"].Value, output)) { i = end; continue; }
            }
            var assigned = Assigned.Match(line);
            if (assigned.Success)
            {
                var full = Regex.Matches(assigned.Groups["head"].Value, @"([\w$]+(?:\.[\w$]+)+)\s*=").Select(m => m.Groups[1].Value).Last();
                output.Add(assigned.Groups["indent"].Value + assigned.Groups["head"].Value + "function " + Dollars(full) + assigned.Groups["rest"].Value);
                i = Body(lines, i + 1, full.Replace(".prototype.", "."), assigned.Groups["args"].Value, output, Kind.Assigned, null);
                continue;
            }
            // A function named already (function Sys$Enum$parse(value, ignoreCase)): its documentation as an assigned one's.
            var named = Named.Match(line);
            if (named.Success && i + 1 < lines.Count && lines[i + 1].TrimStart().StartsWith("///", StringComparison.Ordinal))
            {
                output.Add(line);
                i = Body(lines, i + 1, named.Groups["name"].Value.Replace('$', '.'), named.Groups["args"].Value, output, Kind.Assigned, null);
                continue;
            }
            // An anonymous function documented (an object's member: Sys.Observer's methods): its summary the last name's.
            var anonymous = Anonymous.Match(line);
            if (anonymous.Success && lastName != null && i + 1 < lines.Count && lines[i + 1].TrimStart().StartsWith("///", StringComparison.Ordinal))
            {
                output.Add(line);
                i = Body(lines, i + 1, lastName, anonymous.Groups["args"].Value, output, Kind.Anonymous, null);
                continue;
            }
            output.Add(line);
        }
        return output;
    }

    enum Kind { Assigned, Member, Anonymous }

    // A prototype's functions taken out before it, their names in it (false: not a prototype of members one per line).
    static bool TakeOut(List<string> lines, int start, int end, string type, List<string> output)
    {
        var found = new List<(int Start, int Close, Match Member)>();
        for (var i = start + 1; i < end; i++)
        {
            var member = Member.Match(lines[i]);
            if (!member.Success) continue;
            var close = lines.FindIndex(i + 1, l => MemberEnd.IsMatch(l));
            if (close < 0 || close > end) return false;
            found.Add((i, close, member));
            i = close;
        }
        if (found.Count == 0) return false;
        // The getters' values (a setter's check: its getter's value)
        var values = new Dictionary<string, XElement>();
        foreach (var (first, _, member) in found)
            if (member.Groups["name"].Value.StartsWith("get_", StringComparison.Ordinal) && Docs(lines, first + 1) is { } doc && doc.Element("value") is { } value)
                values[member.Groups["name"].Value[4..]] = value;
        var functions = new List<string>();
        var members = new List<string>();
        var next = 0;
        for (var i = start + 1; i < end; i++)
        {
            if (next < found.Count && found[next].Start == i)
            {
                var (first, close, member) = found[next++];
                var name = member.Groups["name"].Value;
                var dollars = Dollars(type + "." + name);
                functions.Add("    function " + dollars + member.Groups["rest"].Value);
                var body = lines.GetRange(first + 1, close - first - 1);
                values.TryGetValue(name.StartsWith("set_", StringComparison.Ordinal) ? name[4..] : "", out var getter);
                Body(body, 0, type + "." + name, member.Groups["args"].Value, functions, Kind.Member, getter, untilEnd: true);
                functions.Add("    }");
                // (what follows its "}": its comma, the spaces after it)
                members.Add("    " + name + ": " + dollars + lines[close][(lines[close].IndexOf('}') + 1)..]);
                i = close;
                continue;
            }
            // (its lines of spaces out, as Microsoft's)
            if (lines[i].Trim().Length > 0) members.Add(lines[i]);
        }
        // (spaces before the prototype's name: a line of their own before its functions, as Microsoft's)
        var lead = Indent(lines[start]);
        if (lead.Length > 0) output.Add(lead);
        output.AddRange(functions);
        output.Add(lines[start][lead.Length..]);
        output.AddRange(members);
        output.Add(lines[end]);
        return true;
    }

    static XElement Docs(List<string> lines, int first)
    {
        var docs = new List<string>();
        for (var i = first; i < lines.Count && lines[i].TrimStart().StartsWith("///", StringComparison.Ordinal); i++) docs.Add(lines[i].TrimStart()[3..]);
        if (docs.Count == 0) return null;
        // The elements by their opening tags (a line that starts with one) and their attributes; their text is not wanted
        // (it is no XML at times: "&", "<" in an example).
        var doc = new XElement("doc");
        foreach (var text in docs)
        {
            var tag = Regex.Match(text.Trim(), @"^<(?<name>[A-Za-z]+)(?<attributes>(?:\s+[\w:]+\s*=\s*""[^""]*"")*)\s*/?>");
            if (!tag.Success) continue;
            var element = new XElement(tag.Groups["name"].Value);
            foreach (Match attribute in Regex.Matches(tag.Groups["attributes"].Value, @"([\w:]+)\s*=\s*""([^""]*)"""))
                element.SetAttributeValue(attribute.Groups[1].Value, System.Net.WebUtility.HtmlDecode(attribute.Groups[2].Value));
            doc.Add(element);
        }
        return doc;
    }

    // A function's body from its first line: its documentation without its text, the checks of its arguments; the index of
    // its last line taken (untilEnd: the list's lines all copied).
    static int Body(List<string> lines, int first, string fullName, string args, List<string> output, Kind kind, XElement getterValue, bool untilEnd = false)
    {
        var i = first;
        while (i < lines.Count && lines[i].TrimStart().StartsWith("///", StringComparison.Ordinal)) i++;
        var parameters = args.Split(',').Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var member = fullName[(fullName.LastIndexOf('.') + 1)..];
        var handler = kind == Kind.Member && (member.StartsWith("add_", StringComparison.Ordinal) || member.StartsWith("remove_", StringComparison.Ordinal));
        var indent = i == first ? lastIndent ?? Indent(lines[first]) : Indent(lines[first]);
        var summaryName = kind == Kind.Anonymous ? lastName : fullName;
        if (i > first)
        {
            lastIndent = indent;
            if (kind != Kind.Anonymous) lastName = fullName;
            // A function in the documentation's text (an example's: "function checkParam(", "Sys.UI.LineType = function()"):
            // the name a generated summary has (Microsoft's build's).
            for (var k = first; k < i; k++)
                foreach (Match m in Regex.Matches(lines[k], @"function\s+(?<name>[\w$]+)\s*\(|(?<name>[\w$]+(?:\.[\w$]+)*)\s*=\s*function\s*\("))
                    lastName = summaryName = m.Groups["name"].Value;
        }
        if (i > first || getterValue != null || handler)
            Document(i > first ? Docs(lines, first) ?? new XElement("doc") : new XElement("doc"), indent, fullName, summaryName, parameters, kind, getterValue, output);
        if (untilEnd)
        {
            for (; i < lines.Count; i++) output.Add(lines[i]);
            return lines.Count - 1;
        }
        return i - 1;
    }

    // A constructor: a type's name (Sys.Component, Sys._Application), not a member's.
    static bool IsConstructor(string fullName)
    {
        var member = fullName[(fullName.LastIndexOf('.') + 1)..].TrimStart('_');
        return member.Length > 0 && char.IsUpper(member[0]);
    }

    static string PropertyLocid(string fullName)
    {
        var dot = fullName.LastIndexOf('.');
        return "P:J#" + fullName[..(dot + 1)] + fullName[(dot + 5)..];
    }

    // Assigned (X.y = function): its summary first (the name's when it has none), no value. A prototype's member: a
    // getter's value alone (no summary), a setter's check of its value (its own documentation's or its getter's), else its
    // summary first.
    static void Document(XElement doc, string indent, string fullName, string summaryName, List<string> parameters, Kind kind, XElement getterValue, List<string> output)
    {
        var member = fullName[(fullName.LastIndexOf('.') + 1)..];
        var getter = kind == Kind.Member && member.StartsWith("get_", StringComparison.Ordinal);
        var setter = kind == Kind.Member && member.StartsWith("set_", StringComparison.Ordinal);
        var options = doc.Elements("validationOptions").ToList();
        var validate = !options.Any(v => string.Equals((string)v.Attribute("enabled"), "false", StringComparison.OrdinalIgnoreCase));
        var count = !options.Any(v => string.Equals((string)v.Attribute("validateCount"), "false", StringComparison.OrdinalIgnoreCase));
        var elements = doc.Elements().Where(e => e.Name.LocalName is not "validationOptions" and not "example").ToList();
        var specs = new List<string>();
        var value = elements.FirstOrDefault(e => e.Name.LocalName == "value");
        var adder = kind == Kind.Member && member.StartsWith("add_", StringComparison.Ordinal);
        var remover = kind == Kind.Member && member.StartsWith("remove_", StringComparison.Ordinal);
        if (adder || remover)
        {
            // An event's: its handler a function; add_'s summary its event's (E:J#Type.event).
            var summary = elements.FirstOrDefault(e => e.Name.LocalName == "summary");
            if (adder)
                output.Add(indent + "/// <summary locid=\"" + ((string)summary?.Attribute("locid") ?? "E:J#" + fullName[..(fullName.LastIndexOf('.') + 1)] + member[4..]) + "\" />");
            if (!validate) return;
            output.Add(indent + "var e = Function._validateParams(arguments, [{name: \"" + (parameters.FirstOrDefault() ?? "handler") + "\", type: Function}]);");
            output.Add(indent + "if (e) throw e;");
            return;
        }
        if (setter)
        {
            var own = value ?? getterValue;
            if (own != null) specs.Add(Spec(parameters.FirstOrDefault() ?? "value", own));
            elements.RemoveAll(e => e.Name.LocalName is "value" or "summary");
        }
        else if (getter && value != null) elements.RemoveAll(e => e.Name.LocalName == "summary");
        else
        {
            var summary = elements.FirstOrDefault(e => e.Name.LocalName == "summary");
            elements.Remove(summary);
            if (kind != Kind.Member) elements.RemoveAll(e => e.Name.LocalName == "value");
            var locid = (string)summary?.Attribute("locid") ?? "M:J#" + summaryName + (kind != Kind.Member && IsConstructor(summaryName) ? ".#ctor" : "");
            output.Add(indent + "/// <summary locid=\"" + locid + "\" />");
        }
        foreach (var element in elements)
        {
            var attributes = element.Attributes().ToList();
            switch (element.Name.LocalName)
            {
                case "summary":
                    break;
                case "value":
                    if (element.Attribute("locid") == null) attributes.Add(new XAttribute("locid", PropertyLocid(fullName)));
                    output.Add(indent + "/// <value" + Attributes(attributes) + "></value>");
                    break;
                case "field":
                    if (element.Attribute("locid") == null && element.Attribute("name") != null)
                        attributes.Add(new XAttribute("locid", "F:J#" + fullName + "." + (string)element.Attribute("name")));
                    output.Add(indent + "/// <field" + Attributes(attributes) + "></field>");
                    break;
                case "param":
                    output.Add(indent + "/// <param" + Attributes(attributes) + "></param>");
                    specs.Add(Spec((string)element.Attribute("name"), element));
                    break;
                default:
                    output.Add(indent + "/// <" + element.Name.LocalName + Attributes(attributes) + "></" + element.Name.LocalName + ">");
                    break;
            }
        }
        if (!validate) return;
        if (setter && specs.Count == 1)
        {
            output.Add(indent + "var e = Function._validateParams(arguments, [" + specs[0] + "]);");
            output.Add(indent + "if (e) throw e;");
        }
        else if (specs.Count > 0)
        {
            output.Add(indent + "var e = Function._validateParams(arguments, [");
            for (var k = 0; k < specs.Count; k++) output.Add(indent + "    " + specs[k] + (k < specs.Count - 1 ? "," : ""));
            output.Add(indent + "]" + (count ? "" : ", false") + ");");
            output.Add(indent + "if (e) throw e;");
        }
        else if (!setter) output.Add(indent + "if (arguments.length !== 0) throw Error.parameterCount();");
    }

    static string Attributes(IEnumerable<XAttribute> attributes) =>
        string.Concat(attributes.Select(a => " " + a.Name.LocalName + "=\"" + a.Value.Replace("\"", "&quot;") + "\""));

    // A parameter's check as Function._validateParams takes it, its keys in Microsoft's order.
    static string Spec(string name, XElement element)
    {
        var parts = new List<string> { "name: \"" + name + "\"" };
        var type = (string)element.Attribute("type");
        if (!string.IsNullOrEmpty(type)) parts.Add("type: " + type);
        foreach (var key in new[] { "mayBeNull", "integer", "domElement", "optional", "parameterArray" })
            if (string.Equals((string)element.Attribute(key), "true", StringComparison.OrdinalIgnoreCase)) parts.Add(key + ": true");
        var elementType = (string)element.Attribute("elementType");
        if (!string.IsNullOrEmpty(elementType)) parts.Add("elementType: " + elementType);
        foreach (var key in new[] { "elementMayBeNull", "elementInteger", "elementDomElement" })
            if (string.Equals((string)element.Attribute(key), "true", StringComparison.OrdinalIgnoreCase)) parts.Add(key + ": true");
        return "{" + string.Join(", ", parts) + "}";
    }
}
