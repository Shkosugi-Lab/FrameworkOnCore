using System;
using System.Drawing;
using System.IO;
using System.Web.UI;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using ThirdPartyProbe;

namespace EpplusProbe
{
    // EPPlus 4.5 (the last LGPL version) the usual way: a workbook made in memory (values, a formula, a style with a
    // color, a column auto-fitted, which measures the text with System.Drawing), saved, read back; Export.aspx sends it
    // as a download.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        public static byte[] Workbook()
        {
            using (var package = new ExcelPackage())
            {
                var sheet = package.Workbook.Worksheets.Add("Products");
                sheet.Cells["A1"].Value = "Name";
                sheet.Cells["B1"].Value = "Price";
                sheet.Cells["A2"].Value = "Helmet";
                sheet.Cells["B2"].Value = 1234.5m;
                sheet.Cells["A3"].Value = "Road bike";
                sheet.Cells["B3"].Value = 98000m;
                sheet.Cells["B4"].Formula = "SUM(B2:B3)";
                sheet.Cells["A1:B1"].Style.Font.Bold = true;
                sheet.Cells["A1:B1"].Style.Fill.PatternType = ExcelFillStyle.Solid;
                sheet.Cells["A1:B1"].Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                sheet.Cells["B2:B4"].Style.Numberformat.Format = "#,##0.00";
                sheet.Column(1).AutoFit();
                return package.GetAsByteArray();
            }
        }

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(ExcelPackage)));
            byte[] bytes = null;
            report.Step("Workbook made and saved", () => { bytes = Workbook(); return bytes.Length > 1000 ? "an .xlsx (zip: " + (bytes[0] == 'P' && bytes[1] == 'K') + ")" : bytes.Length + " bytes"; });
            report.Step("Read back: values, formula, its calculated value, the format, the auto-fitted width", () =>
            {
                using (var package = new ExcelPackage(new MemoryStream(bytes)))
                {
                    var sheet = package.Workbook.Worksheets["Products"];
                    sheet.Calculate();
                    return sheet.Cells["A3"].Text + ", " + sheet.Cells["B4"].Formula + " = " + sheet.Cells["B4"].Value + " (" + sheet.Cells["B4"].Text + "), bold=" + sheet.Cells["A1"].Style.Font.Bold +
                        ", width>10=" + (sheet.Column(1).Width > 10);
                }
            });
            litReport.Text = report.ToString();
        }
    }
}
