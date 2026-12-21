using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The signatures of Python files: a reference corpus (the audit, a module formatted by black,
/// Django, FastAPI), the lexer (strings, f-strings, comments, line continuations), blocks by
/// indentation, the private-members option, values, and malformed code that never fails the
/// extraction.
/// </summary>
public sealed class PythonSignatureExtractorTests
{
    private static readonly PythonSignatureExtractor Extractor = new();

    /// <summary>The audit: a multi-line import, __init__, two methods named get in different classes, a nested helper, a multi-line def, a def in a string.</summary>
    [Fact]
    public void The_cases_of_the_audit_are_fixed()
    {
        const string source = """
            from typing import (
                Any,
                Optional,
            )


            class Service:
                def __init__(self, repo: "Repo") -> None:
                    self.repo = repo

                def get(self, user_id: int) -> dict:
                    def helper(x):
                        return x
                    return helper(self.repo.find(user_id))


            class Other:
                def get(self, user_id: int) -> dict:
                    return {}


            def create_user(
                name: str,
                email: str,
                *,
                active: bool = True,
            ) -> "User":
                pattern = "def fake(x): pass"
                return User(name, email)
            """;

        Signatures("audit.py", source).Should().Be(Lf("""
            from typing import Any, Optional

            class Service:
                def __init__(self, repo: "Repo") -> None: ...
                def get(self, user_id: int) -> dict: ...

            class Other:
                def get(self, user_id: int) -> dict: ...

            def create_user(name: str, email: str, *, active: bool = True) -> "User": ...

            """));
    }

    /// <summary>A module formatted by black: parenthesized imports, multi-line signatures with magic trailing commas, TYPE_CHECKING imports, a dataclass, a protocol, f-strings with format specs; private names left out.</summary>
    [Fact]
    public void A_module_formatted_by_black()
    {
        const string source = """"
            """Order service."""

            from __future__ import annotations
            import logging
            from dataclasses import dataclass, field
            from typing import (
                TYPE_CHECKING,
                Iterable,
                Optional,
                Protocol,
                Sequence,
                TypeVar,
                Generic,
                Callable,
                Awaitable,
            )

            if TYPE_CHECKING:
                from .repository import OrderRepository
            logger = logging.getLogger(__name__)
            T = TypeVar("T")
            MAX_ITEMS = 100
            _cache: dict[int, "Order"] = {}


            class Notifier(Protocol):
                def notify(self, order_id: int, message: str) -> None: ...
            @dataclass(frozen=True)
            class Order:
                id: int
                customer: str
                items: list[str] = field(default_factory=list)
                total: float = 0.0

                def with_item(self, item: str) -> "Order":
                    return Order(self.id, self.customer, [*self.items, item], self.total)


            class OrderService(Generic[T]):
                def __init__(
                    self,
                    repository: OrderRepository,
                    notifier: Notifier,
                    *,
                    retries: int = 3,
                    timeout: float = 2.5,
                ) -> None:
                    self._repository = repository
                    self._notifier = notifier

                async def place_order(
                    self,
                    customer: str,
                    items: Sequence[str],
                    on_done: Optional[Callable[[Order], Awaitable[None]]] = None,
                ) -> Order:
                    def validate(values):
                        return [v for v in values if v]

                    order = Order(id=self._next_id(), customer=customer, items=validate(items))
                    logger.info(f"placed {order.id=} for {customer!r}: {', '.join(items):>{20}}")
                    return order

                def find(self, order_id: int) -> Optional[Order]:
                    return self._repository.get(order_id)

                def _next_id(self) -> int:
                    return len(_cache) + 1


            def summarize(
                orders: Iterable[Order],
                currency: str = "EUR",
                formatter: Callable[[float], str] = lambda value: f"{value:.2f}",
            ) -> str:
                return ", ".join(formatter(o.total) for o in orders)
            """";

        Signatures("service.py", source).Should().Be(Lf("""
            from __future__ import annotations
            import logging
            from dataclasses import dataclass, field
            from typing import (
                TYPE_CHECKING,
                Iterable,
                Optional,
                Protocol,
                Sequence,
                TypeVar,
                Generic,
                Callable,
                Awaitable,
            )

            if TYPE_CHECKING:
                from .repository import OrderRepository

            logger = logging.getLogger(__name__)
            T = TypeVar("T")
            MAX_ITEMS = 100

            class Notifier(Protocol):
                def notify(self, order_id: int, message: str) -> None: ...

            @dataclass(frozen=True)
            class Order:
                id: int
                customer: str
                items: list[str] = field(default_factory=list)
                total: float = 0.0
                def with_item(self, item: str) -> "Order": ...

            class OrderService(Generic[T]):
                def __init__(
                    self,
                    repository: OrderRepository,
                    notifier: Notifier,
                    *,
                    retries: int = 3,
                    timeout: float = 2.5,
                ) -> None: ...

                async def place_order(
                    self,
                    customer: str,
                    items: Sequence[str],
                    on_done: Optional[Callable[[Order], Awaitable[None]]] = None,
                ) -> Order: ...

                def find(self, order_id: int) -> Optional[Order]: ...

            def summarize(
                orders: Iterable[Order],
                currency: str = "EUR",
                formatter: Callable[[float], str] = lambda value: f"{value:.2f}",
            ) -> str: ...

            """));
    }

    /// <summary>Django: model fields (relations keep their target), nested Status and Meta classes, a property, a method importing inside its body; private members left out.</summary>
    [Fact]
    public void A_Django_model()
    {
        const string source = """"
            from django.conf import settings
            from django.db import models
            from django.utils.translation import gettext_lazy as _


            class Article(models.Model):
                """A published article."""

                class Status(models.TextChoices):
                    DRAFT = "draft", _("Draft")
                    PUBLISHED = "published", _("Published")

                title = models.CharField(max_length=200)
                slug = models.SlugField(unique=True)
                author = models.ForeignKey(settings.AUTH_USER_MODEL, on_delete=models.CASCADE, related_name="articles")
                status = models.CharField(max_length=10, choices=Status.choices, default=Status.DRAFT)
                created = models.DateTimeField(auto_now_add=True)
                _cache = None

                class Meta:
                    ordering = ["-created"]
                    verbose_name = _("article")

                def __str__(self) -> str:
                    return self.title

                @property
                def is_published(self) -> bool:
                    return self.status == self.Status.PUBLISHED

                def get_absolute_url(self):
                    from django.urls import reverse
                    return reverse("article-detail", kwargs={"slug": self.slug})

                def _private_helper(self):
                    pass
            """";

        Signatures("models.py", source).Should().Be(Lf("""
            from django.conf import settings
            from django.db import models
            from django.utils.translation import gettext_lazy as _

            class Article(models.Model):
                class Status(models.TextChoices):
                    DRAFT = "draft", _("Draft")
                    PUBLISHED = "published", _("Published")

                title = models.CharField(max_length=200)
                slug = models.SlugField(unique=True)
                author = models.ForeignKey(settings.AUTH_USER_MODEL, ...)
                status = models.CharField(...)
                created = models.DateTimeField(auto_now_add=True)

                class Meta:
                    ordering = ["-created"]
                    verbose_name = _("article")

                def __str__(self) -> str: ...

                @property
                def is_published(self) -> bool: ...

                def get_absolute_url(self): ...

            """));
    }

    /// <summary>FastAPI: the app, a pydantic model, routes with their path kept in long decorators, an async dependency, a long signature split by parameter; the __main__ block left out.</summary>
    [Fact]
    public void A_FastAPI_application()
    {
        const string source = """
            from typing import Annotated

            from fastapi import Depends, FastAPI, HTTPException, Query
            from pydantic import BaseModel, Field

            app = FastAPI(title="Items API", version="1.0.0")


            class Item(BaseModel):
                name: str
                price: float = Field(gt=0, description="The price of the item, which must be greater than zero")
                tags: list[str] = []


            async def get_db():
                db = SessionLocal()
                try:
                    yield db
                finally:
                    db.close()


            @app.get("/items/{item_id}", response_model=Item, status_code=200, summary="Read an item by its identifier")
            async def read_item(item_id: int, q: Annotated[str | None, Query(max_length=50)] = None, db=Depends(get_db)) -> Item:
                item = db.get(item_id)
                if item is None:
                    raise HTTPException(status_code=404, detail=f"Item {item_id!r} not found: {q:>{10}}")
                return item


            @app.post("/items/")
            def create_item(item: Item) -> Item:
                return item


            if __name__ == "__main__":
                import uvicorn

                uvicorn.run(app, host="0.0.0.0", port=8000)
            """;

        Signatures("main.py", source).Should().Be(Lf("""
            from typing import Annotated
            from fastapi import Depends, FastAPI, HTTPException, Query
            from pydantic import BaseModel, Field

            app = FastAPI(title="Items API", version="1.0.0")

            class Item(BaseModel):
                name: str
                price: float = Field(...)
                tags: list[str] = []

            async def get_db(): ...

            @app.get("/items/{item_id}", ...)
            async def read_item(
                item_id: int,
                q: Annotated[str | None, Query(max_length=50)] = None,
                db=Depends(get_db),
            ) -> Item: ...

            @app.post("/items/")
            def create_item(item: Item) -> Item: ...

            """));
    }

    [Fact]
    public void Code_inside_strings_and_comments_is_never_taken_for_declarations()
    {
        const string source = """"
            # def commented(): pass
            """Docstring with def fake(): and class Fake: inside."""
            query = f"select {table!r} -- {'{'} def not_a_function(): {x:'^10}"
            nested = f"{f'{x["key"]}'}"
            raw = rb'\d+ "quoted" \' def nope'
            regex = rf'\{{[{name}]*\}}'
            brace = rf"\{{"
            named = f"\N{EM DASH} {value}"
            label = f"{row["#"]} items"
            cont = "abc" \
                "def"
            block = """
            def inside_a_string():
                pass
            """
            def visible(): ...
            """";

        Signatures("strings.py", source).Should().Be(Lf("""
            query = f"select {table!r} -- {'{'} def not_a_function(): {x:'^10}"
            nested = f"{f'{x["key"]}'}"
            raw = rb'\d+ "quoted" \' def nope'
            regex = rf'\{{[{name}]*\}}'
            brace = rf"\{{"
            named = f"\N{EM DASH} {value}"
            label = f"{row["#"]} items"
            cont = "abc" "def"
            block = "..."
            def visible(): ...

            """));
    }

    [Fact]
    public void Function_bodies_are_never_read()
    {
        const string source = """
            def outer(a, b=lambda: 0, *args, c: int = 5, **kwargs):
                class Inner:
                    def method(self): ...
                def inner(): ...
                value = 1
                import os
                return Inner


            async def run():
                if True:
                    def deeper(): ...
            """;

        Signatures("bodies.py", source).Should().Be(Lf("""
            def outer(a, b=lambda: 0, *args, c: int = 5, **kwargs): ...
            async def run(): ...

            """));
    }

    [Fact]
    public void Methods_are_nested_in_their_class_with_decorators_and_dunders()
    {
        const string source = """"
            @dataclass(frozen=True)
            class Point(Generic[T], metaclass=ABCMeta):
                x: int
                y: int = 0

                @overload
                def scale(self, k: int) -> Point: ...
                @overload
                def scale(self, k: float) -> Point: ...
                def scale(self, k): return Point(self.x * k, self.y * k)

                @staticmethod
                def origin() -> "Point":
                    return Point(0, 0)

                @property
                def norm(self) -> float:
                    return 0.0

                @norm.setter
                def norm(self, value: float) -> None: ...

                def __repr__(self): return f"Point({self.x}, {self.y})"
                def __private(self): ...


            class Empty: pass
            class Docstring:
                """Only a docstring."""
            def generic[T: (int, str)](value: T) -> T: return value
            type Pair[K] = tuple[K, K]
            """";

        Signatures("point.py", source).Should().Be(Lf("""
            @dataclass(frozen=True)
            class Point(Generic[T], metaclass=ABCMeta):
                x: int
                y: int = 0

                @overload
                def scale(self, k: int) -> Point: ...

                @overload
                def scale(self, k: float) -> Point: ...

                def scale(self, k): ...

                @staticmethod
                def origin() -> "Point": ...

                @property
                def norm(self) -> float: ...

                @norm.setter
                def norm(self, value: float) -> None: ...

                def __repr__(self): ...

            class Empty: ...
            class Docstring: ...
            def generic[T: (int, str)](value: T) -> T: ...
            type Pair[K] = tuple[K, K]

            """));
    }

    [Fact]
    public void Conditional_imports_and_definitions_keep_their_blocks()
    {
        const string source = """
            try:
                import ujson as json
            except ImportError:
                import json

            if TYPE_CHECKING:
                from collections.abc import Iterator
            elif sys.version_info >= (3, 12):
                pass
            else:
                from typing import Iterator

            if sys.platform == "win32":
                print("windows")

            class Compat:
                if PY2:
                    def text(self): ...

            if __name__ == "__main__":
                import uvicorn
                uvicorn.run(app)
            """;

        Signatures("compat.py", source).Should().Be(Lf("""
            try:
                import ujson as json
            except ImportError:
                import json

            if TYPE_CHECKING:
                from collections.abc import Iterator
            elif sys.version_info >= (3, 12):
                ...
            else:
                from typing import Iterator

            class Compat:
                if PY2:
                    def text(self): ...

            """));
    }

    [Fact]
    public void Private_names_are_shown_only_with_the_option()
    {
        const string source = """
            _registry = {}
            PUBLIC = 1
            __all__ = ["Account"]

            def _helper(): ...

            class _Internal: ...

            class Account:
                _balance = 0
                def __init__(self): ...
                def deposit(self, amount): ...
                def _audit(self): ...
                def __mangled(self): ...
            """;

        Signatures("account.py", source).Should().Be(Lf("""
            PUBLIC = 1
            __all__ = ["Account"]

            class Account:
                def __init__(self): ...
                def deposit(self, amount): ...

            """));
        Signatures("account.py", source, includePrivate: true).Should().Be(Lf("""
            _registry = {}
            PUBLIC = 1
            __all__ = ["Account"]
            def _helper(): ...
            class _Internal: ...

            class Account:
                _balance = 0
                def __init__(self): ...
                def deposit(self, amount): ...
                def _audit(self): ...
                def __mangled(self): ...

            """));
    }

    [Fact]
    public void Values_and_defaults_are_summed_up()
    {
        const string source = """"
            DEFAULT = {"a": 1, "b": [1, 2, 3]}
            URLS = [path("", views.index, name="index"), path("about/", views.about, name="about")]
            CONFIG = os.environ.get("CONFIG_PATH_THAT_IS_RATHER_LONG", "/etc/app/config.toml").strip()
            owner = models.ForeignKey(settings.AUTH_USER_MODEL, on_delete=models.CASCADE, related_name="items")
            handler = lambda event, context: process(event, context, retries=3, timeout=30, verbose=True)
            x, y = 1, 2
            a = b = 0
            path = sys.path[0]
            sys.path.append("x")
            counter += 1
            obj.attr = 5
            items[0] = 1
            items[key] = 1
            proxy = ProxyLookup(lambda self, *args: self.call(*args, verbose=True, retries=3))
            pem = lambda line, spam={"-----BEGIN-----": True}: not spam.get(line)
            SINGLE = (1,)
            PAIR = (
                1,
                2,
            )
            WORDS = """alpha
            beta""".split()
            def load(path: str = os.path.join(os.path.dirname(__file__), "data", "points.json")) -> list: ...
            """";

        Signatures("values.py", source).Should().Be(Lf("""
            DEFAULT = {"a": 1, "b": [1, 2, 3]}
            URLS = [...]
            CONFIG = ...
            owner = models.ForeignKey(settings.AUTH_USER_MODEL, ...)
            handler = lambda event, context: ...
            x, y = 1, 2
            a = b = 0
            path = sys.path[0]
            proxy = ProxyLookup(...)
            pem = lambda line, spam={"-----BEGIN-----": True}: ...
            SINGLE = (1,)
            PAIR = (1, 2)
            WORDS = "...".split()
            def load(path: str = os.path.join(os.path.dirname(__file__), ...)) -> list: ...

            """));
    }

    [Fact]
    public void Long_lines_are_split_as_black_splits_them()
    {
        const string source = """
            from typing import Any, Awaitable, Callable, Dict, Iterable, List, Mapping, Optional, Sequence, Tuple, Union
            def handler(request: Request, response: Response, *, timeout: float = 30.0, retries: int = 3, verbose: bool = False) -> Result: ...
            @router.get("/users/{user_id}/orders/{order_id}", response_model=Order, status_code=200, tags=["orders"], summary="Read one order")
            def read(user_id: int, order_id: int) -> Order: ...
            """;

        Signatures("long.py", source).Should().Be(Lf("""
            from typing import (
                Any,
                Awaitable,
                Callable,
                Dict,
                Iterable,
                List,
                Mapping,
                Optional,
                Sequence,
                Tuple,
                Union,
            )

            def handler(
                request: Request,
                response: Response,
                *,
                timeout: float = 30.0,
                retries: int = 3,
                verbose: bool = False,
            ) -> Result: ...

            @router.get("/users/{user_id}/orders/{order_id}", ...)
            def read(user_id: int, order_id: int) -> Order: ...

            """));
    }

    [Fact]
    public void Imports_of_every_form_are_kept()
    {
        const string source = """
            from __future__ import annotations
            import os, sys
            import xml.etree.ElementTree as ET
            from . import (sibling)
            from ..pkg.mod import *
            from .models import (
                User,  # the user
                Group as G,
            )
            from x import a, \
                b
            """;

        Signatures("imports.py", source).Should().Be(Lf("""
            from __future__ import annotations
            import os, sys
            import xml.etree.ElementTree as ET
            from . import sibling
            from ..pkg.mod import *
            from .models import User, Group as G
            from x import a, b

            """));
    }

    [Fact]
    public void The_outline_does_not_depend_on_line_endings_tabs_or_a_bom()
    {
        const string source = "#!/usr/bin/env python3\nimport os\n\nclass A:\n    def m(self, a):\n        pass\n    def n(self): ...\n";

        var lf = Signatures("tool.py", source);

        Signatures("tool.py", source.Replace("\n", "\r\n", StringComparison.Ordinal)).Should().Be(lf);
        Signatures("tool.py", source.Replace("\n", "\r", StringComparison.Ordinal)).Should().Be(lf);
        Signatures("tool.py", source.Replace("    ", "\t", StringComparison.Ordinal)).Should().Be(lf);
        Signatures("tool.py", "\uFEFF" + source).Should().Be(lf);
        Signatures("tool.py", "\uFEFF" + source[(source.IndexOf('\n', StringComparison.Ordinal) + 1)..]).Should().Be(lf);
        // A tab and eight spaces are the same indentation.
        Signatures("tool.py", "import os\n\nclass A:\n\tdef m(self, a):\n\t\tpass\n        def n(self): ...\n").Should().Be(lf);
        lf.Should().Be(Lf("""
            import os

            class A:
                def m(self, a): ...
                def n(self): ...

            """));
    }

    [Fact]
    public void Malformed_code_is_outlined_as_far_as_it_can_be_read_with_a_warning()
    {
        const string source = """
            def ok(a, b):
                return foo(a,
                    b

            class Later:
                def method(self, x: int) -> None:
                    s = "unterminated
                    pass

            def after():
                pass
            """;

        var result = Extractor.Extract("broken.py", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content.Should().Be(Lf("""
            def ok(a, b): ...

            class Later:
                def method(self, x: int) -> None: ...

            def after(): ...

            """));
    }

    [Theory]
    [InlineData("def a(): ...\ns = 'unterminated\ndef b(): ...\n")]
    [InlineData("def a(): ...\ns = '''unterminated\ndef b(): ...\n")]
    [InlineData("def a(): ...\ns = f'{unclosed\ndef b(): ...\n")]
    [InlineData("def a(): ...\nx = ))]\ndef b(): ...\n")]
    public void An_unterminated_string_or_a_stray_bracket_gives_a_warning(string source)
    {
        var result = Extractor.Extract("file.py", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content.Should().StartWith("def a(): ...");
    }

    [Fact]
    public void Random_damage_to_the_corpus_never_fails_the_extraction()
    {
        var sources = CorpusSources().ToArray();
        const string noise = "()[]{}'\"\\#:@=,.\n\r\t fFrRbB";
        var random = new Random(17);
        for (var round = 0; round < 400; round++)
        {
            var text = sources[random.Next(sources.Length)].ToCharArray().ToList();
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
            var result = Extractor.Extract("file.py", damaged, new SignatureOptions(round % 2 == 0));

            result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed, "round {0} must not fail:\n{1}", round, damaged);
            (result.IsSuccessful ? result.Content : "x").Should().NotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData("deep-brackets")]
    [InlineData("deep-fstrings")]
    [InlineData("deep-format-specs")]
    [InlineData("deep-classes")]
    [InlineData("deep-ifs")]
    [InlineData("long-list")]
    [InlineData("long-signature")]
    [InlineData("long-string")]
    [InlineData("many-lambdas")]
    public void Pathological_input_neither_overflows_the_stack_nor_takes_long(string kind)
    {
        var source = kind switch
        {
            "deep-brackets" => new string('(', 100_000),
            "deep-fstrings" => string.Concat(Enumerable.Repeat("f'{", 50_000)),
            "deep-format-specs" => "x = f'{a:" + string.Concat(Enumerable.Repeat("{b:", 50_000)),
            "deep-classes" => string.Concat(Enumerable.Range(0, 5_000).Select(index => new string(' ', index) + $"class C{index}:\n")),
            "deep-ifs" => string.Concat(Enumerable.Range(0, 5_000).Select(index => new string(' ', index) + "if x:\n")) + new string(' ', 5_000) + "import y\n",
            "long-list" => "X = [" + string.Join(", ", Enumerable.Range(0, 200_000)) + "]\n",
            "long-signature" => "def f(" + string.Join(", ", Enumerable.Range(0, 20_000).Select(index => $"a{index}: int = {index}")) + "): ...\n",
            "many-lambdas" => "x = " + string.Concat(Enumerable.Repeat("lambda a: ", 50_000)) + "0\n",
            _ => "s = '" + new string('a', 1_000_000)
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = Extractor.Extract("file.py", source, SignatureOptions.Default);

        result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed);
        watch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(5)), "the lexer and the parser are linear");
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    [InlineData("\"\"\"Only a docstring.\"\"\"\n")]
    [InlineData("print('hi')\nmain()\nfor x in y:\n    def inside_loop(): ...\n")]
    [InlineData("if __name__ == '__main__':\n    import sys\n    main(sys.argv)\n")]
    [InlineData("_private = 1\ndef _helper(): ...\n")]
    public void A_file_that_declares_nothing_it_shows_is_empty(string source)
    {
        var result = Extractor.Extract("script.py", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeFalse();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureEmpty);
        result.ExtractorId.Should().Be(PythonSignatureExtractor.ExtractorId);
    }

    [Theory]
    [InlineData(".py", true)]
    [InlineData(".pyi", true)]
    [InlineData(".pyw", true)]
    [InlineData(".PY", true)]
    [InlineData(".pyc", false)]
    [InlineData(".ipynb", false)]
    public void Handles_the_python_extensions(string extension, bool handled)
    {
        Extractor.CanHandle(extension).Should().Be(handled);
    }

    private static IEnumerable<string> CorpusSources()
    {
        yield return "from typing import (\n    Any,\n    Optional,\n)\n\n\nclass Service:\n    def __init__(self, repo):\n        self.repo = repo\n\n    def get(self, user_id: int) -> dict:\n        return {}\n";
        yield return "@app.get(\"/items/{item_id}\")\nasync def read(item_id: int, q: str | None = None) -> Item:\n    return f\"{item_id!r:>{10}} {q}\"\n";
        yield return "class Article(models.Model):\n    title = models.CharField(max_length=200)\n\n    class Meta:\n        ordering = [\"-created\"]\n\n    def __str__(self):\n        return self.title\n";
        yield return "try:\n    import ujson as json\nexcept ImportError:\n    import json\nX = '''multi\nline'''\nY = rb'\\d' \\\n    b'x'\n";
    }

    private static string Lf(string text)
    {
        return text.ReplaceLineEndings("\n");
    }

    private static string Signatures(string path, string source, bool includePrivate = false)
    {
        var result = Extractor.Extract(path, source, new SignatureOptions(includePrivate));
        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().BeNull("the source has no syntax errors");
        result.ExtractorId.Should().Be("python-v2");
        return result.Content!;
    }
}
