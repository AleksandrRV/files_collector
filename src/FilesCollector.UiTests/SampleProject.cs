namespace FilesCollector.UiTests;

/// <summary>
/// The folder the UI tests open: a small web shop with C#, TypeScript, Markdown and JSON, a
/// .gitignore and a build output folder it hides. Small enough for every list to fit on the
/// screen, so the screenshots of the documentation show all of it.
/// </summary>
internal static class SampleProject
{
    /// <summary>The name of the folder (also the folder name inside the ZIP archive).</summary>
    public const string FolderName = "Demo shop";

    /// <summary>A line only <c>OrdersController.cs</c> has: the file the tests exclude.</summary>
    public const string ControllerLine = "public sealed class OrdersController";

    /// <summary>A line only <c>Order.cs</c> has.</summary>
    public const string OrderLine = "public sealed record Order(";

    /// <summary>A line only <c>Program.cs</c> has.</summary>
    public const string ProgramLine = "var app = builder.Build();";

    /// <summary>A line only <c>README.md</c> has.</summary>
    public const string ReadmeLine = "# Demo shop";

    private static readonly (string Path, string Content)[] Files =
    [
        ("README.md", """
            # Demo shop

            A small web shop used to try Files Collector: an API, a domain model and a web client.

            ## Run

            dotnet run --project src/Shop.Api
            """),
        ("docs/architecture.md", """
            # Architecture

            - `Shop.Core`: orders, prices and discounts, without dependencies.
            - `Shop.Api`: minimal API and controllers over `Shop.Core`.
            - `web`: the TypeScript client.
            """),
        (".gitignore", """
            bin/
            obj/
            node_modules/
            """),
        ("src/Shop.Core/Order.cs", """
            namespace Shop.Core;

            public sealed record Order(Guid Id, string Customer, IReadOnlyList<OrderLine> Lines)
            {
                public decimal Total => Lines.Sum(line => line.Price * line.Quantity);
            }

            public sealed record OrderLine(string Product, decimal Price, int Quantity);
            """),
        ("src/Shop.Core/Pricing.cs", """
            namespace Shop.Core;

            public static class Pricing
            {
                public static decimal ApplyDiscount(decimal total, decimal percent)
                {
                    ArgumentOutOfRangeException.ThrowIfNegative(percent);
                    return Math.Round(total * (100 - percent) / 100, 2);
                }
            }
            """),
        ("src/Shop.Api/Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            var app = builder.Build();
            app.MapControllers();
            app.MapGet("/health", () => "ok");
            app.Run();
            """),
        ("src/Shop.Api/Controllers/OrdersController.cs", """
            using Microsoft.AspNetCore.Mvc;
            using Shop.Core;

            namespace Shop.Api.Controllers;

            [ApiController]
            [Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id:guid}")]
                public ActionResult<Order> Get(Guid id) => NotFound();
            }
            """),
        ("src/Shop.Api/appsettings.json", """
            {
              "Logging": { "LogLevel": { "Default": "Information" } },
              "AllowedHosts": "*"
            }
            """),
        ("src/Shop.Api/bin/Debug/Shop.Api.dll", "MZ build output, hidden by .gitignore"),
        ("web/src/orders.ts", """
            export interface Order {
              id: string;
              customer: string;
              total: number;
            }

            export async function loadOrder(id: string): Promise<Order> {
              const response = await fetch(`/orders/${id}`);
              return response.json();
            }
            """),
        ("web/package.json", """
            {
              "name": "demo-shop-web",
              "private": true,
              "scripts": { "build": "tsc" }
            }
            """)
    ];

    /// <summary>Creates the project in <paramref name="parent"/> and returns its folder.</summary>
    public static string Create(string parent)
    {
        var root = Path.Combine(parent, FolderName);
        foreach (var (path, content) in Files)
        {
            var fullPath = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content.ReplaceLineEndings("\r\n") + "\r\n");
        }

        return root;
    }
}
