using System;
using System.Configuration;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core.Common;
using System.Linq;
using System.Web.UI;
using MySql.Data.MySqlClient;
using ThirdPartyProbe;

namespace MySqlProbe
{
    // MySQL Connector/NET (MySql.Data 6.9, the last line built for .NET Framework alone) the usual way: registered in
    // web.config (DbProviderFactories), a connection opened from a connection string of web.config, Entity Framework 6
    // over it (MySql.Data.Entity). There is no MySQL server here: the connection is to a port nobody listens on, and
    // what the page shows is how far the provider gets.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            var connectionString = ConfigurationManager.ConnectionStrings["MySql"].ConnectionString;
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(MySqlConnection)));
            report.Step("DbProviderFactories.GetFactory (web.config)", () => DbProviderFactories.GetFactory("MySql.Data.MySqlClient").GetType().FullName);
            report.Step("Connection string builder, command and parameters", () =>
            {
                var builder = new MySqlConnectionStringBuilder(connectionString);
                using (var command = new MySqlCommand("select name from products where id = @id"))
                {
                    command.Parameters.AddWithValue("@id", 1);
                    command.Parameters.Add("@name", MySqlDbType.VarChar, 50);
                    return builder.Server + ":" + builder.Port + ", " + command.Parameters.Count + " parameters, " + command.Parameters[1].MySqlDbType;
                }
            });
            report.Step("Connection.Open (no server: a connection failure is expected)", () =>
            {
                using (var connection = new MySqlConnection(connectionString))
                {
                    connection.Open();
                    return connection.ServerVersion;
                }
            });
            report.Step("Entity Framework 6 provider services", () =>
                DbConfiguration.DependencyResolver.GetService(typeof(DbProviderServices), "MySql.Data.MySqlClient").GetType().FullName);
            report.Step("Entity Framework 6 query (no server: a connection failure is expected)", () =>
            {
                Database.SetInitializer<ProbeContext>(null);
                using (var context = new ProbeContext()) return context.Products.Count();
            });
            litReport.Text = report.ToString();
        }
    }

    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    [DbConfigurationType(typeof(MySql.Data.Entity.MySqlEFConfiguration))]
    public class ProbeContext : DbContext
    {
        public ProbeContext() : base("name=MySql") { }
        public DbSet<Product> Products { get; set; }
    }
}
