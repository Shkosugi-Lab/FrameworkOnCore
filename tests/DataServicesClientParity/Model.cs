using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data.Services.Common;
using System.Linq;

// The client's types of the service's model (Service/ParityService.cs), in the same namespace (the payloads' type names).
namespace Parity
{
    [DataServiceKey("ID")]
    public class Category
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public Collection<Product> Products { get; set; } = new Collection<Product>();

        public override string ToString() => "Category " + ID + " " + Name + " (" + Products.Count + " products loaded)";
    }

    public class Address
    {
        public string City { get; set; }
        public string Country { get; set; }
    }

    [DataServiceKey("ID")]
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

        public override string ToString() =>
            "Product " + ID + " " + Name + " " + Price.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " +
            Released.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "(" + Released.Kind + ") " + Discontinued + " " +
            (Rating?.ToString() ?? "null") + " " + Code + " v" + Version + " " + (Origin == null ? "no origin" : Origin.City + "/" + Origin.Country) +
            " " + (Category == null ? "no category" : "category " + Category.ID);
    }

    /// <summary>A product as only some of its properties ($select into an entity type).</summary>
    [DataServiceKey("ID")]
    [EntitySet("Products")]
    public class ProductName
    {
        public int ID { get; set; }
        public string Name { get; set; }
    }

    [DataServiceKey("ID")]
    public class Page
    {
        public int ID { get; set; }
        public string Title { get; set; }

        public override string ToString() => "Page " + ID + " " + Title;
    }

    [DataServiceKey("ID")]
    public class Gadget
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public List<string> Tags { get; set; } = new List<string>();

        public override string ToString() => "Gadget " + ID + " " + Name + " [" + string.Join(",", Tags) + "]";
    }
}
