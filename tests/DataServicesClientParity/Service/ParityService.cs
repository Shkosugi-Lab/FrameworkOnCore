using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Services;
using System.Data.Services.Common;
using System.Linq;
using System.Reflection;
using System.ServiceModel.Web;

// The model's namespace is the clients' too (tests/DataServicesClientParity/Model.cs): the type names the payloads carry
// ("Parity.Product") are the same on both sides, without ResolveName / ResolveType.
namespace Parity
{
    [DataServiceKey("ID")]
    public class Category
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public List<Product> Products { get; set; } = new List<Product>();
    }

    public class Address
    {
        public string City { get; set; }
        public string Country { get; set; }
    }

    [DataServiceKey("ID")]
    [ETag("Version")]
    public class Product
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public decimal Price { get; set; }
        public DateTime Released { get; set; }
        public bool Discontinued { get; set; }
        public int? Rating { get; set; }
        public Guid Code { get; set; }
        public int Version { get; set; }
        public Address Origin { get; set; }
        public Category Category { get; set; }
    }

    /// <summary>The set the server pages (two entries a page): the clients' continuations.</summary>
    [DataServiceKey("ID")]
    public class Page
    {
        public int ID { get; set; }
        public string Title { get; set; }
    }

    /// <summary>A V3 type (a collection property): only the 5.x clients' cases use it (a V2 client cannot read it).</summary>
    [DataServiceKey("ID")]
    public class Gadget
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
    }

    /// <summary>The data, the same at the start of every case (Reset).</summary>
    public static class Store
    {
        public static List<Category> Categories;
        public static List<Product> Products;
        public static List<Page> Pages;
        public static List<Gadget> Gadgets;

        static Store() => Reset();

        public static void Reset()
        {
            var beverages = new Category { ID = 1, Name = "Beverages" };
            var food = new Category { ID = 2, Name = "Food" };
            Categories = new List<Category> { beverages, food };
            Products = new List<Product>
            {
                new Product { ID = 1, Name = "Tea", Price = 4.5m, Released = new DateTime(2010, 1, 2, 3, 4, 5, DateTimeKind.Utc), Rating = 4, Code = new Guid("11111111-2222-3333-4444-555555555555"), Version = 1, Origin = new Address { City = "Kyoto", Country = "Japan" }, Category = beverages },
                new Product { ID = 2, Name = "Coffee", Price = 7.25m, Released = new DateTime(2011, 6, 7, 8, 9, 10, DateTimeKind.Utc), Rating = 5, Code = new Guid("22222222-3333-4444-5555-666666666666"), Version = 1, Origin = new Address { City = "Santos", Country = "Brazil" }, Category = beverages },
                new Product { ID = 3, Name = "Bread", Price = 2m, Released = new DateTime(2012, 12, 31, 23, 59, 58, DateTimeKind.Utc), Discontinued = true, Code = new Guid("33333333-4444-5555-6666-777777777777"), Version = 1, Origin = new Address { City = "Lyon", Country = "France" }, Category = food },
                new Product { ID = 4, Name = "Rice & \"Beans\"", Price = 3.1m, Released = new DateTime(2013, 3, 3, 0, 0, 0, DateTimeKind.Utc), Rating = 3, Code = new Guid("44444444-5555-6666-7777-888888888888"), Version = 1, Origin = new Address { City = "Osaka", Country = "Japan" }, Category = food },
            };
            beverages.Products.AddRange(Products.Where(p => p.Category == beverages));
            food.Products.AddRange(Products.Where(p => p.Category == food));
            Pages = Enumerable.Range(1, 5).Select(i => new Page { ID = i, Title = "Page " + i }).ToList();
            Gadgets = new List<Gadget> { new Gadget { ID = 1, Name = "Widget", Tags = { "a", "b" } } };
        }
    }

    /// <summary>The service's data source: the reflection provider's IQueryable sets, and IUpdatable over the lists.</summary>
    public class ParityData : IUpdatable
    {
        public IQueryable<Category> Categories => Store.Categories.AsQueryable();
        public IQueryable<Product> Products => Store.Products.AsQueryable();
        public IQueryable<Page> Pages => Store.Pages.AsQueryable();
        public IQueryable<Gadget> Gadgets => Store.Gadgets.AsQueryable();

        static IList ListOf(Type type) =>
            type == typeof(Category) ? Store.Categories : type == typeof(Product) ? Store.Products : type == typeof(Page) ? Store.Pages : type == typeof(Gadget) ? (IList)Store.Gadgets : null;

        public object CreateResource(string containerName, string fullTypeName)
        {
            var type = typeof(ParityData).Assembly.GetType(fullTypeName, true);
            var resource = Activator.CreateInstance(type);
            ListOf(type)?.Add(resource);
            return resource;
        }

        public object GetResource(IQueryable query, string fullTypeName)
        {
            object found = null;
            foreach (var item in query) { if (found != null) throw new DataServiceException(400, "more than one resource"); found = item; }
            if (found == null) throw new DataServiceException(404, "Resource not found.");
            return found;
        }

        public object ResetResource(object resource)
        {
            // PUT (ReplaceOnUpdate): the properties back to their defaults, but the key.
            foreach (var property in resource.GetType().GetProperties())
            {
                if (property.Name == "ID" || !property.CanWrite || typeof(IList).IsAssignableFrom(property.PropertyType) || property.PropertyType == typeof(Category)) continue;
                property.SetValue(resource, property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null);
            }
            return resource;
        }

        public void SetValue(object targetResource, string propertyName, object propertyValue)
        {
            var property = targetResource.GetType().GetProperty(propertyName);
            // A collection property comes as an IEnumerable of the service's own.
            if (property.PropertyType == typeof(List<string>) && propertyValue is IEnumerable values && !(propertyValue is List<string>))
                propertyValue = values.Cast<string>().ToList();
            property.SetValue(targetResource, propertyValue);
        }

        public object GetValue(object targetResource, string propertyName) =>
            targetResource.GetType().GetProperty(propertyName).GetValue(targetResource);

        public void SetReference(object targetResource, string propertyName, object propertyValue)
        {
            var product = (Product)targetResource;
            product.Category?.Products.Remove(product);
            product.Category = (Category)propertyValue;
            product.Category?.Products.Add(product);
        }

        public void AddReferenceToCollection(object targetResource, string propertyName, object resourceToBeAdded)
        {
            var category = (Category)targetResource;
            var product = (Product)resourceToBeAdded;
            if (!category.Products.Contains(product)) category.Products.Add(product);
            product.Category = category;
        }

        public void RemoveReferenceFromCollection(object targetResource, string propertyName, object resourceToBeRemoved)
        {
            var category = (Category)targetResource;
            var product = (Product)resourceToBeRemoved;
            category.Products.Remove(product);
            if (product.Category == category) product.Category = null;
        }

        public void DeleteResource(object targetResource)
        {
            ListOf(targetResource.GetType()).Remove(targetResource);
            if (targetResource is Product product) product.Category?.Products.Remove(product);
        }

        public void SaveChanges() { }

        public object ResolveResource(object resource) => resource;

        public void ClearChanges() { }
    }

    public class ParityService : DataService<ParityData>
    {
        public static void InitializeService(DataServiceConfiguration config)
        {
            config.SetEntitySetAccessRule("*", EntitySetRights.All);
            config.SetServiceOperationAccessRule("*", ServiceOperationRights.All);
            config.SetEntitySetPageSize("Pages", 2);
            config.UseVerboseErrors = false;
            config.DataServiceBehavior.MaxProtocolVersion = DataServiceProtocolVersion.V3;
            config.DataServiceBehavior.AcceptCountRequests = true;
            config.DataServiceBehavior.AcceptProjectionRequests = true;
        }

        /// <summary>A service operation returning entities, with a parameter.</summary>
        [WebGet]
        public IQueryable<Product> ProductsAbove(int price) => Store.Products.Where(p => p.Price > price).AsQueryable();

        /// <summary>A service operation returning a primitive.</summary>
        [WebGet]
        public int ProductCount() => Store.Products.Count;

        /// <summary>A service operation that fails with the service's own error.</summary>
        [WebGet]
        public int Fail() => throw new DataServiceException(418, "Teapot", "The service refused: a custom error.", "en-US", null);

        /// <summary>The data as at the start (the recorder calls it before every case, not through the recording proxy).</summary>
        [WebInvoke(Method = "POST")]
        public void Reset() => Store.Reset();
    }

    public static class Program
    {
        /// <summary>DataServicesClientParity.Service [base uri]: serves until the process is ended (the recorder ends it).</summary>
        public static int Main(string[] args)
        {
            // The service's messages in English whatever the machine's language (the goldens the same on every machine).
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var root = new Uri(args.Length > 0 ? args[0] : "http://localhost:5151/parity.svc/");
            var host = new DataServiceHost(typeof(ParityService), new[] { root });
            host.Open();
            Console.WriteLine("listening " + root);
            Console.Out.Flush();
            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
            return 0;
        }
    }
}
