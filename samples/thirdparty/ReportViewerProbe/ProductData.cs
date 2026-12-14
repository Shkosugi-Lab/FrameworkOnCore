using System.Data;

namespace ReportViewerProbe
{
    // The report's data: a DataTable made in code (no database), as a typed DataSet's table would be.
    public static class ProductData
    {
        public static DataTable Table()
        {
            var table = new DataTable("Products");
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Price", typeof(decimal));
            table.Rows.Add("Road bike", 1250.5m);
            table.Rows.Add("Helmet", 49.99m);
            table.Rows.Add("Gloves", 19.0m);
            return table;
        }
    }
}
