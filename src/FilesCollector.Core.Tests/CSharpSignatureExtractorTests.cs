using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The signatures of C# files: declarations built from Roslyn nodes, one visibility policy,
/// and a corpus of the cases of the audit (controller, interface, record, minimal API, a file
/// with errors).
/// </summary>
public sealed class CSharpSignatureExtractorTests
{
    private static readonly CSharpSignatureExtractor Extractor = new();

    [Fact]
    public void A_controller_keeps_its_attributes_and_default_values_whole()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace Api
            {
                [ApiController]
                [Route("api/users/{id:int}")]
                public class UsersController : ControllerBase
                {
                    private readonly IRepository _repository;

                    public UsersController(IRepository repository) : base() => _repository = repository;

                    [HttpGet("{id}")]
                    public IActionResult Get(int id)
                    {
                        return Ok(_repository.Find(id));
                    }

                    [HttpPost]
                    public async Task<ActionResult<User>> Create([FromBody] User user, CancellationToken token = default)
                    {
                        await _repository.SaveAsync(user, token);
                        return CreatedAtAction(nameof(Get), new { id = user.Id }, user);
                    }

                    public string Format(string template = "{0}") => string.Format(template, 1);

                    private void Hidden() { }
                }
            }
            """;

        Signatures(source).Should().Be(Lf("""
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace Api
            {
                [ApiController]
                [Route("api/users/{id:int}")]
                public class UsersController : ControllerBase
                {
                    public UsersController(IRepository repository);
                    [HttpGet("{id}")]
                    public IActionResult Get(int id);
                    [HttpPost]
                    public async Task<ActionResult<User>> Create([FromBody] User user, CancellationToken token = default);
                    public string Format(string template = "{0}");
                }
            }

            """));
    }

    [Fact]
    public void Interface_members_are_public_by_default_and_lose_their_default_bodies()
    {
        const string source = """
            namespace Lib;

            public interface IRepository<T> : IDisposable where T : class
            {
                T? Find(int id);
                Task SaveAsync(T item, CancellationToken token = default);
                int Count { get; }
                string Name => "repository";
                event EventHandler? Changed;
                T this[int index] { get; set; }
                static abstract IRepository<T> Create();
                private void Helper() { }
                protected internal void Hook() { }
                class Nested { }
            }
            """;

        Signatures(source).Should().Be(Lf("""
            namespace Lib;

            public interface IRepository<T> : IDisposable where T : class
            {
                T? Find(int id);
                Task SaveAsync(T item, CancellationToken token = default);
                int Count { get; }
                string Name { get; }
                event EventHandler? Changed;
                T this[int index] { get; set; }
                static abstract IRepository<T> Create();
                protected internal void Hook();
                class Nested { }
            }

            """));
    }

    [Fact]
    public void Records_primary_constructors_enums_and_delegates_keep_their_shape()
    {
        const string source = """
            namespace Model;

            public record Person(string Name, int Age = 18)
            {
                public string Upper => Name.ToUpperInvariant();
                public List<string> Tags { get; init; } = new();
                private int _cache;
            }

            public sealed record class Empty(int Value) { private void Hidden() { } }
            internal readonly record struct Point(int X, int Y);
            public class Service(ILogger<Service> logger, int retries = 3) : Base(logger) { }

            [Flags]
            public enum Access : byte
            {
                None = 0,
                [Obsolete] Read = 1 << 0,
                Write = 1 << 1
            }

            public delegate TResult Transform<in T, out TResult>(T input) where T : notnull;
            """;

        Signatures(source).Should().Be(Lf("""
            namespace Model;

            public record Person(string Name, int Age = 18)
            {
                public string Upper { get; }
                public List<string> Tags { get; init; }
            }

            public sealed record class Empty(int Value) { }

            internal readonly record struct Point(int X, int Y);

            public class Service(ILogger<Service> logger, int retries = 3) : Base(logger) { }

            [Flags]
            public enum Access : byte
            {
                None = 0,
                [Obsolete]
                Read = 1 << 0,
                Write = 1 << 1
            }

            public delegate TResult Transform<in T, out TResult>(T input)
                where T : notnull;

