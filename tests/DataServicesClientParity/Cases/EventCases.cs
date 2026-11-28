using System;
using System.Collections.Generic;
using System.Data.Services.Client;
using System.Linq;
using System.Net;
using System.Xml.Linq;
using FrameworkOnCore.Parity;
using Parity;
using static FrameworkOnCore.DataServicesClientParity.Harness;

namespace FrameworkOnCore.DataServicesClientParity.Cases
{
    /// <summary>The events an application hooks: SendingRequest (the HttpWebRequest, headers it adds), ReadingEntity and
    /// WritingEntity (the Atom entry as an XElement), and the resolvers (ResolveName, ResolveType, ResolveEntitySet).</summary>
    static class EventCases
    {
        [Case]
        static void SendingRequest(Probe p)
        {
            var context = Context();
            var seen = new List<string>();
            context.SendingRequest += (sender, e) =>
            {
                seen.Add(e.Request.GetType().FullName + " " + e.Request.Method + " " + Relative(e.Request.RequestUri));
                seen.Add("headers " + string.Join(", ", e.RequestHeaders.AllKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)));
                e.RequestHeaders["X-Parity"] = "added";
                if (e.Request is HttpWebRequest http) { seen.Add("accept " + http.Accept); http.UserAgent = "ParityAgent"; }
            };
            context.CreateQuery<Product>("Products").Where(x => x.ID == 1).ToList();
            var product = NewProduct();
            context.AddObject("Products", product);
            context.SaveChanges();
            context.SaveChanges(SaveChangesOptions.Batch);
            product.Name = "batched";
            context.UpdateObject(product);
            context.SaveChanges(SaveChangesOptions.Batch);
            p.Is("seen", seen);
        }

        static Product NewProduct() => new Product { ID = 70, Name = "Evented", Price = 1m, Released = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc), Version = 1 };

        [Case]
        static void ReadingWritingEntity(Probe p)
        {
            var context = Context();
            var read = new List<string>();
            context.ReadingEntity += (sender, e) =>
            {
                var properties = e.Data.Descendants(XName.Get("properties", "http://schemas.microsoft.com/ado/2007/08/dataservices/metadata")).FirstOrDefault();
                read.Add(e.Entity.GetType().Name + " " + e.Data.Name + " properties " + (properties == null ? "none" : string.Join(",", properties.Elements().Select(x => x.Name.LocalName))));
            };
            context.WritingEntity += (sender, e) =>
            {
                var properties = e.Data.Descendants(XName.Get("properties", "http://schemas.microsoft.com/ado/2007/08/dataservices/metadata")).FirstOrDefault();
                read.Add("writing " + e.Entity.GetType().Name + " " + e.Data.Name + " properties " + (properties == null ? "none" : string.Join(",", properties.Elements().Select(x => x.Name.LocalName))));
                properties?.Element(XName.Get("Name", "http://schemas.microsoft.com/ado/2007/08/dataservices"))?.SetValue("written by the event");
            };
            context.CreateQuery<Product>("Products").Where(x => x.ID < 3).ToList();
            context.AddObject("Products", NewProduct());
            p.Try("save", () => context.SaveChanges().Select(r => r.StatusCode).ToList());
            p.Is("events", read);
            p.Is("server", Context().Execute<Product>(new Uri("Products(70)", UriKind.Relative)).Select(x => x.Name).ToList());
        }

        [Case]
        static void Resolvers(Probe p)
        {
            var context = Context();
            var names = new List<string>();
            context.ResolveName = type => { names.Add("name " + type.Name); return "Parity." + type.Name; };
            context.ResolveType = name => { names.Add("type " + name); return name == "Parity.Product" ? typeof(Product) : null; };
#if !V4
            // 4.0's client has no ResolveEntitySet.
            context.ResolveEntitySet = set => { names.Add("set " + set); return new Uri(Root, set); };
#endif
            p.Is("query", context.CreateQuery<Product>("Products").Where(x => x.ID == 2).ToList().Select(x => x.Name).ToList());
            context.AddObject("Products", NewProduct());
            p.Try("save", () => context.SaveChanges().Select(r => r.StatusCode).ToList());
            p.Is("calls", names.Distinct().ToList());
            var bad = Context();
            bad.ResolveType = name => typeof(string);
            p.Try("bad type", () => bad.CreateQuery<Product>("Products").ToList().Count);
        }
    }
}
