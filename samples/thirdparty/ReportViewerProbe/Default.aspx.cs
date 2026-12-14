using System;
using System.Web.UI;
using Microsoft.Reporting.WebForms;

namespace ReportViewerProbe
{
    // Microsoft's ReportViewer control (Web Forms) the usual way: on a page, in local processing mode, with a report
    // definition of the site (.rdlc) and a DataTable as its data source.
    public partial class Default : Page
    {
        protected ReportViewer viewer;
        protected System.Web.UI.WebControls.Label lblState;

        protected void Page_Load(object sender, EventArgs e)
        {
            if (IsPostBack) return;
            viewer.LocalReport.DataSources.Clear();
            viewer.LocalReport.DataSources.Add(new ReportDataSource("Products", ProductData.Table()));
            viewer.LocalReport.Refresh();
            lblState.Text = "Report: " + viewer.LocalReport.ReportPath + "; data sources: " + viewer.LocalReport.DataSources.Count +
                            "; mode: " + viewer.ProcessingMode;
        }
    }
}
