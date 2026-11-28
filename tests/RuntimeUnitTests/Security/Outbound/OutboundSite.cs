using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FrameworkOnCore.Runtime.Tests.Security;

/// <summary>
/// The outbound rules tests' site (OutboundTests): its root (web.config: the probe handler "*.probe", App_Code's
/// OutboundProbe), a folder for each set of URL Rewrite outbound rules (o/{id}: its web.config), each with the same files.
/// The same folder on IIS (iis-golden/outbound.ps1) and on the port (PortServer).
/// </summary>
static class OutboundSite
{
    const string RootConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <system.web>
            <compilation debug="false" targetFramework="4.8" />
            <httpRuntime targetFramework="4.8" />
            <customErrors mode="Off" />
          </system.web>
          <system.webServer>
            <handlers>
              <add name="OutboundProbe" path="*.probe" verb="*" type="OutboundProbe" preCondition="integratedMode" />
            </handlers>
          </system.webServer>
        </configuration>
        """;

    /// <summary>The markup the tag filters are tried on: every tag and attribute IIS's filters name, and the ways HTML writes them.</summary>
    public const string Tags = """
        <html><head profile="/old/profile"><link rel="stylesheet" href="/old/site.css"><script src="/old/app.js"></script><base href="/old/base/"></head>
        <body>
        <a href="/old/a1">double</a>
        <A HREF="/old/a2">upper</A>
        <a href='/old/a3'>single</a>
        <a href=/old/a4>unquoted</a>
        <a  class="c"  href = "/old/a5" >spaces</a>
        <a href="/OLD/a6">the value's case</a>
        <a href="/keep/a7">no match</a>
        <a name="x" title="/old/title" href="/old/a8">after others</a>
        <a href="/old/a9"/><a href="">empty</a><a href>no value</a>
        <a href="/old/&amp;x=1&amp;y=2">entities</a>
        <a href="/old/a10" href="/old/a11">twice</a>
        <a
          href="/old/a12">lines</a>
        <img src="/old/i1.png" longdesc="/old/d1" usemap="/old/m1" alt="/old/alt">
        <form action="/old/f1" method="post"><input type="image" src="/old/in1" usemap="/old/um1"><input value="/old/value"></form>
        <map><area href="/old/ar1"></map><iframe src="/old/if1" longdesc="/old/ifd"></iframe><frame src="/old/fr1" longdesc="/old/frd">
        <div data-src="/old/div1">div</div><span title="/old/span">span</span><meta content="/old/meta">
        <!-- <a href="/old/comment"> -->
        <script>var s = '<a href="/old/inscript">';</script>
        <textarea><a href="/old/textarea"></textarea>
        <a data-href="/old/data">data-href</a><ahref="/old/no"><abbr href="/old/abbr">abbr</abbr>
        text /old/text, PUBLIC-tags
        </body></html>
        """;

    /// <summary>The markup a page cuts in two at each of its positions (do=split, at): what the rules make of a tag cut by a flush.</summary>
    public const string Split = """<p><a id="i" href="/old/s">x /old/t</a></p>""";

    // C# 5 (IIS's .NET Framework compiler).
    const string Probe = """
        using System;
        using System.Text;
        using System.Threading;
        using System.Web;

        public class OutboundProbe : IHttpHandler
        {
            static readonly System.Collections.Generic.Dictionary<string, int> served = new System.Collections.Generic.Dictionary<string, int>();

            public bool IsReusable { get { return true; } }

