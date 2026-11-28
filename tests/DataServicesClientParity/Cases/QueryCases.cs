using System;
using System.Data.Services.Client;
using System.Linq;
using FrameworkOnCore.Parity;
using Parity;
using static FrameworkOnCore.DataServicesClientParity.Harness;

namespace FrameworkOnCore.DataServicesClientParity.Cases
{
    /// <summary>Queries: an entity set, by key, LINQ's query options, expansion, projection, Execute by URI, service
    /// operations, counts, server paging and its continuations, LoadProperty, the merge options.</summary>
    static class QueryCases
    {
        [Case]
        static void EntitySet(Probe p)
        {
            var context = Context();
            var query = context.CreateQuery<Product>("Products");
            p.Is("uri", Relative(query.RequestUri));
            p.Is("text", Relative(query.ToString()));
            p.Is("products", query.ToList().Select(x => x.ToString()).ToList());
            Tracked(p, "after", context);
        }

        [Case]
        static void ByKey(Probe p)
        {
            var context = Context();
            var query = context.CreateQuery<Product>("Products").Where(x => x.ID == 2);
            p.Is("uri", Relative(query.ToString()));
            p.Is("single", query.Single().ToString());
            p.Try("missing", () => context.CreateQuery<Product>("Products").Where(x => x.ID == 99).ToList().Count);
            p.Try("first or default of a filter", () => context.CreateQuery<Product>("Products").Where(x => x.Price > 100).FirstOrDefault());
            Tracked(p, "after", context);
        }

