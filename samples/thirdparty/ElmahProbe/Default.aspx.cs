using System;
using System.Collections;
using System.Web.UI;
using Elmah;
using ThirdPartyProbe;

namespace ElmahProbe
{
    // ELMAH the usual way: its modules and handler registered in web.config (system.webServer, integrated mode), the
    // errors kept in memory (MemoryErrorLog). The page signals an error as an application does (ErrorSignal), then reads
    // the log back; Throw.aspx ends with an unhandled exception, which ErrorLogModule records; elmah.axd lists them.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ThirdPartyProbe.ProbeReport();
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(ErrorLog)));
            report.Step("ErrorLog.GetDefault", () => ErrorLog.GetDefault(Context).GetType().FullName);
            report.Step("ErrorSignal.Raise (a handled error recorded)", () =>
            {
                ErrorSignal.FromCurrentContext().Raise(new InvalidOperationException("probe: signaled"));
                return "raised";
            });
            report.Step("ErrorLog.GetErrors (the errors recorded so far)", () =>
            {
                var errors = new ArrayList();
                var total = ErrorLog.GetDefault(Context).GetErrors(0, 50, errors);
                var messages = new System.Collections.Generic.List<string>();
                foreach (ErrorLogEntry entry in errors) messages.Add(entry.Error.Type + ": " + entry.Error.Message + " (" + entry.Error.StatusCode + ")");
                return total + " errors: " + string.Join(" | ", messages);
            });
            litReport.Text = report.ToString();
        }
    }
}