            public void ProcessRequest(HttpContext context)
            {
                var request = context.Request;
                var response = context.Response;
                var action = request.QueryString["do"] ?? "tags";
                response.ContentType = request.QueryString["type"] ?? "text/html";
                var status = request.QueryString["status"];
                if (status != null) response.StatusCode = int.Parse(status);
                switch (action)
                {
                    case "throw":
                        throw new InvalidOperationException("PUBLIC-throw <a href=\"/old/throw\">");
                    case "redirect":
                        response.Redirect("/old/redirected", false);
                        return;
                    case "headers":
                        response.AppendHeader("X-Probe", "/old/header");
                        response.AppendHeader("X-Multi", "one");
                        response.AppendHeader("X-Multi", "two");
                        response.Cookies.Add(new HttpCookie("a", "1"));
                        response.Cookies.Add(new HttpCookie("b", "2"));
                        response.Write("<a href=\"/old/headers\">headers</a>");
                        return;
                    case "chunks":
                        // A tag cut between two flushes, an attribute's value cut, then a whole one.
                        foreach (var part in new[] { "<html><body><a hr", "ef=\"/old/c1\">one</a><a href=\"/ol", "d/c2\">two</a>", "<a href=\"/old/c3\">three</a></body></html>" })
                        {
                            response.Write(part);
                            response.Flush();
                        }
                        return;
                    case "big":
                    case "bigchunks":
                        var builder = new StringBuilder();
                        for (var i = 0; i < 3000; i++)
                        {
                            builder.Append("<a href=\"/old/b").Append(i).Append("\">").Append(i).Append("</a>\n");
                            if (action == "bigchunks" && i % 100 == 99)
                            {
                                response.Write(builder.ToString());
                                response.Flush();
                                builder.Clear();
                            }
                        }
                        response.Write(builder.ToString());
                        return;
                    case "sjis":
                        response.ContentType = "text/html";
                        response.Charset = "shift_jis";
                        response.ContentEncoding = Encoding.GetEncoding("shift_jis");
                        response.Write("<html><body><a href=\"/old/日本\">日本語 /old/sjis</a></body></html>");
                        return;
                    case "sjisbytes":
                        // Shift_JIS's bytes as they are, the type saying so (or not: charset=none).
                        response.ContentType = request.QueryString["charset"] == "none" ? "text/html" : "text/html; charset=shift_jis";
                        response.BinaryWrite(System.IO.File.ReadAllBytes(context.Server.MapPath("sjis.htm")));
                        return;
                    case "cache":
                        int count;
                        lock (served)
                        {
                            served.TryGetValue(request.Path, out count);
                            served[request.Path] = ++count;
                        }
                        response.Write("<a href=\"/old/cached\">served " + count + "</a>");
                        return;
                    case "split":
                        // The markup cut in two at the position asked for (at), each part flushed.
                        var at = int.Parse(request.QueryString["at"]);
                        response.Write(OutboundTags.Split.Substring(0, at));
                        response.Flush();
                        response.Write(OutboundTags.Split.Substring(at));
                        return;
                    case "empty":
                        return;
                    case "vars":
                        response.Write("<a href=\"/old/vars\">vars</a>");
                        return;
                }
                response.Write(OutboundTags.Text);
            }
        }
        """;

    /// <summary>The files of each folder (the requests' targets).</summary>
    static IEnumerable<(string Path, byte[] Bytes)> Files()
    {
        static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
        yield return ("tags.htm", Utf8(Tags));
        yield return ("a.txt", Utf8("PUBLIC-a.txt /old/text <a href=\"/old/t\">"));
        // (big enough for static compression: minFileSizeForComp 2,700 bytes)
        yield return ("gz.htm", Utf8("<html><body>" + string.Concat(Enumerable.Range(0, 120).Select(i => "<a href=\"/old/g" + i + "\">link " + i + "</a>\n")) + "</body></html>"));
        yield return ("gz.txt", Utf8("PUBLIC-gz.txt " + string.Concat(Enumerable.Range(0, 250).Select(i => "line " + i.ToString("D4") + " /old/ of a text\n"))));
        yield return ("big.htm", Utf8("<html><body>\n" + string.Concat(Enumerable.Range(0, 3000).Select(i => "<a href=\"/old/b" + i + "\">" + i + "</a>\n")) + "</body></html>"));
        yield return ("sjis.htm", Encoding.GetEncoding(932).GetBytes("<html><head><meta charset=\"shift_jis\"></head><body><a href=\"/old/日本\">日本語 /old/sjis</a></body></html>"));
        yield return ("x.css", Utf8("a { background: url(/old/x.png); }"));
    }

    static OutboundSite() => CodePagesEncodingProvider();

    static void CodePagesEncodingProvider() => Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

    public static void Write(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "App_Code"));
        File.WriteAllText(Path.Combine(root, "web.config"), RootConfig);
        File.WriteAllText(Path.Combine(root, "App_Code", "OutboundProbe.cs"), Probe);
        File.WriteAllText(Path.Combine(root, "App_Code", "OutboundTags.cs"),
            "public static class OutboundTags { public const string Text = @\"" + Tags.Replace("\"", "\"\"") + "\"; public const string Split = @\"" + Split.Replace("\"", "\"\"") + "\"; }\n");
        foreach (var folder in OutboundFolders.All)
        {
            var path = Path.Combine(root, "o", folder.Id.Replace('/', Path.DirectorySeparatorChar));
            foreach (var (file, bytes) in Files())
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, file), bytes);
            }
            if (folder.Config != null)
                File.WriteAllText(Path.Combine(path, "web.config"),
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <system.webServer>\n" + folder.Config + "\n  </system.webServer>\n</configuration>\n");
        }
    }

    public static void Delete(string root) => SettingsSite.Delete(root);

    static readonly string[] Kept =
    {
        "Content-Type", "Content-Length", "Transfer-Encoding", "Content-Encoding", "Content-Range", "Location", "Set-Cookie", "X-Powered-By",
        "X-Probe", "X-Multi", "X-Absent", "X-Added", "Cache-Control", "Vary",
    };

    /// <summary>What is kept of an answer: its status line, the headers rules change, its body (IIS's or ASP.NET's error page by its kind).</summary>
    public static string Summary(RawHttp.Answer answer, Target target)
    {
        if (answer.Status == 0) return answer.TimedOut ? "none (timed out)" : "none (closed)";
        string Normal(string s) => s.Replace(target.Host, "{host}").Replace("localhost:" + target.Port, "{host}");
        var text = new StringBuilder();
        text.Append(answer.Status).Append(' ').Append(answer.Reason);
        var body = Body(answer);
        // (an error page's length is its server's: its language, its details; a compressed body's its compressor's)
        var ownLength = body.StartsWith("iis error ", StringComparison.Ordinal) || body.StartsWith("aspnet ", StringComparison.Ordinal) || body.StartsWith("gzip ", StringComparison.Ordinal);
        foreach (var name in Kept)
        {
            if (ownLength && name == "Content-Length") continue;
            var values = answer.All(name).ToList();
            if (values.Count > 0) text.Append(" | ").Append(name).Append(": ").Append(Normal(string.Join(" ; ", values)));
        }
        text.Append(" | body: ").Append(Normal(body));
        return text.ToString();
    }

    static string Body(RawHttp.Answer answer)
    {
        var bytes = answer.Body;
        var prefix = "";
        if (string.Equals(answer.Header("Content-Encoding"), "gzip", StringComparison.OrdinalIgnoreCase) && bytes.Length > 0)
        {
            try
            {
                using var input = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var output = new MemoryStream();
                input.CopyTo(output);
                bytes = output.ToArray();
                prefix = "gzip ";
            }
            catch (InvalidDataException) { prefix = "not gzip "; }
        }
        if (bytes.Length == 0) return prefix + "empty";
        var utf8 = Encoding.UTF8.GetString(bytes);
        // The rules' marks in a page of an error (its text is the server's: its language, its paths, its versions).
        var marks = string.Concat(Regex.Matches(utf8, @"FOC-[A-Z]+|/new/[^""'<> ]*").Select(m => " " + m.Value).Distinct());
        var iisError = Regex.Match(utf8, @"<h3>HTTP (?:Error|エラー) (\d{3}\.\d+)");
        if (iisError.Success) return prefix + "iis error " + iisError.Groups[1].Value + marks;
        var exception = Regex.Match(utf8, @"\[(\w+Exception)\b");
        if (exception.Success) return prefix + "aspnet " + exception.Groups[1].Value + marks;
        // Bytes as they are: ASCII, the others \xNN (the rules' encoding: UTF-8, Shift_JIS).
        var shown = new StringBuilder(prefix);
        foreach (var b in bytes) shown.Append(b >= 0x20 && b < 0x7f || b == '\n' ? ((char)b).ToString() : "\\x" + b.ToString("x2"));
        var all = shown.ToString();
        if (all.Length <= 1500) return all;
        return prefix + "length " + bytes.Length + " sha256 " + Convert.ToHexString(SHA256.HashData(bytes))[..12] +
            " /new/ " + Regex.Matches(utf8, "/new/").Count + " /old/ " + Regex.Matches(utf8, "/old/").Count + " /mid/ " + Regex.Matches(utf8, "/mid/").Count;
    }
}

/// <summary>A folder's rules (its web.config's system.webServer, null: none) and the requests sent to it ("{F}" its URL).</summary>
sealed record OutboundFolder(string Id, string Config, params (string Name, Func<Target, string, RawHttp.Answer[]> Send)[] Requests);

/// <summary>The folders and their requests (OutboundTests): each rule's settings, the tag filters, the body, the headers, the order with compression and caching.</summary>
static class OutboundFolders
{
    static (string, Func<Target, string, RawHttp.Answer[]>) Get(string name, string target, string headers = null) =>
        (name, (t, f) => new[] { t.Get(f + "/" + target, headers) });

    static (string, Func<Target, string, RawHttp.Answer[]>) Twice(string name, string target, string headers = null) =>
        (name, (t, f) => new[] { t.Get(f + "/" + target, headers), t.Get(f + "/" + target, headers) });

    static (string, Func<Target, string, RawHttp.Answer[]>) Raw(string name, string head) =>
        (name, (t, f) => new[] { t.Raw(head.Replace("{F}", f)) });

    static string Rules(string rules, string attributes = "") =>
        "    <rewrite>\n      <outboundRules" + attributes + ">\n" + rules + "\n      </outboundRules>\n    </rewrite>";

    static string Tag(string filter, string pattern = "^/old/(.*)", string value = "/new/{R:1}", string more = "", string name = "r", string rule = "") =>
        $"        <rule name=\"{name}\"{rule}><match filterByTags=\"{filter}\" pattern=\"{pattern}\"{more} /><action type=\"Rewrite\" value=\"{value}\" /></rule>";

    static readonly (string, Func<Target, string, RawHttp.Answer[]>) TagsFile = Get("tags.htm", "tags.htm");
    static readonly (string, Func<Target, string, RawHttp.Answer[]>) TagsPage = Get("tags page", "x.probe");
    static readonly (string, Func<Target, string, RawHttp.Answer[]>) Text = Get("a.txt", "a.txt");

    // A page cut in two at each position of OutboundSite.Split.
    static IEnumerable<(string, Func<Target, string, RawHttp.Answer[]>)> Splits() =>
        Enumerable.Range(1, OutboundSite.Split.Length - 1).Select(at => Get("split at " + at, "x.probe?do=split&at=" + at));

    public static readonly OutboundFolder[] All =
    {
        // ---- no rules: what the site answers
        new("plain", null, TagsFile, Get("sjis.htm", "sjis.htm"), Get("sjis bytes page", "x.probe?do=sjisbytes"),
            Get("chunks page", "x.probe?do=chunks"), Get("split at 10", "x.probe?do=split&at=10")),
        new("body-change-length", Rules("""        <rule name="r"><match pattern="PUBLIC" /><action type="Rewrite" value="FOC" /></rule>"""),
            Get("range of a.txt", "a.txt", "Range: bytes=0-9"), Get("range of a.txt from 5", "a.txt", "Range: bytes=5-"), Get("last bytes of a.txt", "a.txt", "Range: bytes=-6"),
            Raw("HEAD a.txt", "HEAD {F}/a.txt HTTP/1.1\r\nHost: {host}"), Text),
        // ---- a tag cut by a flush
        new("split", Rules(Tag("A")), Splits().ToArray()),
        new("split-body", Rules("""        <rule name="r"><match pattern="/old/" /><action type="Rewrite" value="/new/" /></rule>"""), Splits().ToArray()),
        // ---- the tag filters
        new("a", Rules(Tag("A")), TagsFile, TagsPage, Text,
            Get("x.css", "x.css"),
            Get("chunks page", "x.probe?do=chunks"),
            Raw("chunks page HTTP/1.0", "GET {F}/x.probe?do=chunks HTTP/1.0\r\nHost: {host}"),
            Get("big.htm", "big.htm"),
            Get("big page", "x.probe?do=big"),
            Get("big page in chunks", "x.probe?do=bigchunks"),
            Get("sjis.htm", "sjis.htm"),
            Get("sjis bytes page", "x.probe?do=sjisbytes"),
            Get("sjis bytes page without charset", "x.probe?do=sjisbytes&charset=none"),
            Get("redirect page", "x.probe?do=redirect"),
            Get("status 404 page", "x.probe?status=404"),
            Get("status 500 page", "x.probe?status=500"),
            Get("throwing page", "x.probe?do=throw"),
            Get("empty page", "x.probe?do=empty"),
            Get("json page", "x.probe?type=application/json"),
            Get("png page", "x.probe?type=image/png"),
            Get("xhtml page", "x.probe?type=application/xhtml%2Bxml"),
            Get("no such file", "nothing.htm"),
            Raw("HEAD tags.htm", "HEAD {F}/tags.htm HTTP/1.1\r\nHost: {host}"),
            Raw("HEAD tags page", "HEAD {F}/x.probe HTTP/1.1\r\nHost: {host}"),
            Get("range of tags.htm", "tags.htm", "Range: bytes=0-99"),
            Twice("gz.htm gzip", "gz.htm", "Accept-Encoding: gzip"),
            Twice("gz.txt gzip", "gz.txt", "Accept-Encoding: gzip"),
            Get("big page gzip", "x.probe?do=big", "Accept-Encoding: gzip"),
            Get("tags page gzip", "x.probe", "Accept-Encoding: gzip")),
        new("all", Rules(Tag("A, Area, Base, Form, Frame, Head, IFrame, Img, Input, Link, Script")), TagsFile, TagsPage),
        new("img", Rules(Tag("Img")), TagsFile),
        new("form-input", Rules(Tag("Form, Input")), TagsFile),
        new("custom", Rules(Tag("CustomTags", more: " customTags=\"t\"") + """

