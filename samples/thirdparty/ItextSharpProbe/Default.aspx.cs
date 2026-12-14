using System;
using System.IO;
using System.Web.UI;
using iTextSharp.text;
using iTextSharp.text.pdf;
using iTextSharp.text.pdf.parser;
using ThirdPartyProbe;

namespace ItextSharpProbe
{
    // iTextSharp 5 the usual way: a PDF made in memory (a paragraph, a table, the standard Helvetica font), read back
    // with its text extracted; Export.aspx sends it as a download.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        public static byte[] Pdf()
        {
            using (var stream = new MemoryStream())
            {
                var document = new Document(PageSize.A4);
                var writer = PdfWriter.GetInstance(document, stream);
                document.Open();
                document.Add(new Paragraph("Products", FontFactory.GetFont(FontFactory.HELVETICA_BOLD, 16)));
                var table = new PdfPTable(2);
                table.AddCell("Helmet");
                table.AddCell("1,234.50");
                table.AddCell("Road bike");
                table.AddCell("98,000.00");
                document.Add(table);
                document.Close();
                return stream.ToArray();
            }
        }

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(PdfWriter)));
            byte[] bytes = null;
            report.Step("PDF made", () => { bytes = Pdf(); return System.Text.Encoding.ASCII.GetString(bytes, 0, 8); });
            report.Step("Read back: pages and text", () =>
            {
                var reader = new PdfReader(bytes);
                try { return reader.NumberOfPages + " page(s): " + PdfTextExtractor.GetTextFromPage(reader, 1).Replace("\n", " | "); }
                finally { reader.Close(); }
            });
            litReport.Text = report.ToString();
        }
    }
}
