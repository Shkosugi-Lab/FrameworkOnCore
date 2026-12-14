using System;
using System.Configuration;
using System.Data;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core.Common;
using System.Linq;
using System.Web.UI;
using Oracle.ManagedDataAccess.Client;
using ThirdPartyProbe;

namespace OracleProbe
{
    // Oracle's managed driver (Oracle.ManagedDataAccess, ODP.NET) the usual way: registered in web.config
    // (DbProviderFactories, the oracle.manageddataaccess.client section with a data source's alias), a connection opened
    // from a connection string of web.config, Entity Framework 6 over it. There is no Oracle server here: the connection
    // is to a port nobody listens on, and what the page shows is how far the provider gets (it loads, reads its
    // configuration, and fails to connect).
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            var connectionString = ConfigurationManager.ConnectionStrings["Oracle"].ConnectionString;
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(OracleConnection)));
            report.Step("DbProviderFactories.GetFactory (web.config)", () => DbProviderFactories.GetFactory("Oracle.ManagedDataAccess.Client").GetType().FullName);
            report.Step("Command and parameters", () =>
            {
                using (var command = new OracleCommand("select name from products where id = :id"))
                {
                    command.BindByName = true;
                    command.Parameters.Add(new OracleParameter("id", OracleDbType.Int32) { Value = 1 });
                    command.Parameters.Add("name", OracleDbType.Varchar2, 50).Direction = ParameterDirection.Output;
                    return command.Parameters.Count + " parameters, " + command.Parameters[0].OracleDbType;
                }
            });
            report.Step("Connection.Open (no server: a connection failure is expected)", () =>
            {
                using (var connection = new OracleConnection(connectionString))
                {
                    connection.Open();
                    return connection.ServerVersion;
                }
            });
            report.Step("Entity Framework 6 provider services", () =>
                DbConfiguration.DependencyResolver.GetService(typeof(DbProviderServices), "Oracle.ManagedDataAccess.Client").GetType().FullName);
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
        public ProbeContext() : base("name=Oracle") { }
        public DbSet<Product> Products { get; set; }

        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema("PROBE");
        }
    }
}