                    <customTags>
                      <tags name="t">
                        <tag name="div" attribute="data-src" />
                        <tag name="span" attribute="title" />
                        <tag name="META" attribute="CONTENT" />
                        <tag name="a" attribute="title" />
                      </tags>
                    </customTags>
            """), TagsFile),
        new("a-custom", Rules(Tag("A, CustomTags", more: " customTags=\"t\"") + """

                    <customTags>
                      <tags name="t">
                        <tag name="div" attribute="data-src" />
                      </tags>
                    </customTags>
            """), TagsFile),
        // ---- the body (no tag filter)
        new("body", Rules("""        <rule name="r"><match filterByTags="None" pattern="/old/" /><action type="Rewrite" value="/new/" /></rule>"""),
            TagsFile, TagsPage, Text,
            Get("chunks page", "x.probe?do=chunks"),
            Get("big.htm", "big.htm"),
            Get("big page in chunks", "x.probe?do=bigchunks"),
            Get("sjis.htm", "sjis.htm"),
            Get("sjis bytes page", "x.probe?do=sjisbytes"),
            Get("sjis bytes page without charset", "x.probe?do=sjisbytes&charset=none"),
            Get("range of tags.htm", "tags.htm", "Range: bytes=0-99"),
            Get("range of a.txt", "a.txt", "Range: bytes=10-29"),
            Raw("HEAD tags.htm", "HEAD {F}/tags.htm HTTP/1.1\r\nHost: {host}"),
            Get("no such file", "nothing.htm"),
            Twice("gz.txt gzip", "gz.txt", "Accept-Encoding: gzip"),
            Get("tags page gzip", "x.probe", "Accept-Encoding: gzip")),
        new("body-whole", Rules("""        <rule name="r"><match pattern="/old/(\w+)" /><action type="Rewrite" value="[{R:1}|{R:0}]" /></rule>"""), TagsFile, Text),
        new("body-occurrences", Rules("""        <rule name="r"><match pattern="/old/" occurrences="2" /><action type="Rewrite" value="/new/" /></rule>"""), TagsFile, Text),
        new("tags-occurrences", Rules(Tag("A", more: " occurrences=\"2\"")), TagsFile),
        new("body-head", Rules("""        <rule name="r"><match pattern="&lt;/head&gt;" occurrences="1" /><action type="Rewrite" value="&lt;script src=&quot;/new/track.js&quot;&gt;&lt;/script&gt;&lt;/head&gt;" /></rule>"""), TagsFile),
        // ---- rules one after another
        new("chain", Rules(Tag("A", value: "/mid/{R:1}", name: "r1") + "\n" + Tag("A", pattern: "^/mid/(.*)", name: "r2")), TagsFile),
        new("stop", Rules(Tag("A", value: "/mid/{R:1}", name: "r1", rule: " stopProcessing=\"true\"") + "\n" + Tag("A", pattern: "^/mid/(.*)", name: "r2")), TagsFile),
        new("none-action", Rules("""        <rule name="r1" stopProcessing="true"><match filterByTags="A" pattern="^/old/a1$" /><action type="None" /></rule>""" + "\n" + Tag("A", name: "r2")), TagsFile),
        new("body-then-tags", Rules("""        <rule name="r1"><match pattern="/old/a1" /><action type="Rewrite" value="/old/b1" /></rule>""" + "\n" + Tag("A", name: "r2")), TagsFile),
        new("tags-then-body", Rules(Tag("A", value: "/mid/{R:1}", name: "r1") + "\n" + """        <rule name="r2"><match pattern="/mid/" /><action type="Rewrite" value="/new/" /></rule>"""), TagsFile),
        new("body-stop", Rules("""        <rule name="r1" stopProcessing="true"><match pattern="/old/" /><action type="Rewrite" value="/mid/" /></rule>""" + "\n" + Tag("A", pattern: "^/mid/(.*)", name: "r2")), TagsFile),
        new("body-stop-unmatched", Rules("""        <rule name="r1" stopProcessing="true"><match pattern="/nothing/" /><action type="Rewrite" value="/mid/" /></rule>""" + "\n" + Tag("A", name: "r2")), TagsFile),
        new("tags-stop-then-body", Rules(Tag("A", value: "/mid/{R:1}", name: "r1", rule: " stopProcessing=\"true\"") + "\n" + """        <rule name="r2"><match pattern="/mid/" /><action type="Rewrite" value="/new/" /></rule>"""), TagsFile),
        new("tags-none-stop", Rules("""        <rule name="r1" stopProcessing="true"><match filterByTags="A" pattern="^/old/a1$" /><action type="None" /></rule>""" + "\n" + Tag("A, Img", name: "r2")), TagsFile),
        new("img-then-a", Rules(Tag("Img", value: "/mid/{R:1}", name: "r1", rule: " stopProcessing=\"true\"") + "\n" + Tag("A, Img", pattern: "^/(?:old|mid)/(.*)", name: "r2")), TagsFile),
        new("disabled", Rules(Tag("A", rule: " enabled=\"false\"")), TagsFile),
        // ---- patterns
        new("negate", Rules(Tag("A", pattern: "^/old/", value: "/new/negated{R:0}", more: " negate=\"true\"")), TagsFile),
        new("case", Rules(Tag("A", pattern: "^/OLD/(.*)", more: " ignoreCase=\"false\"")), TagsFile),
        new("wildcard", Rules(Tag("A", pattern: "/old/*", rule: " patternSyntax=\"Wildcard\"")), TagsFile),
        new("exact", Rules(Tag("A", pattern: "/old/a1", value: "/new/exact", rule: " patternSyntax=\"ExactMatch\"")), TagsFile),
        new("empty-value", Rules(Tag("A", pattern: "^/old/a1$", value: "")), TagsFile),
        new("empty-attribute", Rules(Tag("A", pattern: "^$", value: "/new/was-empty")), TagsFile),
        new("vars", "    <rewrite>\n      <rules><rule name=\"in\"><match url=\"^in$\" /><action type=\"Rewrite\" url=\"x.probe?do=vars\" /></rule></rules>\n      <outboundRules>\n" +
            Tag("A", value: "/new/{R:1}|{URL}|{QUERY_STRING}|{REQUEST_URI}|{HTTP_X_PROBE}|{ToLower:{R:0}}|{UrlEncode:{R:0}}|{HtmlEncode:&lt;&amp;&gt;}|{RESPONSE_STATUS}|{RESPONSE_CONTENT_TYPE}|{RESPONSE_X_POWERED_BY}|{HTTP_URL}|{SCRIPT_NAME}") +
            "\n      </outboundRules>\n    </rewrite>",
            Get("vars page", "x.probe?do=vars&q=1", "X-Probe: given"), Get("rewritten", "in?q=2")),
        // ---- conditions
        new("conditions", Rules(Tag("A", value: "/new/{R:1}/{C:1}", more: "").Replace("</rule>", "<conditions><add input=\"{QUERY_STRING}\" pattern=\"on=(\\d)\" /></conditions></rule>")),
            Get("on", "x.probe?on=7"), Get("off", "x.probe")),
        new("conditions-track", Rules(Tag("A", value: "/new/{C:0}-{C:1}-{C:2}").Replace("</rule>", "<conditions><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("both", "x.probe?a=1&b=2")),
        new("conditions-track-beyond", Rules(Tag("A", value: "/new/{C:0}-{C:1}-{C:2}-{C:3}").Replace("</rule>", "<conditions><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("both", "x.probe?a=1&b=2")),
        new("conditions-notrack", Rules(Tag("A", value: "/new/{C:0}-{C:1}").Replace("</rule>", "<conditions trackAllCaptures=\"false\"><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("both", "x.probe?a=1&b=2")),
        new("conditions-notrack-beyond", Rules(Tag("A", value: "/new/{C:2}").Replace("</rule>", "<conditions trackAllCaptures=\"false\"><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("both", "x.probe?a=1&b=2")),
        new("conditions-any", Rules(Tag("A", value: "/new/{C:1}").Replace("</rule>", "<conditions logicalGrouping=\"MatchAny\"><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("b only", "x.probe?b=5"), Get("a only", "x.probe?a=4"), Get("none", "x.probe?c=1")),
        new("conditions-any-c0", Rules(Tag("A", value: "/new/{C:0}").Replace("</rule>", "<conditions logicalGrouping=\"MatchAny\"><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("b only", "x.probe?b=5"), Get("a only", "x.probe?a=4")),
        new("conditions-any-notrack", Rules(Tag("A", value: "/new/{C:0}-{C:1}").Replace("</rule>", "<conditions logicalGrouping=\"MatchAny\" trackAllCaptures=\"false\"><add input=\"{QUERY_STRING}\" pattern=\"a=(\\d)\" /><add input=\"{QUERY_STRING}\" pattern=\"b=(\\d)\" /></conditions></rule>")),
            Get("b only", "x.probe?b=5"), Get("a only", "x.probe?a=4")),
        new("rule-beyond", Rules(Tag("A", value: "/new/{R:2}")), TagsFile),
        new("body-beyond", Rules("""        <rule name="r"><match pattern="/old/" /><action type="Rewrite" value="/new/{R:1}" /></rule>"""), TagsFile),
        new("header-beyond", Rules("""        <rule name="h"><match serverVariable="RESPONSE_X_Powered_By" pattern=".*" /><action type="Rewrite" value="{R:1}" /></rule>"""), TagsFile),
        new("conditions-status", Rules(Tag("A").Replace("</rule>", "<conditions><add input=\"{RESPONSE_STATUS}\" pattern=\"^404\" /></conditions></rule>")),
            Get("404", "x.probe?status=404"), Get("200", "x.probe")),
        // ---- preconditions
        new("pre-html", Rules("""
                    <rule name="r" preCondition="html"><match pattern="/old/" /><action type="Rewrite" value="/new/" /></rule>
                    <preConditions><preCondition name="html"><add input="{RESPONSE_CONTENT_TYPE}" pattern="^text/html" /></preCondition></preConditions>
            """), TagsFile, Text, Get("text page", "x.probe?type=text/plain"), Twice("gz.txt gzip", "gz.txt", "Accept-Encoding: gzip"), Get("no such file", "nothing.htm")),
        new("pre-any", Rules("""
                    <rule name="r" preCondition="p"><match pattern="/old/" /><action type="Rewrite" value="/new/" /></rule>
                    <preConditions><preCondition name="p" logicalGrouping="MatchAny"><add input="{RESPONSE_CONTENT_TYPE}" pattern="^text/plain" /><add input="{URL}" pattern="\.css$" /></preCondition></preConditions>
            """), TagsFile, Text, Get("x.css", "x.css")),
        new("pre-status", Rules("""
                    <rule name="r" preCondition="p"><match pattern="/old/" /><action type="Rewrite" value="/new/" /></rule>
                    <preConditions><preCondition name="p"><add input="{RESPONSE_STATUS}" pattern="^200$" negate="true" /></preCondition></preConditions>
            """), TagsPage, Get("404", "x.probe?status=404")),
        // ---- the response's headers
        new("headers", Rules("""
                    <rule name="h1"><match serverVariable="RESPONSE_X_Probe" pattern="^/old/(.*)" /><action type="Rewrite" value="/new/{R:1}" /></rule>
                    <rule name="h2"><match serverVariable="RESPONSE_X_Absent" pattern="^$" /><action type="Rewrite" value="created" /></rule>
                    <rule name="h3"><match serverVariable="RESPONSE_Set_Cookie" pattern="(.*)" /><action type="Rewrite" value="{R:1}; HttpOnly" /></rule>
                    <rule name="h4"><match serverVariable="RESPONSE_Location" pattern="^(https?://[^/]+)?/old/(.*)" /><action type="Rewrite" value="/new/{R:2}" /></rule>
                    <rule name="h5"><match serverVariable="RESPONSE_X_Multi" pattern="(.*)" /><action type="Rewrite" value="[{R:1}]" /></rule>
                    <rule name="h6"><match serverVariable="RESPONSE_Content_Type" pattern="^text/html(.*)" /><action type="Rewrite" value="text/x-html{R:1}" /></rule>
            """), Get("headers page", "x.probe?do=headers"), Get("redirect page", "x.probe?do=redirect"), TagsFile, Text, Get("no such file", "nothing.htm"),
            Get("headers page gzip", "x.probe?do=headers", "Accept-Encoding: gzip")),
        new("headers-append", Rules("""
                    <rule name="h1"><match serverVariable="RESPONSE_X_Probe" pattern=".*" /><action type="Rewrite" value="added" replace="false" /></rule>
                    <rule name="h2"><match serverVariable="RESPONSE_X_Absent" pattern=".*" /><action type="Rewrite" value="x" replace="false" /></rule>
                    <rule name="h3"><match serverVariable="RESPONSE_X_Powered_By" pattern=".*" /><action type="Rewrite" value="{R:0}+" /></rule>
            """), Get("headers page", "x.probe?do=headers"), TagsFile),
        new("headers-and-body", Rules("""
                    <rule name="h"><match serverVariable="RESPONSE_X_Probe" pattern="^/old/(.*)" /><action type="Rewrite" value="/new/{R:1}" /></rule>
                    <rule name="b"><match filterByTags="A" pattern="^/old/(.*)" /><action type="Rewrite" value="/new/{R:1}" /></rule>
            """), Get("headers page", "x.probe?do=headers"), Get("headers page gzip", "x.probe?do=headers", "Accept-Encoding: gzip")),
        // ---- before the cache (rewriteBeforeCache), compression, IIS's output cache
        new("before-cache", Rules(Tag("A") + "\n" + """        <rule name="h"><match serverVariable="RESPONSE_X_Powered_By" pattern=".*" /><action type="Rewrite" value="foc" /></rule>""", " rewriteBeforeCache=\"true\""),
            TagsFile, TagsPage, Get("chunks page", "x.probe?do=chunks"), Get("tags page gzip", "x.probe", "Accept-Encoding: gzip"), Twice("gz.htm gzip", "gz.htm", "Accept-Encoding: gzip")),
        new("output-cache", "    <caching><profiles><add extension=\".probe\" policy=\"CacheForTimePeriod\" duration=\"00:00:30\" varyByQueryString=\"*\" kernelCachePolicy=\"DontCache\" /></profiles></caching>\n" +
            Rules(Tag("A").Replace("</rule>", "<conditions><add input=\"{HTTP_X_ON}\" pattern=\"1\" /></conditions></rule>")),
            ("with, without, with", (t, f) => new[] { t.Get(f + "/x.probe?do=cache", "X-On: 1"), t.Get(f + "/x.probe?do=cache"), t.Get(f + "/x.probe?do=cache", "X-On: 1") })),
        new("output-cache-before", "    <caching><profiles><add extension=\".probe\" policy=\"CacheForTimePeriod\" duration=\"00:00:30\" varyByQueryString=\"*\" kernelCachePolicy=\"DontCache\" /></profiles></caching>\n" +
            Rules(Tag("A").Replace("</rule>", "<conditions><add input=\"{HTTP_X_ON}\" pattern=\"1\" /></conditions></rule>"), " rewriteBeforeCache=\"true\""),
            ("with, without, with", (t, f) => new[] { t.Get(f + "/x.probe?do=cache", "X-On: 1"), t.Get(f + "/x.probe?do=cache"), t.Get(f + "/x.probe?do=cache", "X-On: 1") })),
        new("no-dynamic-compression", "    <urlCompression doDynamicCompression=\"false\" doStaticCompression=\"false\" />\n" + Rules(Tag("A")),
            Get("tags page gzip", "x.probe", "Accept-Encoding: gzip"), Twice("gz.htm gzip", "gz.htm", "Accept-Encoding: gzip")),
        // ---- error pages (IIS's, ASP.NET's)
        new("errors", Rules("""        <rule name="r"><match pattern="&lt;/body&gt;" /><action type="Rewrite" value="FOC-END&lt;/body&gt;" /></rule>"""),
            Get("no such file", "nothing.htm"), Get("folder", ""), Get("x.foo", "x.foo"), Get("throwing page", "x.probe?do=throw"), Get("status 500 page", "x.probe?status=500")),
        // ---- inheritance: a folder's rules after its parent's
        new("inherit", Rules(Tag("A", value: "/mid/{R:1}", name: "parent")), TagsFile),
        new("inherit/sub", Rules(Tag("A", pattern: "^/mid/(.*)", name: "child")), TagsFile),
        new("inherit/removed", Rules("""        <remove name="parent" />""" + "\n" + Tag("A", name: "child")), TagsFile),
        new("inherit/cleared", Rules("""        <clear />"""), TagsFile),
        // ---- what IIS refuses (500.52)
        new("invalid-precondition", Rules(Tag("A", rule: " preCondition=\"missing\"")), TagsFile, Text),
        new("invalid-customtags", Rules(Tag("CustomTags")), TagsFile, Text),
        new("invalid-customtags-name", Rules(Tag("CustomTags", more: " customTags=\"missing\"")), TagsFile),
        new("invalid-occurrences", Rules("""        <rule name="r"><match serverVariable="RESPONSE_X_Powered_By" pattern=".*" occurrences="1" /><action type="Rewrite" value="foc" /></rule>"""), TagsFile),
        new("invalid-wildcard-body", Rules("""        <rule name="r" patternSyntax="Wildcard"><match pattern="*/old/*" /><action type="Rewrite" value="/new/{R:2}" /></rule>"""), TagsFile),
    };
}
