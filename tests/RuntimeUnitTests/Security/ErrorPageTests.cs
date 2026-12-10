namespace FrameworkOnCore.Runtime.Tests.Security;

/// <summary>ErrorPage.Detail: what the IIS comparisons' failures show of the port's error pages (ASP.NET's, IIS's), and nothing of other pages.</summary>
public sealed class ErrorPageTests
{
    // ASP.NET's error page (as System.Web's ErrorFormatter writes it), shortened.
    const string AspNetException = """
        <!DOCTYPE html>
        <html>
            <head>
                <title>Runtime Error</title>
            </head>
            <body bgcolor="white">
                    <span><H1>Server Error in '/' Application.<hr width=100% size=1 color=silver></H1>
                    <h2> <i>Runtime Error</i> </h2></span>
                    <b> Description: </b>An exception occurred while processing your request.
                    <br><br>
                    <b> Exception Details: </b>System.Configuration.ConfigurationErrorsException: Unrecognized attribute &#39;bogus&#39;. Note that attribute names are case-sensitive.<br><br>
                    <b>Source Error:</b> <br><br>
                    [ConfigurationErrorsException: Unrecognized attribute 'bogus'.]
            </body>
        </html>
        """;

    const string AspNetParser = """
        <html><head><title>Parser Error</title></head><body>
        <b> Description: </b>An error occurred during the parsing of a resource required to service this request.<br><br>
        <b> Parser Error Message: </b>Could not load type &#39;Site.Global&#39;.<br><br>
        </body></html>
        """;

    // IIS 10's detailed error page (500.19), shortened.
    const string IisDetailed = """
        <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.0 Strict//EN" "http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd">
        <html xmlns="http://www.w3.org/1999/xhtml"><head><title>IIS 10.0 Detailed Error - 500.19 - Internal Server Error</title></head><body>
        <div id="content"><div class="content-container">
          <h3>HTTP Error 500.19 - Internal Server Error</h3>
          <h4>The requested page cannot be accessed because the related configuration data for the page is invalid.</h4>
        </div>
        <div class="content-container">
         <fieldset><h4>Detailed Error Information:</h4>
          <div id="details-left">
           <table border="0" cellpadding="0" cellspacing="0">
            <tr class="alt"><th>Module</th><td>&nbsp;&nbsp;&nbsp;IIS Web Core</td></tr>
            <tr><th>Notification</th><td>&nbsp;&nbsp;&nbsp;Unknown</td></tr>
            <tr class="alt"><th>Handler</th><td>&nbsp;&nbsp;&nbsp;Not yet determined</td></tr>
            <tr><th>Error Code</th><td>&nbsp;&nbsp;&nbsp;0x8007000d</td></tr>
            <tr class="alt"><th>Config Error</th><td>&nbsp;&nbsp;&nbsp;Configuration file is not well-formed XML<br></td></tr>
           </table>
          </div>
         </fieldset>
        </div>
        <div class="content-container">
         <fieldset><h4>Most likely causes:</h4>
          <ul> 	<li>IIS was not able to access the web.config file for the Web site or application.</li> 	<li>The configuration data is not well-formed.</li> </ul>
         </fieldset>
        </div>
        </div></body></html>
        """;

    // The port's IIS detailed error page (IisHttpErrors.DetailedPage).
    const string PortDetailed = "<!DOCTYPE html><html><head><title>IIS 10.0 Detailed Error - 404.7 - Not Found</title></head><body>" +
        "<h3>HTTP Error 404.7 - Not Found</h3><table><tr><th>Requested URL</th><td>http://127.0.0.1:5000/a.config</td></tr></table></body></html>";

    [Fact]
    public void Asp_net_s_error_page_says_its_title_and_its_exception()
    {
        Assert.Equal("Runtime Error | System.Configuration.ConfigurationErrorsException: Unrecognized attribute 'bogus'. Note that attribute names are case-sensitive.",
            ErrorPage.Detail(AspNetException));
        Assert.Equal("Parser Error | Could not load type 'Site.Global'.", ErrorPage.Detail(AspNetParser));
        // (a server in Japanese: its labels translated)
        Assert.Equal("実行時エラー | System.InvalidOperationException: x",
            ErrorPage.Detail("<title>実行時エラー</title><b> 説明: </b>y<br><br><b> 例外の詳細: </b>System.InvalidOperationException: x<br><br>"));
    }

    [Fact]
    public void Iis_s_detailed_error_says_its_heading_its_details_and_its_causes()
    {
        Assert.Equal("HTTP Error 500.19 - Internal Server Error | The requested page cannot be accessed because the related configuration data for the page is invalid." +
            " | Module: IIS Web Core | Notification: Unknown | Handler: Not yet determined | Error Code: 0x8007000d | Config Error: Configuration file is not well-formed XML" +
            " | Most likely causes: IIS was not able to access the web.config file for the Web site or application.; The configuration data is not well-formed.",
            ErrorPage.Detail(IisDetailed));
        Assert.Equal("HTTP Error 404.7 - Not Found", ErrorPage.Detail(PortDetailed));
    }

    [Fact]
    public void Other_pages_say_nothing()
    {
        Assert.Null(ErrorPage.Detail("<html><head><title>Home</title></head><body>SECRET-1</body></html>"));
        Assert.Null(ErrorPage.Detail(""));
        Assert.Null(ErrorPage.Detail(null));
        Assert.Equal("", ErrorPage.Line("plain text"));
        Assert.Equal("\n  port's error: Parser Error | Could not load type 'Site.Global'.", ErrorPage.Line(AspNetParser, "  port's error: "));
    }

    [Fact]
    public void A_long_detail_is_cut()
    {
        var detail = ErrorPage.Detail("<title>Runtime Error</title><b> Exception Details: </b>" + new string('x', 2000) + "<br>");
        Assert.Equal(603, detail.Length);
        Assert.EndsWith("...", detail);
    }
}
