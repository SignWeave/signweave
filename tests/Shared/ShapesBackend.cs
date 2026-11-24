namespace SignWeave.Tests.Shared;

/// <summary>
/// A backend whose types differ between what a client sends and what it receives, for the
/// generator tests of ADR 0033 (#199): properties the server only computes, in a type used in
/// both directions, in a nested one, in a generic one, in a variant of a polymorphic base and in
/// a renamed type; a member of a base that the derived type's constructor binds; next to types
/// that are only sent (one of them with a base), only received (with a member the server never
/// writes), included explicitly, or the same either way.
/// </summary>
internal static class ShapesBackend
{
    public const string Source = """
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace Shapes;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }
        }

        // Sent and received; `Display` is computed.
        public sealed class Customer
        {
            public required int Id { get; set; }
            public required string Name { get; set; }
            public string Display => Name + " #" + Id;
            public required Address Address { get; set; }
            public required List<Contact> Contacts { get; set; }
        }

        // Nested in it, with a computed member of its own.
        public sealed class Address
        {
            public required string City { get; set; }
            public string Label => City;
        }

        // Nested in it, the same either way.
        public sealed class Contact
        {
            public required string Mail { get; set; }
        }

        // Only sent, as a query object.
        public sealed class Paging
        {
            public int Page { get; set; } = 1;
            public int Size { get; set; } = 20;
            public int Offset => (Page - 1) * Size;
        }

        // Only received; the server reads `Token` and never writes it.
        public sealed class Stats
        {
            public int Count { get; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
            public string? Token { get; set; }
        }

        // Sent and received. The base declares `Id` without a setter and the product's constructor
        // binds it, so the server reads it for a product; `Version` it only computes. Nothing names
        // the base itself.
        public abstract class Entity
        {
            protected Entity(int id) => Id = id;
            public int Id { get; }
            public string Version => "1";
        }
        public sealed class Product : Entity
        {
            public Product(int id, string name) : base(id) => Name = name;
            public string Name { get; }
        }

        // Only an action the clients leave out uses it; it is included explicitly.
        [ClientInclude]
        public sealed class Audit
        {
            public required string Who { get; set; }
            public string Stamp => "";
        }

        public sealed record Page<T>(IReadOnlyList<T> Items, int Total);

        public sealed class Envelope<T>
        {
            public required T Payload { get; set; }
            public string SealedAt => "";
        }

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Circle), "circle")]
        [JsonDerivedType(typeof(Square), "square")]
        public abstract record Figure(string Label);
        public sealed record Circle(string Label, double Radius) : Figure(Label)
        {
            public double Area => 3.14159 * Radius * Radius;
        }
        public sealed record Square(string Label, double Side) : Figure(Label);

        // Only sent, with a base: both have a computed member.
        public abstract class Command
        {
            public string Id { get; set; } = "";
            public string Trace => Id;
        }
        public sealed class Relabel : Command
        {
            public required string Label { get; set; }
            public int Length => Label.Length;
        }

        [ClientRename("Client")]
        public sealed class Account
        {
            public required int Id { get; set; }
            public string Initials => "";
        }

        [ApiController, Route("customers")]
        public sealed class CustomersController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Customer> Get(int id) => throw null!;
            [HttpGet] public ActionResult<Page<Customer>> List([FromQuery] Paging paging) => throw null!;
            [HttpPut("{id}")] public ActionResult<Customer> Replace(int id, Customer customer) => throw null!;
            [HttpPost("load")] public ActionResult<Stats> Load(Page<Customer> batch) => throw null!;
            [HttpPost("wrap")] public ActionResult<Envelope<Customer>> Wrap(Envelope<Customer> envelope) => throw null!;
            [HttpPost("draw")] public ActionResult<Figure> Draw(Figure figure) => throw null!;
            [HttpPost("relabel")] public IActionResult Relabel(Relabel command) => throw null!;
            [HttpPut("product")] public ActionResult<Product> Store(Product product) => throw null!;
            [HttpPost("audit"), ClientExclude] public IActionResult Log(Audit audit) => throw null!;
            [HttpPut("account")] public ActionResult<Account> Rename(Account account) => throw null!;
        }

        public interface ICustomersClient
        {
            Task Changed(Customer customer);
        }

        public sealed class CustomersHub : Hub<ICustomersClient>
        {
            public Task<Customer> Update(Customer customer) => throw null!;
        }
        """;
}
