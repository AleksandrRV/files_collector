using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The signatures of JavaScript and TypeScript files: a reference corpus (the audit, React,
/// Express, Angular, CommonJS, a declaration file), the lexer (strings, templates, regular
/// expressions, comments, JSX), class members, the private-members option, and malformed
/// code that never fails the extraction.
/// </summary>
public sealed class JavaScriptTypeScriptSignatureExtractorTests
{
    private static readonly JavaScriptTypeScriptSignatureExtractor Extractor = new();
    private static readonly string[] DamageExtensions = [".ts", ".tsx", ".js", ".jsx", ".d.ts"];

    /// <summary>The audit: a multi-line import, "src/*" and a URL in strings, a comment with braces, locals, a constructor and a method without modifiers, arrow parameters.</summary>
    [Fact]
    public void The_cases_of_the_audit_are_read_by_the_lexer()
    {
        const string source = """
            import {
              first,
              second as other,
            } from './lib';
            import data from "https://example.com/data.json";
            const pattern = "src/*";
            const url = 'http://example.com//path'; // trailing comment
            export function first(a: number, b: string): Promise<void> {
              const local = 1;
              let inner = () => 2;
              if (a) { return; }
            }
            export class Service {
              constructor(private readonly http: HttpClient) {}
              load(id: string) {
                const q = `/api/${id}/*`;
                return this.http.get(q);
              }
            }
            export const handler = async (event, context) => {
              return { statusCode: 200 };
            };
            /* a { comment } with "quotes" and `ticks` */
            export async function second() {}
            """;

        Signatures("Audit.ts", source).Should().Be(Lf("""
            import { first, second as other } from './lib'
            import data from "https://example.com/data.json"

            const pattern = "src/*"
            const url = 'http://example.com//path'
            export function first(a: number, b: string): Promise<void>

            export class Service {
              constructor(private readonly http: HttpClient)
              load(id: string)
            }

            export const handler = async (event, context) => …
            export async function second()

            """));
    }

    /// <summary>React (.tsx): JSX with quotes, braces and slashes in its text, props interface, arrow components, a generic function with &lt;T,&gt;.</summary>
    [Fact]
    public void A_React_component_file()
    {
        const string source = """
            import React, { useState, useEffect } from 'react';
            import type { FC } from 'react';

            interface Props {
              title: string;
              onSelect?: (id: number) => void
              items: Array<{ id: number, name: string }>;
            }

            export const List: FC<Props> = ({ title, items, onSelect }) => {
              const [selected, setSelected] = useState<number | null>(null);
              useEffect(() => { document.title = `${title} (${items.length})`; }, [title]);
              return (
                <div className="list">
                  <h1>{title}</h1>
                  {items.map(item => <Item key={item.id} {...item} onClick={() => onSelect?.(item.id)} />)}
                  <p>Don't "quote" / {'{'} or /x/ here</p>
                </div>
              );
            };

            const Item = ({ name, onClick }: { name: string; onClick: () => void }) => <li onClick={onClick}>{name}</li>;

            export function useToggle<T,>(initial: boolean): [boolean, () => void] {
              const [value, setValue] = useState(initial);
              return [value, () => setValue(!value)];
            }

            export default function App() {
              return <><List title="x" items={[]} /></>;
            }
            """;

        Signatures("List.tsx", source).Should().Be(Lf("""
            import React, { useState, useEffect } from 'react'
            import type { FC } from 'react'

            interface Props {
              title: string
              onSelect?: (id: number) => void
              items: Array<{ id: number, name: string }>
            }

            export const List: FC<Props> = ({ title, items, onSelect }) => …
            const Item = ({ name, onClick }: { name: string; onClick: () => void }) => …
            export function useToggle<T,>(initial: boolean): [boolean, () => void]
            export default function App()

            """));
    }

    /// <summary>Express: require imports, routes with their handlers summed up, a function, module.exports.</summary>
    [Fact]
    public void An_Express_server()
    {
        const string source = """
            'use strict';
            const express = require('express');
            const { join } = require('path');
            const app = express();
            const router = express.Router();
            const PORT = process.env.PORT || 3000;

            app.use(express.json());

            app.get('/api/users/:id', async (req, res, next) => {
              const re = /\/users\/(\d+)/g;
              res.json(await db.find(req.params.id));
            });

            router.post('/items', validate, function create(req, res) {
              res.status(201).end();
            });

            function validate(req, res, next) {
              if (!req.body) return res.sendStatus(400);
              next();
            }

            app.listen(PORT, () => console.log(`listening on ${PORT}`));
            module.exports = app;
            module.exports.validate = validate;
            """;

        Signatures("server.js", source).Should().Be(Lf("""
            const express = require('express')
            const { join } = require('path')

            const app = express()
            const router = express.Router()
            const PORT = process.env.PORT || 3000

            app.use(express.json())
            app.get('/api/users/:id', async (req, res, next) => …)
            router.post('/items', validate, function create(req, res) { … })

            function validate(req, res, next)

            app.listen(PORT, () => …)

            module.exports = app
            module.exports.validate = validate

            """));
    }

    /// <summary>Angular: decorators of the class and of members, fields, a constructor with parameter properties; private members are left out.</summary>
    [Fact]
    public void An_Angular_component()
    {
        const string source = """
            import { Component, Input, Output, EventEmitter, OnInit } from '@angular/core';
            import { UserService } from './user.service';

            @Component({
              selector: 'app-user',
              templateUrl: './user.component.html'
            })
            export class UserComponent implements OnInit {
              @Input() user!: User;
              @Output() selected = new EventEmitter<User>();
              title = 'Users';
              private cache = new Map<number, User>();

              constructor(private readonly service: UserService) {}

              ngOnInit(): void {
                this.service.load().subscribe(users => this.users = users);
              }

              @HostListener('window:resize', ['$event'])
              onResize(event: UIEvent) {}

              select(user: User): void { this.selected.emit(user); }
            }
            """;

        Signatures("user.component.ts", source).Should().Be(Lf("""
            import { Component, Input, Output, EventEmitter, OnInit } from '@angular/core'
            import { UserService } from './user.service'

            @Component({ selector: 'app-user', templateUrl: './user.component.html' })
            export class UserComponent implements OnInit {
              @Input() user!: User
              @Output() selected = new EventEmitter<User>()
              title = 'Users'
              constructor(private readonly service: UserService)
              ngOnInit(): void
              @HostListener('window:resize', ['$event']) onResize(event: UIEvent)
              select(user: User): void
            }

            """));
    }

    /// <summary>CommonJS without semicolons: a class with members, a function with a default value, module.exports as an object of keys, exports.x.</summary>
    [Fact]
    public void A_CommonJS_module_without_semicolons()
    {
        const string source = """
            const fs = require('fs')
            const path = require('path')

            class Cache {
              constructor(dir) { this.dir = dir }
              get(key) { return fs.readFileSync(path.join(this.dir, key)) }
              static from(dir) { return new Cache(dir) }
            }

            function read(file, encoding = 'utf8') {
              return fs.readFileSync(file, encoding)
            }

            module.exports = {
              Cache,
              read,
              write: (file, data) => fs.writeFileSync(file, data),
              version: '1.0',
            }
            exports.helper = function (a, b) { return a + b }
            """;

        Signatures("cache.cjs", source).Should().Be(Lf("""
            const fs = require('fs')
            const path = require('path')

            class Cache {
              constructor(dir)
              get(key)
              static from(dir)
            }

            function read(file, encoding = 'utf8')
            module.exports = { Cache, read, write: (file, data) => …, version: '1.0' }
            exports.helper = function (a, b) { … }

            """));
    }

    /// <summary>A declaration file (.d.ts): an ambient module with an interface, overloads and a class, declare global, declare const and function, a type, an enum.</summary>
    [Fact]
    public void A_declaration_file()
    {
        const string source = """
            declare module 'my-lib' {
              export interface Options {
                verbose?: boolean
                level: 'info' | 'warn'
              }
              export function init(options?: Options): void;
              export function init(name: string, options?: Options): void;
              export default class Client {
                constructor(url: string)
                request<T>(path: string): Promise<T>
                close(): void
                readonly url: string
              }
            }
            declare global {
              interface Window { myLib: typeof import('my-lib'); }
            }
            declare const VERSION: string;
            declare function log(message: string, ...rest: any[]): void;
            export type Handler<T = unknown> = (event: T) => void | Promise<void>;
            export enum Color { Red = 'red', Green = 'green' }
            export {};
            """;

        Signatures("lib.d.ts", source).Should().Be(Lf("""
            declare module 'my-lib' {
              export interface Options {
                verbose?: boolean
                level: 'info' | 'warn'
              }

              export function init(options?: Options): void
              export function init(name: string, options?: Options): void

              export default class Client {
                constructor(url: string)
                request<T>(path: string): Promise<T>
                close(): void
                readonly url: string
              }
            }

            declare global {
              interface Window {
                myLib: typeof import('my-lib')
              }
            }

            declare const VERSION: string
            declare function log(message: string, ...rest: any[]): void
            export type Handler<T = unknown> = (event: T) => void | Promise<void>

            export enum Color {
              Red = 'red',
              Green = 'green'
            }

            export {}

            """));
    }

    [Fact]
    public void Comment_markers_inside_strings_templates_and_regular_expressions_hide_nothing()
    {
        const string source = """
            const a = "/*";
            export function visible() {}
            const b = `*/ ${"/*"} //`;
            const c = /\/*\/\//g;
            export function alsoVisible() {}
            const d = '//';
            export const after = 1;
            """;

        Signatures("file.js", source).Should().Be(Lf("""
            const a = "/*"
            export function visible()
            const b = `*/ ${"/*"} //`
            const c = /\/*\/\//g
            export function alsoVisible()
            const d = '//'
            export const after = 1

            """));
    }

    [Fact]
    public void Quotes_and_brackets_inside_comments_strings_and_template_code_are_read_in_place()
    {
        const string source = """
            // it's a { comment ( with "quotes"
            /* it's ( another [ one */
            const escaped = "a \" b", single = 'it\'s';
            const ticks = `x ${"`"} y ${`inner`} z`;
            export function after() {}
            """;

        Signatures("file.js", source).Should().Be(Lf("""
            const escaped = "a \" b", single = 'it\'s'
            const ticks = `x ${"`"} y ${`inner`} z`
            export function after()

            """));
    }

    [Fact]
    public void Braces_in_strings_templates_regular_expressions_and_jsx_do_not_shift_the_scope()
    {
        const string source = """
            export function outer() {
              const s = "}";
              const t = `}${ { a: "}" }.a }`;
              const r = /[}]/;
              const j = <p>{"}"} } text</p>;
              const nested = `a ${`b ${"}"}`}`;
            }
            export function next() {}
            """;

        Signatures("file.jsx", source).Should().Be(Lf("""
            export function outer()
            export function next()

            """));
    }

    [Theory]
    [InlineData("const ratio = total / count / 2;")]
    [InlineData("const value = (a + b) / 2 / c;")]
    [InlineData("const index = items[0] / 2;")]
    [InlineData("let n = 1; n++ / 2;")]
    [InlineData("const half = total / 2; const quote = \"/\";")]
    public void A_slash_after_an_operand_divides(string statement)
    {
        // Read as a regular expression, "/ 2 …" would hide the declaration after it.
        Signatures("file.js", statement + "\nexport function after() {}\n").Should().Contain("export function after()");
    }

    [Theory]
    [InlineData("const re = /\"/;")]
    [InlineData("const re = /'[/]'/g;")]
    [InlineData("const re = /`/;")]
    [InlineData("if (x) return /{/.test(s);")]
    [InlineData("const re = x ? /a\\//i : /\\{/;")]
    public void A_regular_expression_with_quotes_slashes_or_braces_is_one_token(string statement)
    {
        Signatures("file.js", statement + "\nexport function after() {}\n").Should().Contain("export function after()");
    }

    [Fact]
    public void Locals_never_reach_the_outline_at_any_depth()
    {
        const string source = """
            export function run() {
              const local = 1;
              function inner() {}
              class Inner {}
              if (local) {
                let deeper = 2;
              }
            }
            if (process.env.DEBUG) {
              console.log('debug');
              const notTopLevel = 1;
            }
            for (const x of [1]) { var hidden = 2; }
            (function () {
              const insideIife = 3;
            })();
            export const value = 1;
            """;

        var signatures = Signatures("file.js", source);

        signatures.Should().Be(Lf("""
            export function run()
            export const value = 1

            """));
    }

    [Fact]
    public void Class_members_are_kept_with_and_without_modifiers()
    {
        const string source = """
            export abstract class Repo<T extends { id: K }, K = string> extends Base<T> implements IRepo {
              [key: string]: unknown;
              static readonly instance = new Map();
              count = 0;
              name?: string;
              declare tag: string;
              onClick = (event: MouseEvent): void => { this.count++; };
              constructor(protected readonly db: Db) { super(); }
              get size(): number { return this.count; }
              set size(value: number) {}
              static create() {}
              async load(id: K): Promise<T> {}
              *items() {}
              async *stream() {}
              protected abstract find(id: K): Promise<T | undefined>;
              save(entity: T): void;
              save(entities: T[]): void;
              save(value: T | T[]): void {}
              get() {}
              static = 5;
              'quoted-name'() {}
              [Symbol.iterator]() {}
              static { Repo.instance.clear(); }
            }
            """;

        Signatures("repo.ts", source).Should().Be(Lf("""
            export abstract class Repo<T extends { id: K }, K = string> extends Base<T> implements IRepo {
              [key: string]: unknown
              static readonly instance = new Map()
              count = 0
              name?: string
              declare tag: string
              onClick = (event: MouseEvent): void => …
              constructor(protected readonly db: Db)
              get size(): number
              set size(value: number)
              static create()
              async load(id: K): Promise<T>
              *items()
              async *stream()
              protected abstract find(id: K): Promise<T | undefined>
              save(entity: T): void
              save(entities: T[]): void
              save(value: T | T[]): void
              get()
              static = 5
              'quoted-name'()
              [Symbol.iterator]()
            }

            """));
    }

    [Fact]
    public void Private_members_are_shown_only_with_the_option()
    {
        const string source = """
            export class Account {
              #balance = 0;
              private log: string[] = [];
              protected owner: string;
              private static counter = 0;
              deposit(amount: number) { this.#balance += amount; }
              #audit() {}
              private verify(): boolean { return true; }
            }
            """;

        Signatures("account.ts", source).Should().Be(Lf("""
            export class Account {
              protected owner: string
              deposit(amount: number)
            }

            """));
        Signatures("account.ts", source, includePrivate: true).Should().Be(Lf("""
            export class Account {
              #balance = 0
              private log: string[] = []
              protected owner: string
              private static counter = 0
              deposit(amount: number)
              #audit()
              private verify(): boolean
            }

            """));
    }

    [Fact]
    public void Arrow_functions_keep_their_parameters_and_return_types()
    {
        const string source = """
            export const handler = async (event, context) => { return 1; };
            export const double = x => x * 2;
            export const sum = (a: number, b: number): number => a + b, mul = (a, b) => a * b;
            export const identity = <T,>(value: T): T => value;
            export const load = async <T extends object>(url: string): Promise<T> => fetch(url);
            export const fn = function named(a, b) { return a; };
            export const Mixin = class extends Base { go() {} };
            """;

        Signatures("arrows.tsx", source).Should().Be(Lf("""
            export const handler = async (event, context) => …
            export const double = x => …
            export const sum = (a: number, b: number): number => …, mul = (a, b) => …
            export const identity = <T,>(value: T): T => …
            export const load = async <T extends object>(url: string): Promise<T> => …
            export const fn = function named(a, b) { … }
            export const Mixin = class extends Base { … }

            """));
    }

    [Fact]
    public void Imports_and_exports_of_every_form_are_kept()
    {
        const string source = """
            import fs = require('fs');
            import './polyfills';
            import * as path from 'node:path';
            import def, { a as b, type C } from "./mod";
            import type {
              Shape,
              Size,
            }
              from './shape';
            import config from './config.json' with { type: 'json' };
            export * as ns from './ns';
            export {
              alpha,
              beta as gamma,
            } from './greek';
            export default class extends Base {}
            export = Foo;
            export as namespace MyLib;
            """;

        Signatures("mod.ts", source).Should().Be(Lf("""
            import fs = require('fs')
            import './polyfills'
            import * as path from 'node:path'
            import def, { a as b, type C } from "./mod"
            import type { Shape, Size } from './shape'
            import config from './config.json' with { type: 'json' }
            export * as ns from './ns'
            export { alpha, beta as gamma } from './greek'

            export default class extends Base {}

            export = Foo
            export as namespace MyLib

            """));
    }

    [Fact]
    public void TypeScript_declarations_are_shown_as_blocks()
    {
        const string source = """
            export interface Repository<T> extends Disposable {
              readonly name: string;
              readonly index: Map<string, number>;
              find(id: number): Promise<T>;
              (query: string): T[];
              new (seed: number): Repository<T>;
              [index: number]: T
            }
            export type Point = { x: number; y: number };
            export type Mapped<T> = { readonly [K in keyof T]?: T[K] };
            export type Union = 'a' | 'b';
            export const enum Flags { None = 0, A = 1 << 0, B = 1 << 1 }
            export namespace Outer.Inner {
              export function helper(): void {}
              namespace Deep { export const x = 1; }
            }
            declare module 'side-effect';
            """;

        Signatures("types.ts", source).Should().Be(Lf("""
            export interface Repository<T> extends Disposable {
              readonly name: string
              readonly index: Map<string, number>
              find(id: number): Promise<T>
              (query: string): T[]
              new (seed: number): Repository<T>
              [index: number]: T
            }

            export type Point = {
              x: number
              y: number
            }

            export type Mapped<T> = {
              readonly [K in keyof T]?: T[K]
            }

            export type Union = 'a' | 'b'

            export const enum Flags {
              None = 0,
              A = 1 << 0,
              B = 1 << 1
            }

            export namespace Outer.Inner {
              export function helper(): void

              namespace Deep {
                export const x = 1
              }
            }

            declare module 'side-effect'

            """));
    }

    [Fact]
    public void Type_parameters_and_object_return_types_are_printed_on_one_line()
    {
        const string source = """
            export function point(): { x: number; y: number } {
              return { x: 0, y: 0 };
            }
            export class Handle {
              async evaluate<
                Params extends unknown[],
                Func extends Fn<Params> = Fn<Params>,
              >(fn: Func, ...args: Params): Promise<Awaited<ReturnType<Func>>> {}
            }
            """;

        Signatures("handle.ts", source).Should().Be(Lf("""
            export function point(): { x: number; y: number }

            export class Handle {
              async evaluate<Params extends unknown[], Func extends Fn<Params> = Fn<Params>>(fn: Func, ...args: Params): Promise<Awaited<ReturnType<Func>>>
            }

            """));
    }

    [Fact]
    public void Decorators_stay_with_their_declarations()
    {
        const string source = """
            @Injectable({ providedIn: 'root' })
            @a.b.c()
            export class Service {
              @Input() @Required name: string;
              @HostListener('click', ['$event'])
              onClick(event: Event) {}
            }
            """;

        Signatures("service.ts", source).Should().Be(Lf("""
            @Injectable({ providedIn: 'root' })
            @a.b.c()
            export class Service {
              @Input() @Required name: string
              @HostListener('click', ['$event']) onClick(event: Event)
            }

            """));
    }

    [Fact]
    public void Statements_without_semicolons_are_separated_at_line_breaks()
    {
        const string source = """
            const a = require('a')
            const b = require('b')
            const total = a
              + b
            const c = 3 /* a comment
              over two lines */ const d = 4
            export function run(): void
            export function stop(): void
            declare class Client {
              open(): void
              close(): Promise<void>
              send(data: string): Map<string, Set<number>>
              reset(): void
            }
            """;

        Signatures("client.d.ts", source).Should().Be(Lf("""
            const a = require('a')
            const b = require('b')

            const total = a + b
            const c = 3
            const d = 4
            export function run(): void
            export function stop(): void

            declare class Client {
              open(): void
              close(): Promise<void>
              send(data: string): Map<string, Set<number>>
              reset(): void
            }

            """));
    }

    [Fact]
    public void Initializers_are_summed_up()
    {
        const string source = """
            export const config = {
              name: 'app',
              start() {},
              async stop(force) {},
              nested: { deep: { deeper: 1 } },
              list: [1, 2, 3],
              ...defaults,
            };
            export const big = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
            export const text = `a template
            on two lines`;
            """;

        Signatures("config.js", source).Should().Be(Lf("""
            export const config = { name: 'app', start(), async stop(force), nested: { deep: { … } }, list: [1, 2, 3], ...defaults }
            export const big = [ … ]
            export const text = `…`

            """));
    }

    [Fact]
    public void Long_declarations_are_split_and_never_cut_in_the_middle_of_a_module_path()
    {
        var names = Enumerable.Range(0, 30).Select(index => $"name{index}").ToArray();
        var source = $"import {{ {string.Join(", ", names)} }} from './a-module-path';\n" +
            $"var {string.Join(", ", names.Select(name => $"{name}Tag = '[object {name}]'"))};\n";

        var signatures = Signatures("long.js", source);

        signatures.Should().StartWith("import {\n  name0,\n  name1,\n").And.Contain("  name29\n} from './a-module-path'\n");
        signatures.Should().Contain("var name0Tag = '[object name0]',\n  name1Tag = '[object name1]',\n").And.Contain("  name29Tag = '[object name29]'\n");
        signatures.Split('\n').Should().OnlyContain(line => line.Length <= 240);
    }

    [Fact]
    public void Angle_brackets_are_jsx_only_where_jsx_can_be()
    {
        // .ts: "<any>value" is a type assertion; .tsx: "<T,>" and "<T extends …>" start type parameters.
        Signatures("cast.ts", "const v = <any>value;\nconst w = <string>(other);\nexport function after() {}\n").Should().Contain("export function after()");
        Signatures("generic.tsx", "export const f = <T,>(x: T) => x;\nexport const g = <T extends object>(x: T) => x;\nexport const h = <T = string,>(x: T) => x;\nexport function after() {}\n")
            .Should().Contain("export const f = <T,>(x: T) => …").And.Contain("export const g = <T extends object>(x: T) => …")
            .And.Contain("export const h = <T = string,>(x: T) => …").And.Contain("export function after()");
        Signatures("constraint.tsx", "export const load = <T extends Item>(id: string): T => find(id);\nexport function after() {}\n").Should().Be(Lf("""
            export const load = <T extends Item>(id: string): T => …
            export function after()

            """));
        Signatures("compare.js", "const less = a < b, more = c > d;\nexport function after() {}\n").Should().Contain("export function after()");
    }

    [Fact]
    public void The_outline_does_not_depend_on_line_endings_or_a_hashbang()
    {
        const string source = "#!/usr/bin/env node\nimport x from 'x';\n\nexport class A {\n  m(a) {}\n}\n";

        var lf = Signatures("cli.mjs", source);

        Signatures("cli.mjs", source.Replace("\n", "\r\n", StringComparison.Ordinal)).Should().Be(lf);
        Signatures("cli.mjs", source.Replace("\n", "\r", StringComparison.Ordinal)).Should().Be(lf);
        Signatures("cli.mjs", "\uFEFF" + source).Should().Be(lf);
        lf.Should().Be(Lf("""
            import x from 'x'

            export class A {
              m(a)
            }

            """));
    }

    [Fact]
    public void Malformed_code_is_outlined_as_far_as_it_can_be_read_with_a_warning()
    {
        const string source = """
            export function ok(a: number) {
              if (a > 1 {
                return "unterminated
            }
            export class Later {
              method(x: string): void {}
            }
            export const after = 1;
            """;

        var result = Extractor.Extract("broken.ts", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content.Should().Be(Lf("""
            export function ok(a: number)

            export class Later {
              method(x: string): void
            }

            export const after = 1

            """));
    }

    [Theory]
    [InlineData("export function a() {}\nconst s = \"unterminated\nexport function b() {}\n")]
    [InlineData("export function a() {}\n/* unterminated comment\nexport function b() {}\n")]
    [InlineData("export function a() {}\nconst t = `unterminated ${x}\n")]
    [InlineData("export function a() {}\n}}}) ] export function b() {}\n")]
    [InlineData("export function a() {}\nconst j = <div><p>unclosed\n")]
    public void An_unterminated_token_or_a_stray_bracket_gives_a_warning(string source)
    {
        var result = Extractor.Extract("file.jsx", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeTrue();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureSyntaxWarning);
        result.Content.Should().StartWith("export function a()");
    }

    [Fact]
    public void Random_damage_to_the_corpus_never_fails_the_extraction()
    {
        var sources = CorpusSources().ToArray();
        const string noise = "{}()[]<>`'\"/\\*${#@=:;,.!?\n\r\t";
        var random = new Random(16);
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
            var result = Extractor.Extract("file" + DamageExtensions[round % DamageExtensions.Length], damaged, new SignatureOptions(round % 2 == 0));

            result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed, "round {0} must not fail:\n{1}", round, damaged);
            (result.IsSuccessful ? result.Content : "x").Should().NotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData("deep-parentheses")]
    [InlineData("deep-braces")]
    [InlineData("deep-templates")]
    [InlineData("deep-jsx")]
    [InlineData("deep-namespaces")]
    [InlineData("deep-objects")]
    [InlineData("deep-generics")]
    [InlineData("failed-jsx")]
    [InlineData("long-string")]
    public void Pathological_input_neither_overflows_the_stack_nor_takes_long(string kind)
    {
        var source = kind switch
        {
            "deep-parentheses" => new string('(', 100_000),
            "deep-braces" => "class A " + new string('{', 100_000),
            "deep-templates" => string.Concat(Enumerable.Repeat("`${", 50_000)),
            "deep-jsx" => "x = " + string.Concat(Enumerable.Repeat("<a>{", 50_000)),
            "deep-namespaces" => string.Concat(Enumerable.Repeat("namespace a { ", 20_000)),
            "deep-objects" => "export const x = " + string.Concat(Enumerable.Repeat("{a:", 50_000)),
            "deep-generics" => "export type T = " + string.Concat(Enumerable.Repeat("A<", 100_000)),
            "failed-jsx" => string.Concat(Enumerable.Repeat("return <a ", 50_000)),
            _ => "export const s = \"" + new string('a', 1_000_000)
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = Extractor.Extract("file.tsx", source, SignatureOptions.Default);

        result.ErrorCode.Should().NotBe(ReasonCodes.SignatureExtractionFailed);
        watch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(5)), "the lexer and the parser are linear");
    }

    [Theory]
    [InlineData("")]
    [InlineData("// only a comment\n/* and another */\n")]
    [InlineData("'use strict';\nconsole.log('hi');\ndocument.querySelector('a').addEventListener('click', () => {});\n")]
    [InlineData("(function () {\n  const hidden = 1;\n})();\n")]
    public void A_file_that_declares_nothing_is_empty(string source)
    {
        var result = Extractor.Extract("script.js", source, SignatureOptions.Default);

        result.IsSuccessful.Should().BeFalse();
        result.ErrorCode.Should().Be(ReasonCodes.SignatureEmpty);
        result.ExtractorId.Should().Be(JavaScriptTypeScriptSignatureExtractor.ExtractorId);
    }

    [Theory]
    [InlineData(".js", true)]
    [InlineData(".cjs", true)]
    [InlineData(".mjs", true)]
    [InlineData(".jsx", true)]
    [InlineData(".ts", true)]
    [InlineData(".mts", true)]
    [InlineData(".cts", true)]
    [InlineData(".TSX", true)]
    [InlineData(".json", false)]
    [InlineData(".vue", false)]
    public void Handles_the_script_extensions(string extension, bool handled)
    {
        Extractor.CanHandle(extension).Should().Be(handled);
    }

    private static IEnumerable<string> CorpusSources()
    {
        yield return "import { a } from './a';\nexport class Service {\n  constructor(private x: X) {}\n  get(id: string): Promise<T> { return `/${id}/*`; }\n}\nexport const f = async (a, b) => { return a / b; };\n";
        yield return "export const List = ({ items }) => (\n  <ul>{items.map(i => <li key={i}>{i}</li>)}</ul>\n);\nexport default function App() { return <List items={[]} />; }\n";
        yield return "const express = require('express')\nconst app = express()\napp.get('/x', (req, res) => res.json({ a: /re/g }))\nmodule.exports = app\n";
        yield return "declare module 'm' {\n  export interface O { a?: string }\n  export function f(o?: O): void;\n}\nexport enum E { A = 1, B }\nexport type T<X> = { [K in keyof X]: X[K] };\n";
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
        result.ExtractorId.Should().Be("javascript-typescript-v2");
        return result.Content!;
    }
}