            """));
    }

    [Fact]
    public void Members_keep_accessors_generic_constraints_and_constant_values_but_not_bodies_or_initializers()
    {
        const string source = """
            public abstract partial class Repository<T> : IDisposable where T : class, new()
            {
                public const int MaxRetries = 10;
                public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
                protected internal int count = 0;
                public event EventHandler? Changed { add { } remove { } }
                public event EventHandler<int>? Counted = delegate { };
                public required string Title { get; set; }
                public T this[int index] { get => throw null!; private set { } }
                public int Count => 0;
                public abstract Task<IReadOnlyList<T>> LoadAsync(int page);
                public virtual async ValueTask<bool> TryAsync<TKey>(TKey key) where TKey : struct { await Task.Yield(); return true; }
                public static Repository<T> operator +(Repository<T> left, Repository<T> right) => left;
                public static explicit operator string(Repository<T> repository) => repository.Title;
                void IDisposable.Dispose() { }
                object IEnumerator.Current => null!;
                private protected virtual void ForDerived() { }
            }
            """;

        Signatures(source).Should().Be(Lf("""
            public abstract partial class Repository<T> : IDisposable where T : class, new()
            {
                public const int MaxRetries = 10;
                public static readonly TimeSpan Timeout;
                protected internal int count;
                public event EventHandler? Changed { add; remove; }
                public event EventHandler<int>? Counted;
                public required string Title { get; set; }
                public T this[int index] { get; private set; }
                public int Count { get; }
                public abstract Task<IReadOnlyList<T>> LoadAsync(int page);
                public virtual async ValueTask<bool> TryAsync<TKey>(TKey key)
                    where TKey : struct;
                public static Repository<T> operator +(Repository<T> left, Repository<T> right);
                public static explicit operator string(Repository<T> repository);
                void IDisposable.Dispose();
                object IEnumerator.Current { get; }
                private protected virtual void ForDerived();
            }

            """));
    }

    [Fact]
    public void Visibility_follows_the_defaults_of_the_language()
    {
        const string source = """
            class InternalByDefault
            {
                void PrivateByDefault() { }
                public void Visible() { }
                class NestedPrivate { }
                public class NestedPublic { }
                protected class NestedProtected { }
                static InternalByDefault() { }
                ~InternalByDefault() { }
                partial void Partial();
            }

            file sealed class FileLocal { public void Run() { } }
            internal struct Explicit { private int _x; public int X => _x; }
            public static class Extensions { public static int Twice(this int value) => value * 2; }
            """;

        Signatures(source).Should().Be(Lf("""
            class InternalByDefault
            {
                public void Visible();
                public class NestedPublic { }
                protected class NestedProtected { }
            }

            internal struct Explicit
            {
                public int X { get; }
            }

            public static class Extensions
            {
                public static int Twice(this int value);
            }

            """));
    }

    [Fact]
    public void With_private_members_everything_is_shown()
    {
        const string source = """
            class Service
            {
                private readonly int _count = 1;
                void Run() { }
                static Service() { }
                ~Service() { }
                class Nested { }
            }

            file class Helper { }
            """;

        Signatures(source, includePrivate: true).Should().Be(Lf("""
            class Service
            {
                private readonly int _count;
                void Run();
                static Service();
                ~Service();
                class Nested { }
            }

            file class Helper { }

            """));
    }

    [Fact]
    public void A_minimal_api_keeps_its_endpoints_without_the_bodies_of_the_handlers()
    {
        const string source = """
            using Microsoft.AspNetCore.Builder;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<IUserStore, UserStore>();
            var app = builder.Build();

            app.MapGet("/users/{id:int}", async (int id, IUserStore store) =>
            {
                var user = await store.FindAsync(id);
                return user is null ? Results.NotFound() : Results.Ok(user);
            }).WithName("GetUser").RequireAuthorization();

            var api = app.MapGroup("/api");
            api.MapPost("/users", (User user, IUserStore store) => store.Add(user));
            api.MapDelete("/users/{id}", Delete);
            app.MapGet("/", () => "Hello");
            app.MapPut("/legacy", delegate (int id) { return id; });

            app.Run();

            static IResult Delete(int id, IUserStore store)
            {
                store.Remove(id);
                return Results.NoContent();
            }

