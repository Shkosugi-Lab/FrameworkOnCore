<%@ Page Language="C#" AutoEventWireup="true" %>
<%@ Import Namespace="System.Collections.Generic" %>
<%@ Import Namespace="System.Threading.Tasks" %>
<!DOCTYPE html>
<html>
<head>
    <title>Integrated mode probe</title>
</head>
<body>
<script runat="server">
    // Each check: what it gave, or the exception's type (the message is the runtime's wording: not compared).
    readonly List<string> lines = new List<string>();

    void Check(string name, Func<object> check)
    {
        string result;
        try { result = Convert.ToString(check(), System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception e) { result = "! " + e.GetType().FullName; }
        lines.Add(name + " = " + result);
    }

    protected void Page_Load(object sender, EventArgs e)
    {
        Check("UsingIntegratedPipeline", () => HttpRuntime.UsingIntegratedPipeline);
        Check("CurrentNotification", () => Context.CurrentNotification);
        Check("IsPostNotification", () => Context.IsPostNotification);
        Check("Response.Headers readable", () => Response.Headers["X-Probe-Missing"] == null);
        Check("Response.Headers.Add", () => { Response.Headers.Add("X-Probe-Added", "added"); return Response.Headers["X-Probe-Added"]; });
        Check("Response.Headers.Set", () => { Response.Headers.Set("X-Probe-Added", "set"); return Response.Headers["X-Probe-Added"]; });
        Check("Response.Headers.Remove", () => { Response.Headers.Remove("X-Probe-Added"); return Response.Headers["X-Probe-Added"] ?? "(none)"; });
        Check("Request.Headers.Add", () => { Request.Headers.Add("X-Probe-In", "in"); return Request.Headers["X-Probe-In"]; });
        Check("Request.Headers.Set", () => { Request.Headers.Set("X-Probe-In", "set"); return Request.Headers["X-Probe-In"]; });
        Check("Request.ServerVariables set", () => { Request.ServerVariables["X_PROBE_VAR"] = "var"; return Request.ServerVariables["X_PROBE_VAR"]; });
        Check("Response.SubStatusCode", () => { Response.SubStatusCode = 7; var sub = Response.SubStatusCode; Response.SubStatusCode = 0; return sub; });
        Check("Request.InsertEntityBody", () => { Request.InsertEntityBody(); return "done"; });
        Check("Response.HeadersWritten", () => Response.HeadersWritten);
        Check("classic-only module ran", () => Context.Items["classic-only"] ?? "no");
        Check("OnExecuteRequestStep registered", () => IntegratedModeProbe.Steps.Registered);
        Check("IsWebSocketRequest", () => Context.IsWebSocketRequest);
        Check("AcceptWebSocketRequest", () => { Context.AcceptWebSocketRequest(c => Task.FromResult(0)); return "accepted"; });
        Check("IsWebSocketRequestUpgrading", () => Context.IsWebSocketRequestUpgrading);
        Log.Text = Server.HtmlEncode(string.Join("\n", lines));
    }
</script>
    <pre id="log"><asp:Literal ID="Log" runat="server" /></pre>
</body>
</html>
