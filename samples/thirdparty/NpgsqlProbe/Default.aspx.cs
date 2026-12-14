using System;
using System.Configuration;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core.Common;
using System.Linq;
using System.Web.UI;
using Npgsql;
using NpgsqlTypes;
using ThirdPartyProbe;

namespace NpgsqlProbe
{
    // Npgsql (PostgreSQL; 4.1, the last line with a .NET Framework 4.6.1 build) the usual way: registered in web.config
    // (DbProviderFactories), a connection opened from a connection string of web.config, Entity Framework 6 over it
    // (EntityFramework6.Npgsql). There is no PostgreSQL server here: the connection is to a port nobody listens on, and
    // what the page shows is how far the provider gets.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            var connectionString = ConfigurationManager.ConnectionStrings["Postgres"].ConnectionString;
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(NpgsqlConnection)));
            report.Step("DbProviderFactories.GetFactory (web.config)", () => DbProviderFactories.GetFactory("Npgsql").GetType().FullName);
            report.Step("Connection string builder, command and parameters", () =>
            {
                var builder = new NpgsqlConnectionStringBuilder(connectionString);
                using (var command = new NpgsqlCommand("select name from products where id = @id"))
                {
                    command.Parameters.AddWithValue("id", NpgsqlDbType.Integer, 1);
                    command.Parameters.Add("name", NpgsqlDbType.Varchar, 50);
                    return builder.Host + ":" + builder.Port + ", " + command.Parameters.Count + " parameters, " + command.Parameters[1].NpgsqlDbType;
                }
            });
            report.Step("Connection.Open (no server: a connection failure is expected)", () =>
            {
                using (var connection = new NpgsqlConnection(connectionString))
                {
                    connection.Open();
                    return connection.ServerVersion;
                }
            });
            report.Step("Entity Framework 6 provider services", () =>
                DbConfiguration.DependencyResolver.GetService(typeof(DbProviderServices), "Npgsql").GetType().FullName);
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

    public class ProbeContext : DbContext
    {
        public ProbeContext() : base("name=Postgres") { }
        public DbSet<Product> Products { get; set; }
    }
}
