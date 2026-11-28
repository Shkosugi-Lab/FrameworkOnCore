using System;
using System.Data.Services.Client;
using System.Linq;
using FrameworkOnCore.Parity;
using Parity;
using static FrameworkOnCore.DataServicesClientParity.Harness;

namespace FrameworkOnCore.DataServicesClientParity.Cases
{
    /// <summary>Changes and SaveChanges: insert (POST), update (MERGE, and PUT with ReplaceOnUpdate), delete, ETags (If-Match,
    /// a stale one), links, batches, ContinueOnError, POST tunneling, AttachTo and Detach.</summary>
    static class WriteCases
    {
        static Product NewProduct(int id) => new Product
        {
            ID = id, Name = "New " + id, Price = 9.99m, Released = new DateTime(2020, 2, 29, 12, 0, 0, DateTimeKind.Utc), Rating = 2,
            Code = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), Version = 1, Origin = new Address { City = "Bern", Country = "Switzerland" },
        };

        static void Reread(Probe p, string label)
        {
            var context = Context();
            p.Is(label, context.CreateQuery<Product>("Products").ToList().Select(x => x.ToString()).ToList());
        }

        [Case]
        static void Insert(Probe p)
        {
            var context = Context();
            var product = NewProduct(10);
            context.AddObject("Products", product);
            Tracked(p, "added", context);
            Saved(p, "save", context.SaveChanges());
            Tracked(p, "saved", context);
            p.Try("insert without a set", () => { context.AddObject(null, NewProduct(11)); return "added"; });
            p.Try("insert twice", () => { context.AddObject("Products", product); return "added"; });
            Reread(p, "server");
        }

