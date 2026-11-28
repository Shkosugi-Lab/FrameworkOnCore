using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using FrameworkOnCore.Parity;

namespace FrameworkOnCore.Runtime.Tests.Web.ControlSweep;

/// <summary>
/// A case's requests, as a browser makes them, the same against IIS and the port: the page (get); the form posted back
/// as it is, by the page's own Submit button (post: the view state's round trip, the post data loaded again, the page
/// validated); its control's first input changed and posted the same way (change: a text "changed & more", a check box
/// toggled, a radio button checked, a list's last item selected; the change events); and its control's first postback (click:
/// its first submit or image button, or its first __doPostBack / WebForm_PostBackOptions target: a link, a pager, a
/// calendar's day, a menu's item). Each answer as lines: what was sent, the status, the page as compared (SweepSnapshot).
/// </summary>
sealed class SweepClient : IDisposable
{
    /// <summary>A browser's, the same on both sides (WebControlsParity's: the controls render by the browser's capabilities).</summary>
    const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36 Edg/120.0.0.0";

    readonly HttpClient client;
    readonly string root;
    readonly Regex siteFolder;

    public SweepClient(string root, string siteFolder)
    {
        this.root = root.TrimEnd('/');
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(300) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US");
        var folder = siteFolder.TrimEnd('\\', '/');
        this.siteFolder = new Regex(string.Join("|", new[] { folder, folder.Replace('\\', '/') }.Distinct().Select(f => Regex.Escape(f) + @"[\\/]?")), RegexOptions.IgnoreCase);
    }

    public void Dispose() => client.Dispose();

    public async Task<SortedDictionary<string, IReadOnlyList<string>>> Run(SweepCase sweepCase)
    {
        var states = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var url = root + "/" + sweepCase.Page;
        var (lines, body, status) = await Send("get", url, null);
        states["get"] = lines;
        if (status != 200) return states;
        // (a form of its own for each: Change changes its fields)
        var form = SweepForm.Parse(body, url);
        states["post"] = (await Send("post b", form.Action, form.Submit("b"))).Lines;
        if (SweepForm.Parse(body, url).Change() is { } change) states["change"] = (await Send(change.What, form.Action, change.Fields)).Lines;
        if (SweepForm.Parse(body, url).Click() is { } click)
        {
            var clicked = await Send(click.What, form.Action, click.Fields);
            states["click"] = clicked.Lines;
            // The page the postback made, posted back again: the state its event left (an index, a mode, the rows bound again).
            if (clicked.Status == 200)
            {
                var again = SweepForm.Parse(clicked.Body, url);
                states["click.post"] = (await Send("post b", again.Action, again.Submit("b"))).Lines;
            }
        }
        // An UpdatePanel's partial postback (its button "ub", the ScriptManager "sm"): the delta of the panel.
        if (body.Contains("PageRequestManager._initialize('sm'", StringComparison.Ordinal) && form.Async("sm", "c", "ub") is { } async)
            states["async"] = (await Send(async.What, form.Action, async.Fields, partial: true)).Lines;
        return states;
    }

    async Task<(IReadOnlyList<string> Lines, string Body, int Status)> Send(string what, string url, IReadOnlyList<KeyValuePair<string, string>> fields, bool partial = false)
    {
        using var request = new HttpRequestMessage(fields == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (fields != null) request.Content = new FormUrlEncodedContent(fields);
        if (partial) request.Headers.TryAddWithoutValidation("X-MicrosoftAjax", "Delta=true");
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var lines = new List<string> { "request = " + what, "status = " + (int)response.StatusCode };
        if (response.Headers.Location is { } location) lines.Add("location = " + location.OriginalString);
        lines.AddRange(SweepSnapshot.Page(body, (int)response.StatusCode, siteFolder));
        return (lines, body, (int)response.StatusCode);
    }
}

/// <summary>A page's answer as compared.</summary>
static class SweepSnapshot
{
    static readonly Regex Title = new(@"<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    static readonly Regex Detail = new(@"(Exception Details|Parser Error Message|Compiler Error Message):\s*</b>(.*?)<br", RegexOptions.Singleline);

    /// <summary>
    /// The page, normalized as WebControlsParity's rendering layer (RenderNormalization), as lines; a server's error page
    /// (500: its stack, versions and source are the server's own) as its title and its message.
    /// </summary>
    public static IEnumerable<string> Page(string body, int status, Regex siteFolder)
    {
        if (status >= 500)
        {
            var title = Title.Match(body);
            var detail = Detail.Match(body);
            yield return "error = " + (title.Success ? Parameter(Squeeze(title.Groups[1].Value)) : "(no title)");
            if (detail.Success) yield return "detail = " + detail.Groups[1].Value + ": " + Regex.Replace(Parameter(Squeeze(siteFolder.Replace(detail.Groups[2].Value, "{site}"))), @" \[param [^\]]*\]$", "");
            yield break;
        }
        // A partial postback's delta: its state fields' lengths and values (the machine key's, as the page's fields).
        body = DeltaState.Replace(body, "{n}|hiddenField|$1|{$1}|");
        foreach (var line in RenderNormalization.Normalize(body, siteFolder).Split('\n')) yield return line;
    }

    static readonly Regex DeltaState = new(@"\d+\|hiddenField\|(__VIEWSTATE|__VIEWSTATEGENERATOR|__EVENTVALIDATION|__PREVIOUSPAGE)\|[^|]*\|");

    /// <summary>
    /// An argument exception's parameter as "[param x]" (WebControlsParity's and Parity.Core's way): .NET Framework writes
    /// "Parameter name: x" on a line of its own (the error page's detail ends before it), .NET "(Parameter 'x')". The
    /// runtime's wording, not System.Web's.
    /// </summary>
    static string Parameter(string text)
    {
        text = Regex.Replace(text, @"\s*(?:<br>)?\s*Parameter name: (\S+)\s*$", " [param $1]");
        return Regex.Replace(text, @" \(Parameter '([^']*)'\)$", " [param $1]");
    }

    static string Squeeze(string text) => Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
}

/// <summary>
/// A page's form as a browser sends it: its fields in document order (a disabled one not sent; a check box or radio button
/// only checked; a list's selected options, a single list's first when none is; buttons only the one that submits).
/// </summary>
sealed class SweepForm
{
    sealed class Field
    {
        public string Name, Id, Kind, Value;
        public bool Checked, Multiple, Disabled;
        public int Position;
        public List<(string Value, bool Selected)> Options;
    }

