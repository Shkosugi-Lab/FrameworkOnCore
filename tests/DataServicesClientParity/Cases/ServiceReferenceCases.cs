using System;
using System.Data.Services.Client;
using System.Linq;
using FrameworkOnCore.Parity;
using static FrameworkOnCore.DataServicesClientParity.Harness;

namespace FrameworkOnCore.DataServicesClientParity.Cases
{
    /// <summary>A generated service reference (Generated/ParityProxy.cs: DataSvcUtil's code, Visual Studio's shape), used as an
    /// application uses it: its context's sets, the resolvers between its namespace and the service's, its entities'
    /// factory methods and AddTo methods.</summary>
    static class ServiceReferenceCases
    {
        [Case]
        static void GeneratedContext(Probe p)
        {
            var context = new ParityProxy.ParityData(Root);
            p.Is("products", context.Products.Where(x => x.ID < 3).ToList().Select(x => x.ID + " " + x.Name + " " + x.Origin?.City).ToList());
            p.Is("expanded", context.Products.Expand("Category").Where(x => x.ID == 3).ToList().Select(x => x.Category?.Name).ToList());
            p.Is("categories", context.Categories.ToList().Select(x => x.ID + " " + x.Name).ToList());
            var product = ParityProxy.Product.CreateProduct(90, 1.25m, new DateTime(2019, 9, 9, 0, 0, 0, DateTimeKind.Utc), false, new Guid("99999999-8888-7777-6666-555555555555"), 1);
            product.Name = "Referenced";
            product.Origin = new ParityProxy.Address { City = "Turku", Country = "Finland" };
            context.AddToProducts(product);
            Saved(p, "insert", context.SaveChanges());
            product.Name = "Referenced and changed";
            context.UpdateObject(product);
            Saved(p, "update", context.SaveChanges(SaveChangesOptions.Batch));
            var category = context.Categories.Where(c => c.ID == 2).Single();
            context.SetLink(product, "Category", category);
            Saved(p, "link", context.SaveChanges());
            p.Is("server", new ParityProxy.ParityData(Root).Products.Expand("Category").Where(x => x.ID == 90).ToList().Select(x => x.Name + " " + x.Category?.Name).ToList());
            p.Is("tracked", context.Entities.Select(e => e.Entity.GetType().FullName + " " + e.State + " " + e.ServerTypeName).OrderBy(s => s, StringComparer.Ordinal).ToList());
        }
    }
}
