using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Schema;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TypeSymbolModelTests
{
    private static TypeSymbol Decl(string src, string name)
    {
        var r = C.Cell(src);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var d = r.Declarations.First(x => x.Name == name);
        return d.Type.InstanceType ?? d.Type;
    }

    private const string Src = """
        /** Manages open-source libraries. */
        class OpenSource {
          /** Maximum simultaneous build streams. */
          maxConcurrentStreams = 3;
          @transient private timers = new Map<string, number>();
          readonly tag: string = "t";
          /** Free build streams. */
          get freeStreams(): number { return 1; }
          /**
           * Starts a build.
           * @param name library name
           */
          @topic(Policy)
          startBuild(name: string, retries?: number): void {}
        }
        const Policy = "doc";
        """;

    [Fact]
    public void Members_carry_types_access_readonly_docs_concepts_and_spans()
    {
        var t = Decl(Src, "OpenSource");
        Assert.Equal("Manages open-source libraries.", t.Doc.Summary);
        var max = t.GetMember("maxConcurrentStreams")!;
        Assert.Equal("number", max.Type.ToString());
        Assert.Equal((4, 3), (max.Span.Line, max.Span.Column));
        Assert.True(t.GetMember("tag")!.IsReadonly);
        var free = t.GetMember("freeStreams")!;
        Assert.True(free.IsReadonly);
        Assert.Equal(MemberKind.Accessor, free.Kind);
        var timers = t.GetMember("timers")!;
        Assert.Equal(AccessLevel.Private, timers.Access);
        Assert.True(timers.Doc.IsTransient);
        var start = t.GetMember("startBuild")!;
        Assert.Equal("Policy", start.Doc.Links.Single().Name);
        Assert.Equal("Starts a build.", start.Doc.Summary);
        Assert.Equal("library name", start.Type.CallSignatures[0].Parameters[0].Description ?? start.Doc.Tag("param")?.Text);
    }

    [Fact]
    public void Signatures_and_descriptions_print_on_one_line()
    {
        var t = Decl(Src, "OpenSource");
        Assert.Equal("class OpenSource", t.Signature());
        Assert.Equal("startBuild(name: string, retries?: number): void", t.GetMember("startBuild")!.Signature());
        Assert.Equal("readonly freeStreams: number", t.GetMember("freeStreams")!.Signature());
        Assert.Equal("private timers: Map<string, number>", t.GetMember("timers")!.Signature());
        string d = t.Describe();
        Assert.StartsWith("class OpenSource — Manages open-source libraries.", d);
        Assert.Contains("maxConcurrentStreams: number — Maximum simultaneous build streams.", d);
        Assert.DoesNotContain("timers", d);
        var f = C.Cell("function add(a: number, b = 2): number { return a + b; }").Declarations.Single().Type;
        Assert.Equal("(a: number, b?: number) => number", f.Signature());
        var i = C.Cell("/** A thing. */ interface Thing<T> extends Base { x: T }\ninterface Base { b: 1 }").Declarations.First(d2 => d2.Name == "Thing").Type;
        Assert.Equal("interface Thing<T> extends Base", i.Signature());
    }

    [Fact]
    public void Inherited_members_and_nominal_chain_are_queryable()
    {
        var t = Decl("class A { a = 1 }\nclass B extends A { b = 2 }", "B");
        Assert.Equal(["b", "a"], t.Members.Keys.ToList());
        Assert.True(t.Extends("A"));
        Assert.Equal("A", t.BaseTypes[0].Name);
        Assert.Equal(AccessLevel.Public, t.GetMember("a")!.Access);
    }

    [Fact]
    public void Checked_modules_expose_signatures_expression_types_and_classes_for_lowering()
    {
        var r = C.Cell("class K { m(x: number) { return x * 2; } }\nconst f = (s: string) => s.length;\nconst v = f(\"a\");");
        var file = r.Module.File;
        var cls = file.Statements.OfType<Syntax.ClassDeclaration>().Single();
        var ktype = r.Module.ClassOf(cls)!;
        Assert.Equal("K", ktype.Name);
        var method = cls.Members.OfType<Syntax.MethodDeclaration>().Single();
        Assert.Equal("(x: number) => number", r.Module.SignatureOf(method)!.ToString());
        var call = ((Syntax.VariableStatement)file.Statements[2]).List.Declarations[0].Initializer!;
        Assert.Equal("number", r.Module.ExprTypes[call].ToString());
    }
}

