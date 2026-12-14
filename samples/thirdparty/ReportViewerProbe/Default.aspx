<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Default.aspx.cs" Inherits="ReportViewerProbe.Default" %>
<%@ Register Assembly="Microsoft.ReportViewer.WebForms, Version=15.0.0.0, Culture=neutral, PublicKeyToken=89845dcd8080cc91" Namespace="Microsoft.Reporting.WebForms" TagPrefix="rsweb" %>
<!DOCTYPE html>
<html>
<head runat="server">
  <title>ReportViewer probe</title>
</head>
<body>
  <form id="form1" runat="server">
    <asp:ScriptManager ID="sm1" runat="server" />
    <h1>ReportViewer probe</h1>
    <%-- The control in local processing mode: the report (.rdlc) is processed in the application, its data a DataTable. --%>
    <rsweb:ReportViewer ID="viewer" runat="server" Width="100%" Height="500px" ProcessingMode="Local">
      <LocalReport ReportPath="Products.rdlc" />
    </rsweb:ReportViewer>
    <p><asp:Label ID="lblState" runat="server" /></p>
  </form>
</body>
</html>
