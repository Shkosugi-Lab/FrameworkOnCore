using System;
using System.Text;
using System.Web.UI;
using Microsoft.Reporting.WebForms;

namespace ReportViewerProbe
{
    // The other usual way: no control on the page, a LocalReport rendered in code to a file (PDF, Excel, Word) that the
    // application sends or stores. Each format's result is shown (its size and first bytes, or the exception).
    public partial class Export : Page
    {
        protected System.Web.UI.WebControls.Label lblResult;

        protected void Page_Load(object sender, EventArgs e)
        {
            var text = new StringBuilder();
            foreach (var format in new[] { "PDF", "EXCELOPENXML", "WORDOPENXML", "IMAGE" })
            {
                try
                {
                    var report = new LocalReport { ReportPath = Server.MapPath("~/Products.rdlc") };
                    report.DataSources.Add(new ReportDataSource("Products", ProductData.Table()));
                    string mimeType, encoding, extension;
                    string[] streams;
                    Warning[] warnings;
                    var bytes = report.Render(format, null, out mimeType, out encoding, out extension, out streams, out warnings);
                    text.Append(format + ": " + bytes.Length + " bytes, " + mimeType + ", starts " +
                                Encoding.ASCII.GetString(bytes, 0, 4).Replace("\u0000", ".") + "<br />");
                }
                catch (Exception ex)
                {
                    var inner = ex;
                    while (inner.InnerException != null) inner = inner.InnerException;
                    text.Append(format + ": " + ex.GetType().Name + ": " + Server.HtmlEncode(ex.Message) +
                                " / " + inner.GetType().FullName + ": " + Server.HtmlEncode(inner.Message) + "<br />");
                }
            }
            lblResult.Text = text.ToString();
        }
    }
}
