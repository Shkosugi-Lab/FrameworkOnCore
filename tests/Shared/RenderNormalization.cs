using System.Text.RegularExpressions;

namespace FrameworkOnCore.Parity
{
    /// <summary>
    /// A rendered page as the parity comparisons compare it (WebControlsParity's rendering layer, RuntimeUnitTests' control
    /// sweep): what differs by machine and build, not by implementation, masked. Line breaks as \n; the encoded state fields'
    /// values (encrypted and signed with the machine's key; what they hold is compared from the page's own description of
    /// it), the generator (a hash of the page's path and class) and the cross-page postback's previous page (PostBackUrl:
    /// the page's path, encrypted with the machine key); the resource handler's URLs (d: the assembly and resource,
    /// encrypted with the machine key; t: the assembly's build time); a callback GridView's sort expression (serialized
    /// under the machine key). The site's folder in a message is the caller's (siteFolder: where it was recorded, where the
    /// port runs it).
    /// </summary>
    public static class RenderNormalization
    {
        static readonly Regex HiddenState = new Regex(@"(name=""(__VIEWSTATE|__VIEWSTATEGENERATOR|__EVENTVALIDATION|__PREVIOUSPAGE)""[^>]*?value="")[^""]*""");
        // A GridView paging and sorting by callbacks: its sort expression serialized under the machine key (StateFormatter), in
        // its script and in each callback's argument ("page|direction|sort expression|").
        static readonly Regex GridSortExpression = new Regex(@"(__gv\w+\.sortExpression = "")[^""]*""");
        static readonly Regex GridCallbackArgument = new Regex(@"(\d+\|\d+\|)[A-Za-z0-9+/=_-]{16,}\|");
        // In an attribute ("...") or in a script's string ('...': a tree view's images).
        static readonly Regex ResourceUrl = new Regex(@"(WebResource|ScriptResource)\.axd\?d=[^&""']*(&amp;|&)t=[^""&']*");

        public static string Normalize(string html, Regex siteFolder)
        {
            html = html.Replace("\r\n", "\n");
            html = HiddenState.Replace(html, m => m.Groups[1].Value + "{" + m.Groups[2].Value.TrimStart('_').ToLowerInvariant() + "}\"");
            html = GridSortExpression.Replace(html, "${1}{encrypted}\"");
            html = GridCallbackArgument.Replace(html, "${1}{encrypted}|");
            if (siteFolder != null) html = siteFolder.Replace(html, "{site}");
            return ResourceUrl.Replace(html, m => m.Groups[1].Value + ".axd?d={d}" + m.Groups[2].Value + "t={t}");
        }
    }
}
