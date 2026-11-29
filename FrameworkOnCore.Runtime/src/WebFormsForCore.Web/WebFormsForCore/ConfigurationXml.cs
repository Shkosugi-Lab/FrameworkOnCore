#if NETCOREAPP

using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace WebFormsForCore
{
	/// <summary>
	/// A configuration file (web.config, the original server's profile, a configSource file) as IIS and ASP.NET read it: its
	/// elements by their names whatever namespace the file gives them. A web.config of .NET 2.0's time has
	/// &lt;configuration xmlns="http://schemas.microsoft.com/.NetConfiguration/v2.0"&gt; (Visual Studio 2005 wrote it), and
	/// IIS, ASP.NET's configuration (BaseConfigurationRecord: KEYWORD_CONFIGURATION_NAMESPACE) and WCF read it as any. The
	/// host's readers looked their sections up by name without a namespace: in such a file the modules, the handlers, the
	/// static content's settings, logging and the WCF services were not seen, without a word. Every reader loads through here.
	/// </summary>
	public static class ConfigurationXml
	{
		/// <summary>The file, its elements' namespaces taken off (and the declarations of them).</summary>
		public static XDocument Load(string file) => WithoutNamespaces(XDocument.Load(file));

		/// <summary>The file's root element, as <see cref="Load"/> has it.</summary>
		public static XElement LoadRoot(string file) => Load(file).Root;

		/// <summary>A document's elements by their local names (the same document, changed).</summary>
		public static XDocument WithoutNamespaces(XDocument document)
		{
			foreach (var element in document.Descendants())
			{
				if (element.Name.Namespace != XNamespace.None) element.Name = element.Name.LocalName;
				foreach (var declaration in element.Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName == "xmlns").ToList()) declaration.Remove();
			}
			return document;
		}
	}
}

#endif