    static readonly Regex Element = new(
        @"<(?<tag>input)\b(?<a>(?:[^>""']|""[^""]*""|'[^']*')*)>|<(?<tag>select)\b(?<a>(?:[^>""']|""[^""]*""|'[^']*')*)>(?<body>.*?)</select>|<(?<tag>textarea)\b(?<a>(?:[^>""']|""[^""]*""|'[^']*')*)>(?<body>.*?)</textarea>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);
    static readonly Regex Attribute = new(@"([^\s=/>""']+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+)))?");
    static readonly Regex Option = new(@"<option\b(?<a>(?:[^>""']|""[^""]*""|'[^']*')*)>(?<text>[^<]*)", RegexOptions.IgnoreCase);
    static readonly Regex FormTag = new(@"<form\b(?<a>(?:[^>""']|""[^""]*""|'[^']*')*)>", RegexOptions.IgnoreCase);
    static readonly Regex PostBack = new(
        @"__doPostBack\((?:&#39;|')(?<t>.*?)(?:&#39;|'),\s*(?:&#39;|')(?<a>.*?)(?:&#39;|')\)|WebForm_PostBackOptions\((?:&quot;|"")(?<t>.*?)(?:&quot;|""),\s*(?:&quot;|"")(?<a>.*?)(?:&quot;|"")");

    readonly List<Field> fields = new();
    string probe = "";
    int probeStart;
    public string Action { get; private set; }

    static Dictionary<string, string> Attributes(string text)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Attribute.Matches(text))
        {
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : null;
            attributes.TryAdd(m.Groups[1].Value, value == null ? "" : WebUtility.HtmlDecode(value));
        }
        return attributes;
    }

    public static SweepForm Parse(string html, string url)
    {
        var form = new SweepForm();
        var end = html.IndexOf("<!--sweep-log", StringComparison.Ordinal);
        if (end >= 0) html = html[..end];
        var formTag = FormTag.Match(html);
        var action = formTag.Success && Attributes(formTag.Groups["a"].Value).TryGetValue("action", out var a) ? a : "";
        form.Action = new Uri(new Uri(url), action).AbsoluteUri;
        form.probeStart = html.IndexOf("<div id=\"probe\">", StringComparison.Ordinal);
        if (form.probeStart >= 0)
        {
            var formEnd = html.IndexOf("</form>", form.probeStart, StringComparison.Ordinal);
            form.probe = html[form.probeStart..(formEnd < 0 ? html.Length : formEnd)];
        }
        foreach (Match m in Element.Matches(html))
        {
            var attributes = Attributes(m.Groups["a"].Value);
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            var field = new Field
            {
                Name = attributes.GetValueOrDefault("name"),
                Id = attributes.GetValueOrDefault("id"),
                Disabled = attributes.ContainsKey("disabled"),
                Position = m.Index,
                Kind = tag == "input" ? (attributes.GetValueOrDefault("type") ?? "text").ToLowerInvariant() : tag,
            };
            if (tag == "input")
            {
                field.Checked = attributes.ContainsKey("checked");
                field.Value = attributes.GetValueOrDefault("value") ?? (field.Kind is "checkbox" or "radio" ? "on" : "");
            }
            else if (tag == "textarea")
            {
                var text = WebUtility.HtmlDecode(m.Groups["body"].Value);
                field.Value = text.StartsWith("\r\n", StringComparison.Ordinal) ? text[2..] : text.StartsWith('\n') ? text[1..] : text;
            }
            else
            {
                field.Multiple = attributes.ContainsKey("multiple");
                var size = int.TryParse(attributes.GetValueOrDefault("size"), out var s) ? s : 1;
                field.Options = Option.Matches(m.Groups["body"].Value).Select(o =>
                {
                    var optionAttributes = Attributes(o.Groups["a"].Value);
                    return (optionAttributes.GetValueOrDefault("value") ?? WebUtility.HtmlDecode(o.Groups["text"].Value).Trim(), optionAttributes.ContainsKey("selected"));
                }).ToList();
                if (!field.Multiple && size <= 1 && field.Options.Count > 0 && !field.Options.Any(o => o.Selected))
                    field.Options[0] = (field.Options[0].Value, true);
            }
            if (field.Name != null) form.fields.Add(field);
        }
        return form;
    }

