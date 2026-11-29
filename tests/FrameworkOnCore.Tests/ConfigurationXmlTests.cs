using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Tests;

/// <summary>
/// A web.config of .NET 2.0's time (&lt;configuration xmlns=".../NetConfiguration/v2.0"&gt;): its sections are found by name,
/// as ASP.NET finds them (the converter's WCF readers and Studio's connection strings found none).
/// </summary>
public sealed class ConfigurationXmlTests : IDisposable
{
    readonly string file = Path.Combine(Directory.CreateTempSubdirectory("foc-configxml").FullName, "web.config");

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { }
    }

    [Fact]
    public void A_web_config_with_the_configuration_namespace_is_read_by_names()
    {
        File.WriteAllText(file, """
            <?xml version="1.0"?>
            <configuration xmlns="http://schemas.microsoft.com/.NetConfiguration/v2.0">
              <connectionStrings><add name="Main" connectionString="Data Source=x" /></connectionStrings>
              <system.serviceModel><services><service name="Web.Service"><endpoint binding="basicHttpBinding" contract="Web.IService" /></service></services></system.serviceModel>
            </configuration>
            """);
        var root = ConfigurationXml.Load(file).Root!;
        Assert.Equal("Main", (string?)root.Element("connectionStrings")?.Element("add")?.Attribute("name"));
        Assert.Equal("Web.Service", (string?)root.Element("system.serviceModel")?.Element("services")?.Element("service")?.Attribute("name"));
        Assert.Null(root.Attribute("xmlns"));
    }

    [Fact]
    public void A_web_config_without_a_namespace_is_as_it_was()
    {
        File.WriteAllText(file, """<configuration><appSettings><add key="a" value="b" /></appSettings></configuration>""");
        Assert.Equal("b", (string?)ConfigurationXml.Load(file).Root!.Element("appSettings")?.Element("add")?.Attribute("value"));
    }
}