public class JsonSchemaTests
{
    private static JsonObject Schema(string src, string name)
    {
        var r = C.Cell(src);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var d = r.Declarations.First(x => x.Name == name);
        return JsonSchema.From(d.IsTypeOnly || d.Keyword == "type" ? d.Type : (d.Type.InstanceType ?? d.Type));
    }

    [Fact]
    public void Objects_with_optional_properties_and_descriptions()
    {
        var s = Schema("""
            /** A review request. */
            interface Review {
              /** The file path. */
              path: string;
              line?: number;
              severity: "low" | "high";
              tags: string[];
              meta: { reviewed: boolean; score: number | null };
            }
            """, "Review");
        Assert.Equal("object", s["type"]!.GetValue<string>());
        Assert.Equal("A review request.", s["description"]!.GetValue<string>());
        Assert.Equal(["path", "severity", "tags", "meta"], s["required"]!.AsArray().Select(x => x!.GetValue<string>()).ToList());
        Assert.Equal("The file path.", s["properties"]!["path"]!["description"]!.GetValue<string>());
        Assert.Equal("number", s["properties"]!["line"]!["type"]!.GetValue<string>());
        Assert.Equal(["low", "high"], s["properties"]!["severity"]!["enum"]!.AsArray().Select(x => x!.GetValue<string>()).ToList());
        Assert.Equal("array", s["properties"]!["tags"]!["type"]!.GetValue<string>());
        Assert.Equal("string", s["properties"]!["tags"]!["items"]!["type"]!.GetValue<string>());
        var score = s["properties"]!["meta"]!["properties"]!["score"]!["anyOf"]!.AsArray();
        Assert.Equal(2, score.Count);
        Assert.False(s["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void Unions_tuples_records_enums_and_discriminated_unions()
    {
        var s = Schema("type T = [string, number?];", "T");
        Assert.Equal(1, s["minItems"]!.GetValue<int>());
        Assert.Equal(2, s["maxItems"]!.GetValue<int>());
        Assert.Equal(2, s["prefixItems"]!.AsArray().Count);
        var rec = Schema("type R = Record<string, number>;", "R");
        Assert.Equal("number", rec["additionalProperties"]!["type"]!.GetValue<string>());
        var en = Schema("enum E { A = \"a\", B = \"b\" }", "E");
        Assert.Equal(["a", "b"], en["enum"]!.AsArray().Select(x => x!.GetValue<string>()).ToList());
        var du = Schema("type S = { kind: \"c\"; r: number } | { kind: \"s\"; side: number };", "S");
        var any = du["anyOf"]!.AsArray();
        Assert.Equal("c", any[0]!["properties"]!["kind"]!["const"]!.GetValue<string>());
        var nums = Schema("type N = 1 | 2 | 3;", "N");
        Assert.Equal(3, nums["enum"]!.AsArray().Count);
        var b = Schema("type B = boolean | string;", "B");
        Assert.Equal(2, b["anyOf"]!.AsArray().Count);
        var part = Schema("interface P { a: number; b: string }\ntype X = Partial<P>;", "X");
        Assert.Null(part["required"]);
    }

    [Fact]
    public void Transient_private_and_method_members_are_left_out_and_recursion_uses_defs()
    {
        var s = Schema("""
            class Node2 {
              value = 1;
              @transient cache = 2;
              private secret = 3;
              next: Node2 | null = null;
              go(): void {}
            }
            """, "Node2");
        var def = s["$defs"]!["Node2"]!;
        Assert.Equal("#/$defs/Node2", s["$ref"]!.GetValue<string>());
        var props = def["properties"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal(["value", "next"], props);
        Assert.Contains(def["properties"]!["next"]!["anyOf"]!.AsArray(), x => x!["$ref"]?.GetValue<string>() == "#/$defs/Node2");
    }

    [Fact]
    public void Functions_have_no_schema()
    {
        var r = C.Cell("type F = (x: number) => void;");
        Assert.Throws<NotSupportedException>(() => JsonSchema.From(r.Declarations.Single().Type));
    }
}

public class TypeCheckPerformanceTests(Xunit.ITestOutputHelper output)
{
    [Fact]
    public void A_5k_line_multi_module_graph_checks_quickly()
    {
        var files = new Dictionary<string, string>();
        var sb = new StringBuilder();
        const int modules = 40;
        for (int m = 0; m < modules; m++)
        {
            sb.Clear();
            if (m > 0)
            {
                sb.AppendLine($"import {{ Entity{m - 1}, make{m - 1} }} from \"./m{m - 1}\";");
            }

            sb.AppendLine($"export interface Entity{m} {{ id: number; name: string; tags: string[]; parent?: {(m > 0 ? $"Entity{m - 1}" : "{ id: number }")}; }}");
            sb.AppendLine($"export class Service{m}<T extends {{ id: number }}> {{");
            sb.AppendLine("  private items = new Map<number, T>();");
            sb.AppendLine("  add(item: T): this { this.items.set(item.id, item); return this; }");
            sb.AppendLine("  get(id: number): T | undefined { return this.items.get(id); }");
            sb.AppendLine("  all(): T[] { return [...this.items.values()]; }");
            sb.AppendLine("  count(): number { return this.items.size; }");
            sb.AppendLine("}");
            sb.AppendLine($"export function make{m}(id: number): Entity{m} {{ return {{ id, name: `e${{id}}`, tags: [\"a\", \"b\"] }}; }}");
            for (int k = 0; k < 20; k++)
            {
                sb.AppendLine($"export function f{m}_{k}(xs: Entity{m}[], limit: number = {k}): string[] {{");
                sb.AppendLine("  const out: string[] = [];");
                sb.AppendLine("  for (const x of xs) {");
                sb.AppendLine("    if (x.id > limit && x.tags.length > 0) { out.push(x.name.toUpperCase()); }");
                sb.AppendLine($"    else if (x.parent) {{ out.push(String(x.parent.id)); }}");
                sb.AppendLine("  }");
                sb.AppendLine("  const total = xs.map(x => x.id).reduce((a, b) => a + b, 0);");
                sb.AppendLine("  return total > 0 ? out : [];");
                sb.AppendLine("}");
            }

            sb.AppendLine($"export const svc{m} = new Service{m}<Entity{m}>().add(make{m}({m}));");
            if (m > 0)
            {
                sb.AppendLine($"export const link{m}: Entity{m - 1} = make{m - 1}({m});");
            }

            files[$"m{m}.ts"] = sb.ToString();
        }

        int lines = files.Values.Sum(f => f.Count(c => c == '\n'));
        var host = new Checking.InMemoryModuleSources(files);
        ProgramChecker.Check(C.Universe, host, ["m5.ts"], cancellationToken: TestContext.Current.CancellationToken); // warm up
        var sw = Stopwatch.StartNew();
        var res = ProgramChecker.Check(C.Universe, host, files.Keys, cancellationToken: TestContext.Current.CancellationToken);
        double ms = sw.Elapsed.TotalMilliseconds;
        Assert.True(res.Success, string.Join("\n", res.Diagnostics.Take(10)));
        output.WriteLine($"PERF {lines} lines in {modules} modules: check {ms:F0} ms ({lines / ms * 1000:F0} lines/s)");
        Assert.True(ms < 60_000, $"checking took {ms} ms");
    }
}