        [Case]
        static void Update(Probe p)
        {
            var context = Context();
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 2).Single();
            product.Name = "Espresso";
            product.Rating = null;
            context.UpdateObject(product);
            Tracked(p, "modified", context);
            Saved(p, "merge", context.SaveChanges());
            product.Price = 8m;
            context.UpdateObject(product);
            Saved(p, "put", context.SaveChanges(SaveChangesOptions.ReplaceOnUpdate));
            Tracked(p, "saved", context);
            Reread(p, "server");
        }

        [Case]
        static void Delete(Probe p)
        {
            var context = Context();
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 4).Single();
            context.DeleteObject(product);
            Tracked(p, "deleted", context);
            Saved(p, "delete", context.SaveChanges());
            Tracked(p, "saved", context);
            p.Try("delete untracked", () => { context.DeleteObject(new Product { ID = 1 }); return "deleted"; });
            Reread(p, "server");
        }

        [Case]
        static void Concurrency(Probe p)
        {
            var context = Context();
            var product = new Product { ID = 1, Name = "Stale", Version = 1 };
            context.AttachTo("Products", product, "W/\"7\"");
            context.UpdateObject(product);
            p.Try("stale etag", () => { try { context.SaveChanges(); return "saved"; } catch (Exception e) { return Error(e); } });
            Tracked(p, "after", context);
            var fresh = Context();
            var attached = new Product { ID = 3, Name = "Attached", Version = 1, Released = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            fresh.AttachTo("Products", attached, "W/\"1\"");
            fresh.UpdateObject(attached);
            Saved(p, "attached", fresh.SaveChanges());
            p.Is("detach", fresh.Detach(attached));
            p.Is("detach again", fresh.Detach(attached));
            p.Try("attach twice", () => { fresh.AttachTo("Products", attached); fresh.AttachTo("Products", attached); return "attached"; });
            p.Is("try get uri", fresh.TryGetUri(attached, out var uri) ? Relative(uri) : "none");
            p.Is("try get entity", fresh.TryGetEntity(new Uri(Root, "Products(3)"), out Product found) ? found.Name : "none");
            Reread(p, "server");
        }

        [Case]
        static void Links(Probe p)
        {
            var context = Context();
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 1).Single();
            var food = context.CreateQuery<Category>("Categories").Where(x => x.ID == 2).Single();
            context.SetLink(product, "Category", food);
            Tracked(p, "set link", context);
            Saved(p, "set link", context.SaveChanges());
            var beverages = context.CreateQuery<Category>("Categories").Where(x => x.ID == 1).Single();
            var tea = context.CreateQuery<Product>("Products").Where(x => x.ID == 3).Single();
            context.AddLink(beverages, "Products", tea);
            Saved(p, "add link", context.SaveChanges());
            context.DeleteLink(beverages, "Products", tea);
            Saved(p, "delete link", context.SaveChanges());
            context.SetLink(product, "Category", null);
            Saved(p, "set null", context.SaveChanges());
            p.Try("bad property", () => { context.AddLink(beverages, "Nope", tea); return "added"; });
            var added = NewProduct(20);
            context.AddRelatedObject(food, "Products", added);
            Tracked(p, "related", context);
            Saved(p, "related", context.SaveChanges());
            Reread(p, "server");
            p.Is("links read", context.Execute<Product>(new Uri("Categories(2)/Products", UriKind.Relative)).Select(x => x.ID).ToList());
        }

        [Case]
        static void Batch(Probe p)
        {
            var context = Context();
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 2).Single();
            var other = context.CreateQuery<Product>("Products").Where(x => x.ID == 3).Single();
            context.AddObject("Products", NewProduct(30));
            product.Name = "Batched";
            context.UpdateObject(product);
            context.DeleteObject(other);
            Saved(p, "batch", context.SaveChanges(SaveChangesOptions.Batch));
            Tracked(p, "saved", context);
            Reread(p, "server");
            var queries = context.ExecuteBatch(
                (DataServiceRequest)context.CreateQuery<Product>("Products").Where(x => x.ID == 1),
                new DataServiceRequest<Category>(new Uri(Root, "Categories")));
            p.Is("query batch status", queries.BatchStatusCode);
            foreach (var r in queries)
            {
                var q = (QueryOperationResponse)r;
                p.Is("query", new object[] { q.StatusCode, Relative(q.Query.RequestUri), q.Cast<object>().Select(x => x.ToString()).ToList() });
            }
            var failing = context.ExecuteBatch(new DataServiceRequest<Product>(new Uri(Root, "Products(99)")));
            foreach (var r in failing) p.Is("failing query", new object[] { r.StatusCode, r.Error == null ? null : Probe.Exception(r.Error) });
        }

        [Case]
        static void ContinueOnError(Probe p)
        {
            var context = Context();
            var missing = new Product { ID = 99 };
            context.AttachTo("Products", missing);
            context.DeleteObject(missing);
            context.AddObject("Products", NewProduct(40));
            p.Try("stop at the first", () => { try { context.SaveChanges(); return "saved"; } catch (Exception e) { return Error(e); } });
            Tracked(p, "after the first", context);
            var again = Context();
            var gone = new Product { ID = 98 };
            again.AttachTo("Products", gone);
            again.DeleteObject(gone);
            again.AddObject("Products", NewProduct(41));
            p.Try("continue", () => { try { Saved(p, "continue", again.SaveChanges(SaveChangesOptions.ContinueOnError)); return "saved"; } catch (Exception e) { return Error(e); } });
            Tracked(p, "after continue", again);
            var batch = Context();
            var none = new Product { ID = 97 };
            batch.AttachTo("Products", none);
            batch.DeleteObject(none);
            p.Try("batch", () => { try { batch.SaveChanges(SaveChangesOptions.Batch); return "saved"; } catch (Exception e) { return Error(e); } });
            Reread(p, "server");
        }

        [Case]
        static void PostTunneling(Probe p)
        {
            var context = Context();
            context.UsePostTunneling = true;
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 1).Single();
            product.Name = "Tunneled";
            context.UpdateObject(product);
            Saved(p, "merge", context.SaveChanges());
            context.DeleteObject(product);
            Saved(p, "delete", context.SaveChanges());
            Reread(p, "server");
        }

        [Case]
        static void Settings(Probe p)
        {
            var context = Context();
            p.Is("defaults", new object[] { Relative(context.BaseUri), context.MergeOption, context.SaveChangesDefaultOptions, context.Timeout, context.UsePostTunneling, context.IgnoreMissingProperties, context.IgnoreResourceNotFoundException, context.ApplyingChanges, context.Credentials == null, context.DataNamespace, context.TypeScheme });
            context.Timeout = 30;
            context.SaveChangesDefaultOptions = SaveChangesOptions.Batch;
            context.AddObject("Products", NewProduct(50));
            Saved(p, "default batch", context.SaveChanges());
            p.Is("timeout", context.Timeout);
            p.Try("negative timeout", () => { context.Timeout = -1; return context.Timeout; });
            p.Try("relative base", () => new DataServiceContext(new Uri("relative", UriKind.Relative)).BaseUri);
            p.Try("base with query", () => new DataServiceContext(new Uri("http://localhost/svc?x=1")).BaseUri);
            p.Is("resolve name", context.ResolveName == null);
            p.Is("resolve type", context.ResolveType == null);
            var missing = Context();
            missing.IgnoreMissingProperties = false;
            p.Try("missing property", () => missing.Execute<ProductName>(new Uri("Products(1)", UriKind.Relative)).Select(x => x.Name).ToList());
            missing.IgnoreMissingProperties = true;
            p.Try("missing property ignored", () => missing.Execute<ProductName>(new Uri("Products(1)", UriKind.Relative)).Select(x => x.Name).ToList());
        }

        [Case]
        static void Collection(Probe p)
        {
            var context = Context();
            // Auto tracking needs INotifyPropertyChanged entities (the 4.0 and 5.x clients both refuse others).
            p.Try("auto tracking", () => new DataServiceCollection<Product>(context.CreateQuery<Product>("Products").Where(x => x.ID == 4)).Count);
            var products = new DataServiceCollection<Product>(context.CreateQuery<Product>("Products").Where(x => x.ID < 3), TrackingMode.None);
            p.Is("loaded", products.Select(x => x.ID).ToList());
            var added = NewProduct(60);
            products.Add(added);
            context.AddObject("Products", added);
            var removed = products.First(x => x.ID == 1);
            products.Remove(removed);
            context.DeleteObject(removed);
            Tracked(p, "changed", context);
            // 5.8.5's net40 assembly: a NullReferenceException here (4.0 saves).
            p.Try("save", () => { Saved(p, "save", context.SaveChanges()); return "saved"; });
            p.Try("auto tracking, loaded later", () => new DataServiceCollection<Category>(context, "Categories", null, null).Count);
            p.Try("loaded later", () =>
            {
                var unloaded = new DataServiceCollection<Category>(null, TrackingMode.None);
                unloaded.Load(context.CreateQuery<Category>("Categories").ToList());
                return unloaded.Select(x => x.ID).ToList();
            });
            Reread(p, "server");
        }
    }
}
