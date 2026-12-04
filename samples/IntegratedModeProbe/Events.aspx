<%@ Page Language="C#" AutoEventWireup="true" %>
<!DOCTYPE html>
<html>
<head>
    <title>Integrated mode probe: events</title>
</head>
<body>
<script runat="server">
    // The previous request's events, as the modules saw them (the whole of a request: LogRequest and EndRequest come after the page).
    protected void Page_Load(object sender, EventArgs e)
    {
        Log.Text = Server.HtmlEncode(IntegratedModeProbe.Seen.Last());
        StepsLog.Text = Server.HtmlEncode(IntegratedModeProbe.Steps.Last());
    }
</script>
    <pre id="log"><asp:Literal ID="Log" runat="server" /></pre>
    <pre id="steps"><asp:Literal ID="StepsLog" runat="server" /></pre>
</body>
</html>
