using System.Net;
using System.Text.RegularExpressions;

namespace FrameworkOnCore.Runtime.Tests.Security;

/// <summary>
/// What an error page says, for a failure's message only (never compared: the comparisons keep their own summaries). A test
/// that compares the port's answers with IIS's shows it next to a difference, so that the port's error (which exception,
/// which configuration error) is known without running the case again.
/// </summary>
static class ErrorPage
{
    const int MaxLength = 600;

    static readonly Regex Title = new(@"<title>\s*(.*?)\s*</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    // ASP.NET's error page (the "yellow screen"): its message after the title (not its "Description:", which comes first
    // and says only what kind of error it is), in English or in Japanese (the server's culture).
    static readonly Regex AspNetDetails = new(@"(Exception Details|Parser Error Message|Compiler Error Message|例外の詳細|パーサー エラー メッセージ|コンパイラ エラー メッセージ)\s*[:：]\s*</b>\s*(.*?)<br", RegexOptions.Singleline);
    // IIS's detailed error page: its heading, the line under it, the rows of "Detailed Error Information" and the causes.
    static readonly Regex IisHeading = new(@"<h3>\s*(HTTP (?:Error|エラー) [^<]*?)\s*</h3>(?:\s*<h4>\s*(.*?)\s*</h4>)?", RegexOptions.Singleline);
    static readonly Regex IisRow = new(@"<th>\s*(Module|Notification|Handler|Error Code|Config Error|Config File|モジュール|通知|ハンドラー|エラー コード|構成エラー|構成ファイル)\s*</th>\s*<td>(.*?)</td>", RegexOptions.Singleline);
    static readonly Regex IisCauses = new(@"<h4>\s*(?:Most likely causes:|考えられる原因:)\s*</h4>\s*<ul>(.*?)</ul>", RegexOptions.Singleline);
    static readonly Regex ListItem = new(@"<li>(.*?)(?=<li>|$)", RegexOptions.Singleline);

    /// <summary>
    /// The page's error in one line (at most 600 characters), null when it is not an error page: ASP.NET's (its title, the
    /// exception's details or the parser's or compiler's message) or IIS's detailed error (its heading and
    /// the line under it, its module, notification, handler, error code and configuration error, its most likely causes).
    /// </summary>
    public static string Detail(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        string line;
        var iis = IisHeading.Match(text);
        if (iis.Success)
        {
            var parts = new List<string> { Plain(iis.Groups[1].Value) };
            if (iis.Groups[2].Success && Plain(iis.Groups[2].Value) is { Length: > 0 } heading) parts.Add(heading);
            foreach (Match row in IisRow.Matches(text))
                if (Plain(row.Groups[2].Value) is { Length: > 0 } value) parts.Add(row.Groups[1].Value + ": " + value);
            var causes = IisCauses.Match(text);
            if (causes.Success)
            {
                var items = ListItem.Matches(causes.Groups[1].Value).Select(m => Plain(m.Groups[1].Value)).Where(s => s.Length > 0).ToList();
                if (items.Count > 0) parts.Add("Most likely causes: " + string.Join("; ", items));
            }
            line = string.Join(" | ", parts);
        }
        else
        {
            var details = AspNetDetails.Match(text);
            if (!details.Success && !text.Contains("Exception", StringComparison.Ordinal)) return null;
            var title = Title.Match(text);
            line = (title.Success ? Plain(title.Groups[1].Value) : "") + (details.Success ? " | " + Plain(details.Groups[2].Value) : "");
        }
        line = line.Trim(' ', '|');
        if (line.Length == 0) return null;
        return line.Length > MaxLength ? line[..MaxLength] + "..." : line;
    }

    /// <summary>The detail as a line of a failure's message ("\n" + the prefix + the detail), or nothing.</summary>
    public static string Line(string text, string prefix = "    port's error: ") =>
        Detail(text) is { } detail ? "\n" + prefix + detail : "";

    // Markup out, entities decoded, white space made one.
    static string Plain(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")), @"\s+", " ").Trim();
}