    /// <summary>The fields a browser sends, with the button that submits (or none: a script's postback).</summary>
    List<KeyValuePair<string, string>> Values(string button = null, string buttonValue = null, bool image = false)
    {
        var values = new List<KeyValuePair<string, string>>();
        foreach (var field in fields)
        {
            if (field.Disabled) continue;
            switch (field.Kind)
            {
                case "submit" or "button" or "reset" or "image" or "file":
                    if (field.Name == button)
                    {
                        if (image) { values.Add(new(button + ".x", "3")); values.Add(new(button + ".y", "4")); }
                        else values.Add(new(button, buttonValue ?? field.Value));
                    }
                    break;
                case "checkbox" or "radio":
                    if (field.Checked) values.Add(new(field.Name, field.Value));
                    break;
                case "select":
                    foreach (var option in field.Options.Where(o => o.Selected)) values.Add(new(field.Name, option.Value));
                    break;
                default:
                    values.Add(new(field.Name, field.Value ?? ""));
                    break;
            }
        }
        return values;
    }

    public List<KeyValuePair<string, string>> Submit(string button) => Values(button);

    /// <summary>A partial postback as MicrosoftAjax's PageRequestManager sends it: the panel and its button in the script manager's field, __ASYNCPOST.</summary>
    public (string What, List<KeyValuePair<string, string>> Fields)? Async(string manager, string panel, string button)
    {
        if (!fields.Any(f => f.Name == button && f.Kind == "submit" && !f.Disabled)) return null;
        var values = Values(button);
        values.RemoveAll(v => v.Key == manager);
        values.Insert(0, new(manager, panel + "|" + button));
        values.Add(new("__ASYNCPOST", "true"));
        return ("async " + panel + "|" + button, values);
    }

    static bool OfControl(string name) => name == "c" || name.StartsWith("c$", StringComparison.Ordinal);

    bool InProbe(Field field) => probeStart >= 0 && field.Position >= probeStart && field.Position < probeStart + probe.Length;

    /// <summary>The control's first input changed, posted by the page's Submit button.</summary>
    public (string What, List<KeyValuePair<string, string>> Fields)? Change()
    {
        var field = fields.FirstOrDefault(f => InProbe(f) && !f.Disabled && (OfControl(f.Name) || f.Id == "c")
            && f.Kind is not ("submit" or "button" or "reset" or "image" or "file"));
        if (field == null) return null;
        switch (field.Kind)
        {
            case "checkbox": field.Checked = !field.Checked; break;
            case "radio":
                foreach (var other in fields.Where(f => f.Kind == "radio" && f.Name == field.Name)) other.Checked = false;
                field.Checked = true;
                break;
            case "select":
                if (field.Options.Count == 0) return null;
                field.Options = field.Multiple
                    ? field.Options.Select(o => (o.Value, true)).ToList()
                    : field.Options.Select((o, i) => (o.Value, i == field.Options.Count - 1)).ToList();
                break;
            default: field.Value = "changed & more"; break;
        }
        return ("change " + field.Kind + " " + field.Name, Values("b"));
    }

    /// <summary>The control's first postback: a submit or image button of its own, or a script's postback to it.</summary>
    public (string What, List<KeyValuePair<string, string>> Fields)? Click()
    {
        var button = fields.FirstOrDefault(f => InProbe(f) && !f.Disabled && OfControl(f.Name) && f.Kind is "submit" or "image");
        var script = PostBack.Matches(probe).Cast<Match>().FirstOrDefault(m => OfControl(Unescape(m.Groups["t"].Value)));
        if (button != null && (script == null || button.Position - probeStart < script.Index))
            return ("click " + button.Kind + " " + button.Name, Values(button.Name, image: button.Kind == "image"));
        if (script == null) return null;
        var target = Unescape(script.Groups["t"].Value);
        var argument = Unescape(script.Groups["a"].Value);
        var values = Values();
        values.RemoveAll(v => v.Key is "__EVENTTARGET" or "__EVENTARGUMENT");
        values.Insert(0, new("__EVENTTARGET", target));
        values.Insert(1, new("__EVENTARGUMENT", argument));
        return ("click script " + target + " " + argument, values);
    }

    static string Unescape(string text) => Regex.Replace(WebUtility.HtmlDecode(text), @"\\(.)", "$1");
}
