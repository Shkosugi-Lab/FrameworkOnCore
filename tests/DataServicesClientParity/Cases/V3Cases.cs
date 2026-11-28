#if !V4
using System;
using System.Collections.Generic;
using System.Data.Services.Client;
using System.Data.Services.Common;
using System.Linq;
using System.Xml;
using FrameworkOnCore.Parity;
using Microsoft.Data.Edm;
using Microsoft.Data.Edm.Csdl;
using Parity;
using static FrameworkOnCore.DataServicesClientParity.Harness;

namespace FrameworkOnCore.DataServicesClientParity.Cases
{
    /// <summary>The 5.x client's own (not 4.0's): OData V3 (MaxProtocolVersion V3, a collection property, any/all), JSON
    /// (UseJson with the service's model, as Microsoft.WindowsAzure.Storage's table client reads and writes), the
    /// request and response pipeline (SendingRequest2, BuildingRequest, ReceivingResponse, Configurations), the response
    /// preference (Prefer).</summary>
    static class V3Cases
    {
        static DataServiceContext V3() => new DataServiceContext(Root, DataServiceProtocolVersion.V3);

        static IEdmModel Model(DataServiceContext context)
        {
            using (var reader = XmlReader.Create(context.GetMetadataUri().ToString()))
                return EdmxReader.Parse(reader);
        }

        [Case]
        static void Version3(Probe p)
        {
            var context = V3();
            p.Is("max version", context.MaxProtocolVersion);
            p.Is("gadgets", context.CreateQuery<Gadget>("Gadgets").ToList().Select(x => x.ToString()).ToList());
            var any = context.CreateQuery<Category>("Categories").Where(c => c.Products.Any(x => x.Price > 5));
            p.Is("any uri", Relative(any.ToString()));
            p.Try("any", () => any.ToList().Select(c => c.ID).ToList());
            var all = context.CreateQuery<Category>("Categories").Where(c => c.Products.All(x => x.Price > 3));
            p.Try("all", () => all.ToList().Select(c => c.ID).ToList());
            var gadget = new Gadget { ID = 2, Name = "Gizmo", Tags = { "x", "y", "z" } };
            context.AddObject("Gadgets", gadget);
            Saved(p, "insert", context.SaveChanges());
            p.Is("server", V3().CreateQuery<Gadget>("Gadgets").ToList().Select(x => x.ToString()).ToList());
            p.Try("v2 reading v3", () => Context().CreateQuery<Gadget>("Gadgets").ToList().Count);
            p.Is("metadata uri", Relative(context.GetMetadataUri()));
        }

        [Case]
        static void Json(Probe p)
        {
            var context = V3();
            var model = Model(context);
            context.Format.UseJson(model);
            p.Is("format", context.Format.ODataFormat);
            p.Is("products", context.CreateQuery<Product>("Products").Where(x => x.ID < 3).ToList().Select(x => x.ToString()).ToList());
            p.Is("expanded", context.CreateQuery<Product>("Products").Expand("Category").Where(x => x.ID == 3).ToList().Select(x => x.Category?.Name).ToList());
            var product = new Product { ID = 80, Name = "Json", Price = 1.5m, Released = new DateTime(2015, 5, 5, 5, 5, 5, DateTimeKind.Utc), Version = 1, Origin = new Address { City = "Oslo", Country = "Norway" } };
            context.AddObject("Products", product);
            Saved(p, "insert", context.SaveChanges());
            product.Name = "Json merged";
            context.UpdateObject(product);
            Saved(p, "merge", context.SaveChanges());
            context.UpdateObject(product);
            Saved(p, "batch", context.SaveChanges(SaveChangesOptions.Batch));
            context.DeleteObject(product);
            Saved(p, "delete", context.SaveChanges());
            p.Try("missing", () => { try { return context.Execute<Product>(new Uri("Products(99)", UriKind.Relative)).Count(); } catch (Exception e) { return Error(e); } });
            p.Is("gadgets", context.CreateQuery<Gadget>("Gadgets").ToList().Select(x => x.ToString()).ToList());
            Tracked(p, "after", context);
            var loading = V3();
            loading.Format.LoadServiceModel = () => Model(loading);
            loading.Format.UseJson();
            p.Try("load service model", () => loading.CreateQuery<Page>("Pages").ToList().Select(x => x.ID).ToList());
        }

        [Case]
        static void Pipeline(Probe p)
        {
            var context = V3();
            var seen = new List<string>();
            context.BuildingRequest += (s, e) => { seen.Add("building " + e.Method + " " + Relative(e.RequestUri)); e.Headers["X-Built"] = "1"; };
            context.SendingRequest2 += (s, e) => { seen.Add("sending2 " + e.RequestMessage.Method + " " + Relative(e.RequestMessage.Url) + " batch part " + e.IsBatchPart); e.RequestMessage.SetHeader("X-Sending2", "2"); };
            context.ReceivingResponse += (s, e) => seen.Add("receiving " + e.ResponseMessage.StatusCode + " batch part " + e.IsBatchPart);
            context.Configurations.RequestPipeline.OnEntryStarting(a => seen.Add("entry starting " + a.Entity.GetType().Name + " " + a.Entry.TypeName));
            context.Configurations.ResponsePipeline.OnEntryEnded(a => seen.Add("entry ended " + a.Entry.TypeName + " " + Relative(a.Entry.Id)));
            context.Configurations.ResponsePipeline.OnEntityMaterialized(a => seen.Add("materialized " + a.Entity));
            context.CreateQuery<Product>("Products").Where(x => x.ID == 1).ToList();
            context.AddObject("Products", new Product { ID = 81, Name = "Piped", Price = 2m, Released = new DateTime(2016, 6, 6, 0, 0, 0, DateTimeKind.Utc), Version = 1 });
            context.SaveChanges(SaveChangesOptions.Batch);
            p.Is("seen", seen);
        }

        [Case]
        static void ResponsePreference(Probe p)
        {
            var context = V3();
            context.AddAndUpdateResponsePreference = DataServiceResponsePreference.IncludeContent;
            var product = new Product { ID = 82, Name = "Preferred", Price = 3m, Released = new DateTime(2017, 7, 7, 0, 0, 0, DateTimeKind.Utc), Version = 1 };
            context.AddObject("Products", product);
            Saved(p, "include content", context.SaveChanges());
            context.AddAndUpdateResponsePreference = DataServiceResponsePreference.NoContent;
            product.Name = "No content";
            context.UpdateObject(product);
            Saved(p, "no content", context.SaveChanges());
            Tracked(p, "after", context);
        }
    }
}
#endif