            public record User(int Id, string Name);
            """;

        Signatures(source).Should().Be(Lf("""
            using Microsoft.AspNetCore.Builder;

            app.MapGet("/users/{id:int}", async (int id, IUserStore store) => …).WithName("GetUser").RequireAuthorization();
            var api = app.MapGroup("/api");
            api.MapPost("/users", (User user, IUserStore store) => …);
            api.MapDelete("/users/{id}", Delete);
            app.MapGet("/", () => …);
            app.MapPut("/legacy", delegate (int id) { });
            static IResult Delete(int id, IUserStore store);

            public record User(int Id, string Name);

            """));
    }

    [Fact]
    public void A_file_with_errors_gives_what_could_be_read_with_a_warning()
    {
        const string source = """
            namespace Broken;

            public class Good
            {
                public void Fine(int x) { }
            }

            public class Bad
            {
                public void Missing(int x {
                public int Value { get; set; }
            }

            public class AfterBad
            {
                public string Name { get; }
            }
            """;

        var result = Extractor.Extract("Broken.cs", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content.Should().Contain("public void Fine(int x);").And.Contain("public int Value { get; set; }").And.Contain("public class AfterBad")
            .And.Contain("public string Name { get; }");
    }

    [Fact]
    public void Comments_preprocessor_lines_and_formatting_do_not_change_the_signatures()
    {
        const string compact = "namespace N;public class A{public int Sum(int a,int b){return a+b;}public int X{get;set;}}";
        const string spread = """
            // A comment.
            #nullable enable
            namespace N;

            /// <summary>Docs.</summary>
            public   class A
            {
                #region Math
                public int Sum( int a, /* first */
                                int b )
                {
                    return a + b; // body
                }
                #endregion

                public int X
                {
                    get;
                    set;
                }
            }
            """;

        Signatures(spread).Should().Be(Signatures(compact)).And.Be(Lf("""
            namespace N;

            public class A
            {
                public int Sum(int a, int b);
                public int X { get; set; }
            }

            """));
    }

    [Fact]
    public void Usings_block_namespaces_and_nested_namespaces_are_kept()
    {
        const string source = """
            global using System.Linq;
            using Alias = System.Collections.Generic.Dictionary<string, int>;
            [assembly: InternalsVisibleTo("Tests")]

            namespace Outer
            {
                using System.Text;

                namespace Inner
                {
                    public class A { }
                }

                namespace OnlyPrivate
                {
                    class Hidden { private class Deeper { } }
                }
            }

            namespace Empty
            {
            }
            """;

        Signatures(source).Should().Be(Lf("""
            global using System.Linq;
            using Alias = System.Collections.Generic.Dictionary<string, int>;
            [assembly: InternalsVisibleTo("Tests")]

            namespace Outer
            {
                using System.Text;

                namespace Inner
                {
                    public class A { }
                }

                namespace OnlyPrivate
                {
                    class Hidden { }
                }
            }

            """));
    }

    [Theory]
    [InlineData("// nothing but a comment\n")]
    [InlineData("Console.WriteLine(\"Hello\");\n")]
    [InlineData("")]
    public void A_file_without_declarations_to_show_is_reported_as_empty(string source)
    {
        var result = Extractor.Extract("Program.cs", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeFalse();
        result.Content.Should().BeNull();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureEmpty);
        result.ExtractorId.Should().Be(CSharpSignatureExtractor.ExtractorId);
    }

    [Fact]
    public void Only_cs_files_are_handled()
    {
        Extractor.CanHandle(".cs").Should().BeTrue();
        Extractor.CanHandle(".CS").Should().BeTrue();
        Extractor.CanHandle(".csx").Should().BeFalse();
        Extractor.CanHandle(".razor").Should().BeFalse();
    }

    /// <summary>The expected text with "\n" line ends, whatever the line ends of this file.</summary>
    private static string Lf(string text)
    {
        return text.ReplaceLineEndings("\n");
    }

    private static string Signatures(string source, bool includePrivate = false)
    {
        var result = Extractor.Extract("File.cs", source, new SignatureOptions(includePrivate));
        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().BeNull("the source has no syntax errors");
        result.ExtractorId.Should().Be("csharp-roslyn-v2");
        return result.Content!;
    }
}
