using System;
using System.Configuration;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core.Common;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Web.UI;
using ThirdPartyProbe;

namespace SqliteProbe
{
    // System.Data.SQLite the usual way: registered in web.config (DbProviderFactories), a database file in App_Data
    // (|DataDirectory|), Entity Framework 6 over it (System.Data.SQLite.EF6). SQLite needs no server: the page makes the
    // database, writes and reads it, with ADO.NET and with Entity Framework.
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            var connectionString = ConfigurationManager.ConnectionStrings["Sqlite"].ConnectionString;
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(SQLiteConnection)));
            report.Step("DbProviderFactories.GetFactory (web.config)", () => DbProviderFactories.GetFactory("System.Data.SQLite").GetType().FullName);
            report.Step("Database made, written and read (ADO.NET)", () =>
            {
                Directory.CreateDirectory(Server.MapPath("~/App_Data"));
                File.Delete(Server.MapPath("~/App_Data/probe.db"));
                using (var connection = new SQLiteConnection(connectionString))
                {
                    connection.Open();
                    using (var command = new SQLiteCommand("create table Products (Id integer primary key, Name text not null)", connection)) command.ExecuteNonQuery();
                    using (var command = new SQLiteCommand("insert into Products (Name) values (@name)", connection))
                    {
                        command.Parameters.AddWithValue("@name", "Road bike");
                        command.ExecuteNonQuery();
                        command.Parameters["@name"].Value = "Helmet";
                        command.ExecuteNonQuery();
                    }
                    using (var command = new SQLiteCommand("select count(*) from Products", connection))
                        return command.ExecuteScalar() + " rows, SQLite " + connection.ServerVersion;
                }
            });
            report.Step("Entity Framework 6 provider services", () =>
                DbConfiguration.DependencyResolver.GetService(typeof(DbProviderServices), "System.Data.SQLite").GetType().FullName);
            report.Step("Entity Framework 6 query", () =>
            {
                Database.SetInitializer<ProbeContext>(null);
                using (var context = new ProbeContext())
                    return string.Join(", ", context.Products.Where(p => p.Name.StartsWith("H") || p.Id == 1).OrderBy(p => p.Name).Select(p => p.Name).ToList());
            });
            report.Step("Entity Framework 6 insert", () =>
            {
                using (var context = new ProbeContext())
                {
                    context.Products.Add(new Product { Name = "Gloves" });
                    context.SaveChanges();
                    return context.Products.Count() + " rows";
                }
            });
            litReport.Text = report.ToString();
        }
    }

    public class Product
    {
        public long Id { get; set; }
        public string Name { get; set; }
    }

    public class ProbeContext : DbContext
    {
        public ProbeContext() : base("name=Sqlite") { }
        public DbSet<Product> Products { get; set; }

        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Product>().ToTable("Products");
        }
    }
}
