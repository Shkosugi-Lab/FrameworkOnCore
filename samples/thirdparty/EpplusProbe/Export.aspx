<%@ Page Language="C#" %>
<script runat="server">
protected void Page_Load(object sender, EventArgs e)
{
    var bytes = EpplusProbe.Default.Workbook();
    Response.Clear();
    Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    Response.AddHeader("Content-Disposition", "attachment; filename=products.xlsx");
    Response.BinaryWrite(bytes);
    Response.End();
}
</script>
