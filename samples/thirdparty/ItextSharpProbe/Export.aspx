<%@ Page Language="C#" %>
<script runat="server">
protected void Page_Load(object sender, EventArgs e)
{
    var bytes = ItextSharpProbe.Default.Pdf();
    Response.Clear();
    Response.ContentType = "application/pdf";
    Response.AddHeader("Content-Disposition", "attachment; filename=products.pdf");
    Response.BinaryWrite(bytes);
    Response.End();
}
</script>
