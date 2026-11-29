using System.Xml.Linq;

namespace FrameworkOnCore.Analysis;

/// <summary>
/// An application's configuration file (web.config) as IIS and ASP.NET read it: its elements by their names whatever
/// namespace the file gives them. A web.config of .NET 2.0's time has &lt;configuration
/// xmlns="http://schemas.microsoft.com/.NetConfiguration/v2.0"&gt; (Visual Studio 2005 wrote it), which ASP.NET reads as any;
/// the converter's and Studio's readers looked their sections up by name without a namespace, and saw none in it (its WCF
/// services, its connection strings). The runtime's readers do the same (WebFormsForCore.ConfigurationXml).
/// </summary>
public static class ConfigurationXml
{
    /// <summary>The file, its elements' namespaces taken off (and the declarations of them).</summary>
    public static XDocument Load(string file)
    {
        var document = XDocument.Load(file);
        foreach (var element in document.Descendants())
        {
            if (element.Name.Namespace != XNamespace.None) element.Name = element.Name.LocalName;
            foreach (var declaration in element.Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName == "xmlns").ToList()) declaration.Remove();
        }
        return document;
    }
}