        [Case]
        static void QueryOptions(Probe p)
        {
            var context = Context();
            var products = context.CreateQuery<Product>("Products");
            void Show(string label, IQueryable<Product> q)
            {
                p.Is(label + " uri", Relative(q.ToString()));
                p.Try(label, () => q.ToList().Select(x => x.ID).ToList());
            }
            Show("filter and", products.Where(x => x.Price > 3 && !x.Discontinued));
            Show("order skip take", products.OrderByDescending(x => x.Name).ThenBy(x => x.ID).Skip(1).Take(2));
            Show("starts with", products.Where(x => x.Name.StartsWith("T")));
            Show("contains", products.Where(x => x.Name.Contains("e")));
            Show("to lower", products.Where(x => x.Name.ToLower() == "tea"));
            Show("length", products.Where(x => x.Name.Length > 4));
            Show("year", products.Where(x => x.Released.Year == 2011));
            Show("nullable", products.Where(x => x.Rating == null));
            Show("nullable value", products.Where(x => x.Rating.Value >= 4));
            Show("complex", products.Where(x => x.Origin.Country == "Japan"));
            Show("navigation", products.Where(x => x.Category.Name == "Food"));
            Show("guid", products.Where(x => x.Code == new Guid("22222222-3333-4444-5555-666666666666")));
            Show("decimal", products.Where(x => x.Price == 7.25m));
            Show("date", products.Where(x => x.Released < new DateTime(2012, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            Show("quote", products.Where(x => x.Name == "Rice & \"Beans\""));
            Show("add query option", products.AddQueryOption("$filter", "ID eq 1"));
            Show("custom option", products.AddQueryOption("custom", "a b&c").Where(x => x.ID < 3));
            p.Try("not supported", () => products.Where(x => x.Name.GetHashCode() == 1).ToString());
            p.Try("not supported (select many)", () => products.SelectMany(x => x.Category.Products).ToString());
        }

        [Case]
        static void Expand(Probe p)
        {
            var context = Context();
            var query = context.CreateQuery<Product>("Products").Expand("Category").Where(x => x.ID < 3);
            p.Is("uri", Relative(query.ToString()));
            p.Is("products", query.ToList().Select(x => x.ToString() + " -> " + x.Category).ToList());
            var categories = context.CreateQuery<Category>("Categories").Expand("Products");
            p.Is("categories uri", Relative(categories.ToString()));
            p.Is("categories", categories.ToList().Select(c => c.ToString() + ": " + string.Join(",", c.Products.Select(x => x.ID))).ToList());
            Tracked(p, "after", context);
        }

        [Case]
        static void Projection(Probe p)
        {
            var context = Context();
            var anonymous = context.CreateQuery<Product>("Products").Where(x => x.ID <= 2).Select(x => new { x.ID, x.Name });
            p.Is("anonymous uri", Relative(anonymous.ToString()));
            p.Is("anonymous", anonymous.ToList());
            var entity = context.CreateQuery<Product>("Products").Where(x => x.ID == 3).Select(x => new ProductName { ID = x.ID, Name = x.Name });
            p.Is("entity uri", Relative(entity.ToString()));
            p.Is("entity", entity.ToList().Select(x => x.ID + " " + x.Name).ToList());
            var navigation = context.CreateQuery<Product>("Products").Where(x => x.ID == 1).Select(x => new { x.Name, Category = x.Category.Name });
            p.Is("navigation uri", Relative(navigation.ToString()));
            p.Try("navigation", () => navigation.ToList());
            Tracked(p, "after", context);
            // A complex type's member (4.0: not supported, no request; 5.x: $select=Origin/City). Last: the 4.0 recording's
            // responses replayed to the port stay in step before it.
            p.Try("complex member", () => context.CreateQuery<Product>("Products").Where(x => x.ID <= 2).Select(x => new { x.ID, City = x.Origin.City }).ToList());
        }

        [Case]
        static void ExecuteUri(Probe p)
        {
            var context = Context();
            p.Is("relative", context.Execute<Product>(new Uri("Products?$filter=ID lt 3", UriKind.Relative)).Select(x => x.ID).ToList());
            p.Is("absolute", context.Execute<Product>(new Uri(Root, "Products(4)")).Select(x => x.ToString()).ToList());
            var response = (QueryOperationResponse<Product>)context.Execute<Product>(new Uri("Products(1)", UriKind.Relative));
            p.Is("status", response.StatusCode);
            p.Is("headers", Headers(response.Headers));
            p.Is("query", Relative(response.Query.RequestUri));
            p.Is("items", response.Select(x => x.ID).ToList());
            p.Try("property", () => context.Execute<string>(new Uri("Products(1)/Name", UriKind.Relative)).ToList());
            p.Try("complex property", () => context.Execute<Address>(new Uri("Products(1)/Origin", UriKind.Relative)).Select(a => a.City).ToList());
            p.Try("value", () => context.Execute<string>(new Uri("Products(1)/Name/$value", UriKind.Relative)).ToList());
#if !V4
            // 4.0's client has no constructor without a service root.
            p.Try("no base", () => new DataServiceContext().Execute<Product>(new Uri("Products", UriKind.Relative)).ToList());
#endif
        }

        [Case]
        static void ServiceOperations(Probe p)
        {
            var context = Context();
            p.Try("entities", () => context.Execute<Product>(new Uri("ProductsAbove?price=3", UriKind.Relative)).Select(x => x.ID).ToList());
            p.Try("primitive", () => context.Execute<int>(new Uri("ProductCount", UriKind.Relative)).ToList());
            p.Try("composed", () => context.CreateQuery<Product>("ProductsAbove").AddQueryOption("price", 3).Where(x => x.Rating > 4).ToList().Select(x => x.ID).ToList());
            p.Try("service error", () => context.Execute<int>(new Uri("Fail", UriKind.Relative)).ToList());
        }

        [Case]
        static void Counts(Probe p)
        {
            var context = Context();
            var query = context.CreateQuery<Product>("Products").IncludeTotalCount().Where(x => x.Price > 3).Take(1);
            p.Is("uri", Relative(query.ToString()));
            var response = (QueryOperationResponse<Product>)((DataServiceQuery<Product>)query).Execute();
            p.Is("total count", response.TotalCount);
            p.Is("items", response.Select(x => x.ID).ToList());
            p.Is("count", context.CreateQuery<Product>("Products").Count());
            p.Is("count of a filter", context.CreateQuery<Product>("Products").Where(x => x.Discontinued).Count());
            p.Is("long count", context.CreateQuery<Product>("Products").LongCount());
            var plain = (QueryOperationResponse<Product>)context.CreateQuery<Product>("Products").Execute();
            p.Try("total count not asked", () => plain.TotalCount);
        }

        [Case]
        static void Paging(Probe p)
        {
            var context = Context();
            var response = (QueryOperationResponse<Page>)context.CreateQuery<Page>("Pages").Execute();
            p.Is("first page", response.ToList().Select(x => x.ToString()).ToList());
            var continuation = response.GetContinuation();
            var pages = 1;
            while (continuation != null && pages < 10)
            {
                p.Is("next", Relative(continuation.NextLinkUri));
                p.Is("continuation", Relative(continuation));
                var next = context.Execute(continuation);
                p.Is("page", next.ToList().Select(x => x.ToString()).ToList());
                continuation = next.GetContinuation();
                pages++;
            }
            p.Is("pages", pages);
            var unpaged = (QueryOperationResponse<Category>)context.CreateQuery<Category>("Categories").Execute();
            p.Try("continuation before enumerating", () => unpaged.GetContinuation() == null);
            p.Is("unpaged", unpaged.ToList().Count);
            p.Is("unpaged continuation", unpaged.GetContinuation() == null);
            p.Is("enumerated", context.CreateQuery<Page>("Pages").ToList().Count);
        }

        [Case]
        static void LoadProperty(Probe p)
        {
            var context = Context();
            var product = context.CreateQuery<Product>("Products").Where(x => x.ID == 3).Single();
            p.Is("before", product.ToString());
            var reference = context.LoadProperty(product, "Category");
            p.Is("reference status", reference.StatusCode);
            p.Is("reference", product.Category?.ToString());
            var category = product.Category;
            var collection = context.LoadProperty(category, "Products");
            p.Is("collection", collection.Cast<object>().Select(x => x.ToString()).ToList());
            p.Is("collection on the entity", category.Products.Select(x => x.ID).ToList());
            p.Try("unknown property", () => context.LoadProperty(product, "Nope"));
            p.Try("untracked", () => context.LoadProperty(new Product { ID = 1 }, "Category"));
            Tracked(p, "after", context);
        }

        [Case]
        static void MergeOptions(Probe p)
        {
            foreach (var option in new[] { MergeOption.AppendOnly, MergeOption.OverwriteChanges, MergeOption.PreserveChanges, MergeOption.NoTracking })
            {
                var context = Context();
                context.MergeOption = option;
                var first = context.CreateQuery<Product>("Products").Where(x => x.ID == 1).Single();
                first.Name = "changed";
                if (option != MergeOption.NoTracking) context.UpdateObject(first);
                var second = context.CreateQuery<Product>("Products").Where(x => x.ID == 1).Single();
                p.Is(option + " same instance", ReferenceEquals(first, second));
                p.Is(option + " name", new object[] { first.Name, second.Name });
                p.Is(option + " tracked", context.Entities.Select(e => e.State).ToList());
            }
        }

        [Case]
        static void IgnoreNotFound(Probe p)
        {
            var context = Context();
            context.IgnoreResourceNotFoundException = true;
            p.Try("missing", () => context.Execute<Product>(new Uri("Products(99)", UriKind.Relative)).Count());
            context.IgnoreResourceNotFoundException = false;
            p.Try("missing, not ignored", () => context.Execute<Product>(new Uri("Products(99)", UriKind.Relative)).Count());
            p.Try("bad segment", () => context.Execute<Product>(new Uri("Nothing", UriKind.Relative)).Count());
            p.Try("bad filter", () => context.Execute<Product>(new Uri("Products?$filter=Nope eq 1", UriKind.Relative)).Count());
        }

        [Case]
        static void Async(Probe p)
        {
            var context = Context();
            var query = context.CreateQuery<Product>("Products").Where(x => x.ID == 2);
            var result = ((DataServiceQuery<Product>)query).BeginExecute(null, null);
            result.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            p.Is("query", ((DataServiceQuery<Product>)query).EndExecute(result).Select(x => x.ToString()).ToList());
            var executed = context.BeginExecute<Product>(new Uri("Products(3)", UriKind.Relative), null, null);
            executed.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            p.Is("execute", context.EndExecute<Product>(executed).Select(x => x.ID).ToList());
            var product = context.Entities.Select(e => e.Entity).OfType<Product>().First(x => x.ID == 2);
            product.Name = "async";
            context.UpdateObject(product);
            var saved = context.BeginSaveChanges(null, null);
            saved.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            p.Is("save", context.EndSaveChanges(saved).Select(r => r.StatusCode).ToList());
            var bad = context.BeginExecute<Product>(new Uri("Products(99)", UriKind.Relative), null, null);
            bad.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            p.Try("failed", () => { try { return context.EndExecute<Product>(bad).Count(); } catch (Exception e) { return Error(e); } });
        }
    }
}
