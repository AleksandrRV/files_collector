using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The signatures of JSON and YAML files: a reference corpus (GitHub Actions, docker-compose,
/// Kubernetes, tsconfig.json with comments), shapes merged across array items, value types,
/// YAML structure (block scalars, flow collections, anchors, documents), values never shown,
/// and malformed content that never fails the extraction.
/// </summary>
public sealed class StructuredDataSignatureExtractorTests
{
    private static readonly StructuredDataSignatureExtractor Extractor = new();

    /// <summary>GitHub Actions: triggers, a matrix, steps whose keys differ merge into one item with optional keys, block scalars with "key: value" inside skipped, comments.</summary>
    [Fact]
    public void A_GitHub_Actions_workflow()
    {
        const string source = """
            name: CI

            on:
              push:
                branches: [main, "release/**"]
              pull_request:
              workflow_dispatch:
                inputs:
                  debug:
                    description: Enable debug logging
                    type: boolean
                    default: false

            env:
              DOTNET_NOLOGO: true   # quieter output

            jobs:
              build:
                runs-on: ${{ matrix.os }}
                timeout-minutes: 30
                strategy:
                  fail-fast: false
                  matrix:
                    os: [windows-latest, ubuntu-latest]
                    dotnet: ['10.0.x']
                steps:
                  - uses: actions/checkout@v4
                    with:
                      fetch-depth: 0
                  - name: Setup .NET
                    uses: actions/setup-dotnet@v4
                    with:
                      dotnet-version: ${{ matrix.dotnet }}
                  - name: Test
                    run: |
                      dotnet test --configuration Release
                      echo "key: not a key"   # inside a block scalar
                    env:
                      SECRET_TOKEN: ${{ secrets.TOKEN }}
                  - run: >
                      echo folded
                      text
            """;

        Signatures("ci.yml", source).Should().Be(Lf("""
            name : string
            on {}
              push {}
                branches []
                  [item] : string
              pull_request : null
              workflow_dispatch {}
                inputs {}
                  debug {}
                    description : string
                    type : string
                    default : boolean
            env {}
              DOTNET_NOLOGO : boolean
            jobs {}
              build {}
                runs-on : string
                timeout-minutes : number
                strategy {}
                  fail-fast : boolean
                  matrix {}
                    os []
                      [item] : string
                    dotnet []
                      [item] : string
                steps []
                  [item] {}
                    uses? : string
                    with? {}
                      fetch-depth? : number
                      dotnet-version? : string
                    name? : string
                    run? : string
                    env? {}
                      SECRET_TOKEN : string

            """));
    }

    /// <summary>docker-compose: an anchor merged into services with &lt;&lt;, ports as strings and numbers, environment as a list and as a mapping, flow sequences, an empty mapping.</summary>
    [Fact]
    public void A_docker_compose_file()
    {
        const string source = """
            x-common: &common
              restart: unless-stopped
              logging:
                driver: json-file
                options:
                  max-size: "10m"

            services:
              web:
                <<: *common
                image: "nginx:1.27"
                ports:
                  - "80:80"
                  - 443:443
                depends_on: [api]
                environment:
                  - TZ=UTC
              api:
                <<: *common
                build:
                  context: ./api
                  args:
                    VERSION: 1.2
                environment:
                  DATABASE_URL: postgres://user:password@db:5432/app
                  DEBUG: "false"
                healthcheck:
                  test: ["CMD", "curl", "-f", "http://localhost/health"]
                  interval: 30s
              db:
                image: postgres:16
                volumes:
                  - db-data:/var/lib/postgresql/data

            volumes:
              db-data: {}
            """;

        Signatures("docker-compose.yml", source).Should().Be(Lf("""
            x-common {}
              restart : string
              logging {}
                driver : string
                options {}
                  max-size : string
            services {}
              web {}
                restart : string
                logging {}
                  driver : string
                  options {}
                    max-size : string
                image : string
                ports []
                  [item] : string
                depends_on []
                  [item] : string
                environment []
                  [item] : string
              api {}
                restart : string
                logging {}
                  driver : string
                  options {}
                    max-size : string
                build {}
                  context : string
                  args {}
                    VERSION : number
                environment {}
                  DATABASE_URL : string
                  DEBUG : string
                healthcheck {}
                  test []
                    [item] : string
                  interval : string
              db {}
                image : string
                volumes []
                  [item] : string
            volumes {}
              db-data {}

            """));
    }

    /// <summary>Kubernetes: a Deployment and a Service in one file, sequences at the indentation of their key, a flow mapping, empty documents left out.</summary>
    [Fact]
    public void A_Kubernetes_manifest_with_several_documents()
    {
        const string source = """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
              labels:
                app: web
            spec:
              replicas: 3
              selector:
                matchLabels:
                  app: web
              template:
                metadata:
                  labels:
                    app: web
                spec:
                  containers:
                  - name: web
                    image: nginx:1.27
                    ports:
                    - containerPort: 80
                    resources:
                      limits: {cpu: 500m, memory: 128Mi}
                  - name: sidecar
                    image: busybox
                    args: ["sleep", "3600"]
            ---
            apiVersion: v1
            kind: Service
            metadata:
              name: web
            spec:
              type: ClusterIP
              ports:
              - port: 80
                targetPort: 80
            ---
            # empty document follows
            ---
            """;

        Signatures("k8s.yaml", source).Should().Be(Lf("""
            apiVersion : string
            kind : string
            metadata {}
              name : string
              labels {}
                app : string
            spec {}
              replicas : number
              selector {}
                matchLabels {}
                  app : string
              template {}
                metadata {}
                  labels {}
                    app : string
                spec {}
                  containers []
                    [item] {}
                      name : string
                      image : string
                      ports? []
                        [item] {}
                          containerPort : number
                      resources? {}
                        limits {}
                          cpu : string
                          memory : string
                      args? []
                        [item] : string
            ---
            apiVersion : string
            kind : string
            metadata {}
              name : string
            spec {}
              type : string
              ports []
                [item] {}
                  port : number
                  targetPort : number

            """));
    }

    /// <summary>tsconfig.json: line and block comments (one with braces and quotes), trailing commas, keys with slashes and stars.</summary>
    [Fact]
    public void A_tsconfig_with_comments_and_trailing_commas()
    {
        const string source = """
            {
              // Compiler options
              "compilerOptions": {
                "target": "ES2022",
                "module": "NodeNext", /* inline comment with } and "quotes" */
                "strict": true,
                "paths": {
                  "@app/*": ["src/app/*"],
                },
                "lib": ["dom", "es2022",],
              },
              "include": ["src/**/*", "tests/**/*"],
              "exclude": ["node_modules"],
            }
            """;

        Signatures("tsconfig.json", source).Should().Be(Lf("""
            compilerOptions {}
              target : string
              module : string
              strict : boolean
              paths {}
                @app/* []
                  [item] : string
              lib []
                [item] : string
            include []
              [item] : string
            exclude []
              [item] : string

            """));
    }

    [Fact]
    public void Items_of_an_array_merge_into_one_shape_with_optional_keys_and_union_types()
    {
        const string source = """
            [
              {"id": 1, "name": "a", "tags": ["x"], "owner": {"id": 7}},
              {"id": 2, "name": null, "tags": [], "extra": true},
              {"id": 3.5, "name": "c", "owner": null, "nested": [[1, "two"]]}
            ]
            """;

        Signatures("data.json", source).Should().Be(Lf("""
            [item] {}
              id : number
              name : string | null
              tags? []
                [item] : string
              owner? {} | null
                id : number
              extra? : boolean
              nested? []
                [item] []
                  [item] : string | number

            """));
    }

    [Fact]
    public void Values_are_never_shown()
    {
        const string json = """{"token": "secret-value", "password": "hunter2", "port": 5432, "list": ["secret-item"]}""";
        const string yaml = "token: secret-value\npassword: 'hunter2'\nlist: [secret-item]\nblock: |\n  secret-block\n";

        var outlines = Signatures("settings.json", json) + Signatures("settings.yaml", yaml);

        outlines.Should().NotContain("secret").And.NotContain("hunter2").And.NotContain("5432");
        outlines.Should().Contain("token : string").And.Contain("password : string");
    }

    [Fact]
    public void Json_keys_are_decoded_and_quoted_only_when_ambiguous()
    {
        const string source = """
            {
              "^.+\\.tsx?$": "ts-jest",
              "build\\cytoscape.js": {},
              "caf\u00e9": 1,
              "line\nbreak": 2,
              " padded ": 3,
              "": 4,
              "[item]": 5,
              "a : b": 6,
              "@app/*": 7
            }
            """;

        Signatures("keys.json", source).Should().Be(Lf("""
            ^.+\.tsx?$ : string
            build\cytoscape.js {}
            café : number
            "line\nbreak" : number
            " padded " : number
            "" : number
            "[item]" : number
            "a : b" : number
            @app/* : number

            """));
    }

    [Fact]
    public void Json5_and_jsonc_are_read_without_warnings()
    {
        const string source = """
            // JSON5
            {
              unquoted: 'single quotes',
              hex: 0xFF, positive: +1, leading: .5, infinite: -Infinity, notNumber: NaN,
              trailing: [1, 2,],
              /* block */ "last": true,
            }
            """;

        Signatures("config.json5", source).Should().Be(Lf("""
            unquoted : string
            hex : number
            positive : number
            leading : number
            infinite : number
            notNumber : number
            trailing []
              [item] : number
            last : boolean

            """));
        Extractor.Extract("settings.jsonc", "{ /* c */ \"a\": 1, }", SignatureOptions.Default).ErrorCode.Should().BeNull();
    }

    [Theory]
    [InlineData("{}", "{}\n")]
    [InlineData("[]", "[]\n")]
    [InlineData("\"just a string\"", "(root) : string\n")]
    [InlineData("42", "(root) : number\n")]
    [InlineData("[1, \"a\", null]", "[item] : string | number | null\n")]
    public void Roots_of_every_kind_are_outlined(string source, string expected)
    {
        Signatures("root.json", source).Should().Be(expected);
    }

    [Fact]
    public void An_object_with_many_keys_shows_the_first_ones_and_the_shape_of_the_rest()
    {
        var source = "{" + string.Join(",", Enumerable.Range(0, 150).Select(index => $"\"node_modules/p{index}\": {{\"version\": \"1.0\"{(index % 2 == 0 ? ", \"dev\": true" : string.Empty)}}}")) + "}";

        var lines = Signatures("package-lock.json", source).Split('\n');

        lines.Should().Contain("node_modules/p99 {}").And.NotContain("node_modules/p100 {}");
        lines.Should().ContainInOrder("[50 more keys] {}", "  version : string", "  dev? : boolean");
    }

    [Fact]
    public void Yaml_scalars_get_the_yaml_1_2_core_types()
    {
        const string source = """
            nulls: [~, null, Null, NULL, ]
            empty:
            booleans: [true, True, FALSE]
            numbers: [1, -2, +3, 0o17, 0x1F, 1.5, .5, 1e3, -.inf, .NaN]
            strings: [yes, no, on, off, 1_000, 0b101, 12:30, 2024-01-01, "1", '2', abc]
            tagged: [!!str 123, !!int "3", !Ref value, !!bool "yes"]
            block_tag: !!str 123
            custom_tag: !Ref 5
            """;

        Signatures("types.yaml", source).Should().Be(Lf("""
            nulls []
              [item] : null
            empty : null
            booleans []
              [item] : boolean
            numbers []
              [item] : number
            strings []
              [item] : string
            tagged []
              [item] : string | number | boolean
            block_tag : string
            custom_tag : string

            """));
    }

    [Fact]
    public void Yaml_strings_comments_and_block_scalars_hide_nothing_and_add_nothing()
    {
        const string source = """
            url: http://example.com:8080/path # a comment: with a colon
            quoted: "value # not a comment: not a key"
            single: 'it''s: fine'
            multi: "a quoted string
              over: two lines"
            plain: a plain
              scalar over: lines
            literal: |
              key: not a key
              - not an item
            folded: >-
              folded text
            "quoted key": 1
            'single key': 2
            last: true
            """;

        var result = Extractor.Extract("strings.yaml", source, SignatureOptions.Default);

        result.Content.Should().Be(Lf("""
            url : string
            quoted : string
            single : string
            multi : string
            plain : string
            literal : string
            folded : string
            quoted key : number
            single key : number
            last : boolean

            """));
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning, "\"scalar over: lines\" puts a key inside a plain scalar");
    }

    [Fact]
    public void Yaml_flow_collections_are_read_also_across_lines()
    {
        const string source = """
            inline: {cpu: 500m, memory: 128Mi, nested: {deep: [1, 2]}}
            list: [a, "b, c", {name: x}, [1]]
            pairs: [key: value, other: 1]
            spread: [
              one,   # a comment
              two,
            ]
            empty: {}
            """;

        Signatures("flow.yaml", source).Should().Be(Lf("""
            inline {}
              cpu : string
              memory : string
              nested {}
                deep []
                  [item] : number
            list []
              [item] {} | [] | string
                name : string
                [item] : number
            pairs []
              [item] {}
                key? : string
                other? : number
            spread []
              [item] : string
            empty {}

            """));
    }

    [Fact]
    public void Yaml_anchors_aliases_and_merge_keys_are_resolved()
    {
        const string source = """
            defaults: &defaults
              adapter: postgres
              host: localhost
            extra: &extra
              pool: 5
            development:
              <<: *defaults
              database: dev
            test:
              <<: [*defaults, *extra]
              host: 5432
            own:
              host: 5432
              <<: *defaults
            list: &items [a, b]
            copy: *items
            scalar: &name value
            again: *name
            """;

        Signatures("database.yml", source).Should().Be(Lf("""
            defaults {}
              adapter : string
              host : string
            extra {}
              pool : number
            development {}
              adapter : string
              host : string
              database : string
            test {}
              adapter : string
              host : number
              pool : number
            own {}
              host : number
              adapter : string
            list []
              [item] : string
            copy []
              [item] : string
            scalar : string
            again : string

            """));
    }

    [Fact]
    public void Yaml_sequences_nest_in_every_layout()
    {
        const string source = """
            compact:
            - a
            - b
            indented:
              - name: x
                value: 1
              -
                name: y
              - - nested
                - list
            after: true
            """;

        Signatures("layout.yaml", source).Should().Be(Lf("""
            compact []
              [item] : string
            indented []
              [item] {} | []
                name : string
                value? : number
                [item] : string
            after : boolean

            """));
    }

    [Fact]
    public void Yaml_complex_keys_take_their_values_from_the_colon_line()
    {
        const string source = """
            a: 1
            ? long_key
            : nested:
                x: 1
            ? other
            b: 2
            ? [x, y]
            : 3
            top:
              ? inner
              : value
              after: 1
            """;

        Signatures("complex.yaml", source).Should().Be(Lf("""
            a : number
            long_key {}
              nested {}
                x : number
            other : null
            b : number
            "[x, y]" : number
            top {}
              inner : string
              after : number

            """));
    }

    [Fact]
    public void Yaml_documents_are_separated_and_directives_skipped()
    {
        const string source = """
            %YAML 1.2
            ---
            kind: A
            ...
            --- {kind: B, flow: true}
            --- |
              a literal document
            ---
            # only a comment
            """;

        Signatures("docs.yaml", source).Should().Be(Lf("""
            kind : string
            ---
            kind : string
            flow : boolean
            ---
            (root) : string

            """));
    }

    [Fact]
    public void The_outline_does_not_depend_on_line_endings_or_a_bom()
    {
        const string yaml = "a:\n  b: 1\n  c:\n  - x\n";
        const string json = "{\n  \"a\": {\n    \"b\": 1\n  }\n}\n";

        foreach (var (path, source) in new[] { ("f.yaml", yaml), ("f.json", json) })
        {
            var lf = Signatures(path, source);
            Signatures(path, source.Replace("\n", "\r\n", StringComparison.Ordinal)).Should().Be(lf);
            Signatures(path, source.Replace("\n", "\r", StringComparison.Ordinal)).Should().Be(lf);
            Signatures(path, "\uFEFF" + source).Should().Be(lf);
        }
    }

    [Theory]
    [InlineData("broken.json", "{\n  \"a\": 1\n  \"b\": [1, 2,\n  \"c\": \"unterminated\n}\n", "a : number")]
    [InlineData("broken.json", "{\"a\": 1} {\"b\": 2}", "a? : number")]
    [InlineData("broken.json", "{\"a\": tru}", "a : string")]
    [InlineData("broken.json", "{\"a\": 1 \"b\": 2}", "b : number")]
    [InlineData("broken.json", "{\"a\": [1, 2", "a []")]
    [InlineData("broken.json", "{\"a\": \"open\n}", "a : string")]
    [InlineData("broken.yaml", "a: 1\nb:\n  c: 2\n    d: 3\ne: \"unterminated\nf: 4\n", "f : number")]
    [InlineData("broken.yaml", "a: [1, 2\nb: 3\n", "a []")]
    [InlineData("broken.yaml", "a: *missing\n", "a : alias")]
    [InlineData("broken.yaml", "To: Til:\n", "To : string")]
    [InlineData("broken.yaml", "a:\n\tb: 1\n", "a")]
    public void Malformed_content_is_outlined_as_far_as_it_can_be_read_with_a_warning(string path, string source, string expectedLine)
    {
        var result = Extractor.Extract(path, source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content!.Split('\n').Should().Contain(line => line.StartsWith(expectedLine, StringComparison.Ordinal));
    }

    [Fact]
    public void Random_damage_to_the_corpus_never_fails_the_extraction()
    {
        var sources = new[]
        {
            ("f.json", "{\"a\": [1, {\"b\": null}], /* c */ \"d\": {\"e\": \"f\",},}"),
            ("f.yaml", "a: &x\n  b: [1, {c: d}]\n  e: |\n    text\nf:\n- <<: *x\n  g: 'h'\n---\ni: \"j\"\n"),
        };
        const string noise = "{}[]:,'\"\\#-?&*!|>\n\r\t /";
        var random = new Random(18);
        for (var round = 0; round < 600; round++)
        {
            var (path, source) = sources[round % sources.Length];
            var text = source.ToCharArray().ToList();
            for (var edit = 0; edit < 1 + random.Next(12) && text.Count > 0; edit++)
            {
                var at = random.Next(text.Count);
                switch (random.Next(4))
                {
                    case 0: text.RemoveAt(at); break;
                    case 1: text.Insert(at, noise[random.Next(noise.Length)]); break;
                    case 2: text[at] = noise[random.Next(noise.Length)]; break;
                    default: text.RemoveRange(at, text.Count - at); break;
                }
            }

            var damaged = new string([.. text]);
            var result = Extractor.Extract(path, damaged, SignatureOptions.Default);

            result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed, "round {0} must not fail:\n{1}", round, damaged);
            (result.IsSuccessful ? result.Content : "x").Should().NotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData("deep-arrays.json")]
    [InlineData("deep-objects.json")]
    [InlineData("deep-flow.yaml")]
    [InlineData("deep-indentation.yaml")]
    [InlineData("deep-dashes.yaml")]
    [InlineData("many-keys.json")]
    [InlineData("big-array.json")]
    [InlineData("billion-laughs.yaml")]
    [InlineData("merge-chain.yaml")]
    public void Pathological_input_neither_overflows_the_stack_nor_grows_without_bound(string kind)
    {
        var source = kind switch
        {
            "deep-arrays.json" => new string('[', 100_000),
            "deep-objects.json" => string.Concat(Enumerable.Repeat("{\"a\":", 50_000)),
            "deep-flow.yaml" => "a: " + new string('{', 100_000),
            "deep-indentation.yaml" => string.Concat(Enumerable.Range(0, 3_000).Select(index => new string(' ', index) + "a:\n")),
            "deep-dashes.yaml" => string.Concat(Enumerable.Repeat("- ", 50_000)) + "x\n",
            "many-keys.json" => "{" + string.Join(",", Enumerable.Range(0, 100_000).Select(index => $"\"k{index}\":{index}")) + "}",
            "big-array.json" => "[" + string.Join(",", Enumerable.Range(0, 50_000).Select(index => $"{{\"id\":{index},\"k{index % 20}\":true}}")) + "]",
            "billion-laughs.yaml" => "a: &a [lol, lol, lol, lol, lol, lol, lol, lol, lol]\n" +
                string.Concat(Enumerable.Range(1, 20).Select(level => $"l{level}: &l{level} [{string.Join(", ", Enumerable.Repeat(level == 1 ? "*a" : $"*l{level - 1}", 9))}]\n")),
            _ => "b0: &b0 {x: 1}\n" + string.Concat(Enumerable.Range(1, 3_000).Select(index => $"b{index}: &b{index}\n  <<: *b{index - 1}\n  y{index}: 1\n"))
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = Extractor.Extract(kind, source, SignatureOptions.Default);

        result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed);
        watch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(5)));
        (result.Content?.Length ?? 0).Should().BeLessThan(2_000_000, "an outline is bounded");
        if (kind == "merge-chain.yaml")
        {
            // Copies of anchors grow quadratically along the chain: past the budget, aliases
            // stay unresolved and the outline says it may be incomplete.
            result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        }
    }

    [Theory]
    [InlineData("empty.json", "")]
    [InlineData("comments.json", "// nothing\n/* at all */\n")]
    [InlineData("empty.yaml", "")]
    [InlineData("comments.yaml", "# nothing\n---\n# at all\n...\n")]
    public void A_file_without_a_value_is_empty(string path, string source)
    {
        var result = Extractor.Extract(path, source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeFalse();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureEmpty);
    }

    [Theory]
    [InlineData(".json", true)]
    [InlineData(".jsonc", true)]
    [InlineData(".json5", true)]
    [InlineData(".yaml", true)]
    [InlineData(".YML", true)]
    [InlineData(".xml", false)]
    [InlineData(".toml", false)]
    public void Handles_the_data_extensions(string extension, bool handled)
    {
        Extractor.CanHandle(extension).Should().Be(handled);
    }

    private static string Lf(string text)
    {
        return text.ReplaceLineEndings("\n");
    }

    private static string Signatures(string path, string source)
    {
        var result = Extractor.Extract(path, source, SignatureOptions.Default);
        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().BeNull("the source has no syntax errors");
        result.Language.Should().Be("text", "the outline is no longer JSON or YAML");
        result.ExtractorId.Should().Be(path.EndsWith(".json", StringComparison.Ordinal) || path.EndsWith(".json5", StringComparison.Ordinal) ? "json-structure-v2" : "yaml-structure-v2");
        return result.Content!;
    }
}
