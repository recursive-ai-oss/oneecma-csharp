using System.Text;
using System.Text.Json;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Every way source can nest or chain, at any depth, and the entry points that take source. Running one must end in a value or
/// in an error the host can catch.
/// </summary>
internal static class DeepSourceCases
{
    /// <summary>Constructs written in ECMAScript, by name; each makes source nested <c>n</c> levels deep.</summary>
    internal static readonly (string Name, Func<int, string> Source)[] Scripts =
    [
        // Binding and assignment patterns.
        ("array-var", n => Wrap("var ", "[", "a", "]", n, " = [];")),
        ("array-let", n => Wrap("let ", "[", "a", "]", n, " = [];")),
        ("array-const", n => Wrap("const ", "[", "a", "]", n, " = [];")),
        ("array-assign", n => Wrap("var a; ", "[", "a", "]", n, " = [];")),
        ("array-parameter", n => Wrap("(function (", "[", "a", "]", n, ") {})([])")),
        ("array-arrow-parameter", n => Wrap("((", "[", "a", "]", n, ") => 1)([])")),
        ("array-catch", n => Wrap("try { throw [] } catch (", "[", "a", "]", n, ") {}")),
        ("array-for-of", n => Wrap("for (var ", "[", "a", "]", n, " of [[]]) {}")),
        ("array-for-of-assign", n => Wrap("var a; for (", "[", "a", "]", n, " of [[]]) {}")),
        ("object-var", n => Wrap("var ", "{x:", "a", "}", n, " = {};")),
        ("object-let", n => Wrap("let ", "{x:", "a", "}", n, " = {};")),
        ("object-assign", n => Wrap("var a; (", "{x:", "a", "}", n, " = {});")),
        ("object-parameter", n => Wrap("(function (", "{x:", "a", "}", n, ") {})({})")),
        ("object-catch", n => Wrap("try { throw {} } catch (", "{x:", "a", "}", n, ") {}")),
        ("rest-var", n => Wrap("var ", "[...", "a", "]", n, " = [];")),
        ("rest-parameter", n => Wrap("(function (...", "[...", "a", "]", n, ") {})()")),
        ("pattern-defaults", n => Wrap("var ", "[", "a", " = []]", n, " = [];")),
        ("pattern-object-defaults", n => Wrap("var ", "{x:", "a", " = {}}", n, " = {};")),
        ("pattern-mixed", n => Wrap("var ", "[{x:", "a", "}]", n / 2, " = [];")),
        ("pattern-list", n => "var " + Join(n, i => "[a" + i + "] = []", ", ") + ";"),
        ("parameter-list", n => "(function (" + Join(n, i => "[a" + i + "] = []", ", ") + ") {})()"),

        // Nested expressions.
        ("arrays", n => Wrap(string.Empty, "[", "1", "]", n, string.Empty)),
        ("objects", n => Wrap("(", "{x:", "1", "}", n, ")")),
        ("parentheses", n => Wrap(string.Empty, "(", "1", ")", n, string.Empty)),
        ("not", n => Repeat("!", n) + "1"),
        ("minus", n => Repeat("- ", n) + "1"),
        ("typeof", n => Repeat("typeof ", n) + "1"),
        ("delete", n => "var o = {}; " + Repeat("delete ", n) + "o.x"),
        ("await", n => "(async () => " + Repeat("await ", n) + "1)()"),
        ("yield", n => "function* g() { " + Repeat("yield ", n) + "1 } g().next()"),
        ("new", n => "function F() { return F } " + Repeat("new ", n) + "F"),
        ("new-argument", n => Wrap("function F() {} ", "new F(", "1", ")", n, string.Empty)),
        ("call-argument", n => Wrap("function f(x) { return x } ", "f(", "1", ")", n, string.Empty)),
        ("spread", n => Wrap(string.Empty, "[...", "[]", "]", n, string.Empty)),
        ("call-spread", n => Wrap("function f() { return [] } ", "f(...", "[]", ")", n, string.Empty)),
        ("template", n => Wrap(string.Empty, "`${", "1", "}`", n, string.Empty)),
        ("sequence", n => Wrap(string.Empty, "(0, ", "1", ")", n, string.Empty)),
        ("sequence-statement", n => Wrap("var a; ", "(a = 1, ", "1", ")", n, ";")),
        ("assignment-value", n => Wrap("var a; ", "(a = ", "1", ")", n, string.Empty)),
        ("computed-member", n => Wrap("var a = [0]; ", "a[", "0", "]", n, string.Empty)),

        // Chains, read in loops or recursing on the right.
        ("add", n => "1" + Repeat(" + 1", n)),
        ("compare", n => "1" + Repeat(" < 1", n)),
        ("power", n => "1" + Repeat(" ** 1", n)),
        ("and", n => "var a = 1; a" + Repeat(" && a", n)),
        ("or-statement", n => "var a = 0; a" + Repeat(" || a", n) + ";"),
        ("coalesce", n => "var a; a" + Repeat(" ?? a", n)),
        ("and-right", n => Wrap("var a = 1; (function () { return ", "a && (", "1", ")", n, " })()")),
        ("comma", n => "1" + Repeat(", 1", n)),
        ("conditional-else", n => "var c = 0; " + Repeat("c ? 1 : ", n) + "2"),
        ("conditional-then", n => "var c = 1; " + Repeat("c ? ", n) + "2" + Repeat(" : 1", n)),
        ("conditional-return", n => "var c = 0; (function () { return " + Repeat("c ? 1 : ", n) + "2 })()"),
        ("assignment", n => "var a; " + Repeat("a = ", n) + "1"),
        ("compound-assignment", n => "var a = 0; " + Repeat("a += ", n) + "1"),
        ("arrows", n => Repeat("x => ", n) + "1"),
        ("async-arrows", n => Repeat("async x => ", n) + "1"),
        ("member", n => "var a = {}; a.a = a; a" + Repeat(".a", n)),
        ("member-missing", n => "var a = {}; a" + Repeat(".a", n)),
        ("index", n => "var a = []; a[0] = a; a" + Repeat("[0]", n)),
        ("calls", n => "function f() { return f } f" + Repeat("()", n)),
        ("method-calls", n => "var o = { m() { return o } }; o" + Repeat(".m()", n)),
        ("not-a-function", n => "var a = {}; a.a = a; a" + Repeat(".a", n) + "()"),
        ("optional", n => "var a; a" + Repeat("?.a", n)),
        ("optional-call", n => "var f; f" + Repeat("?.()", n)),
        ("tagged", n => "function f() { return f } f" + Repeat("`x`", n)),
        ("delete-member", n => "var a = {}; a.a = a; delete a" + Repeat(".a", n)),
        ("not-iterable", n => "var a = {}; a.a = a; [...a" + Repeat(".a", n) + "]"),
        ("not-iterable-optional-call", n => "var a = { m() {} }; a.a = a; for (var x of a" + Repeat("?.a", n) + ".m()) {}"),
        ("not-iterable-call", n => "function f() { return f } [...f" + Repeat("()", n) + "]"),
        ("super-member", n => "var o = { m() { return super.x" + Repeat(".y", n) + " } }"),
        ("assign-member", n => "var a = {}; a.a = a; a" + Repeat(".a", n) + " = 1"),
        ("new-member", n => "var a = {}; a.a = a; new a" + Repeat(".a", n)),

        // Operands whose position in a stack trace is found through them, and long chains positioned link by link.
        ("spread-coalesce", n => Wrap("var a; [...", "(a ?? ", "[]", ")", n, "]")),
        ("spread-sequence", n => Wrap("var a; [...", "(a, ", "[]", ")", n, "]")),
        ("for-of-coalesce", n => Wrap("var a; for (var x of ", "(a ?? ", "[]", ")", n, ") {}")),
        ("for-of-sequence", n => Wrap("var a; for (var x of ", "(a, ", "[]", ")", n, ") {}")),
        ("yield-delegate-sequence", n => Wrap("var a; function* g() { yield* ", "(a, ", "[]", ")", n, " } g().next()")),
        ("destructure-sequence", n => Wrap("var a; var [b] = ", "(a, ", "[]", ")", n, ";")),
        ("computed-optional", n => "var a; a" + Repeat("?.[0]", n)),
        ("member-after-call", n => "var a = {}; a.a = a; function f() { return a } f()" + Repeat(".a", n)),
        ("index-after-call", n => "var a = []; a[0] = a; function f() { return a } f()" + Repeat("[0]", n)),
        ("index-calls", n => "var a = []; a[0] = function () { return a }; a" + Repeat("[0]()", n)),
        ("parenthesized-calls", n => Wrap("function f() { return f } ", "(", "f", ")()", n, string.Empty)),

        // Statements.
        ("blocks", n => Wrap(string.Empty, "{", ";", "}", n, string.Empty)),
        ("if", n => Repeat("if (1) ", n) + ";"),
        ("else-if", n => "var c = 0; " + Repeat("if (c) {} else ", n) + "{}"),
        ("for", n => Repeat("for (; false;) ", n) + ";"),
        ("for-let", n => Repeat("for (let i = 0; i < 0; i++) ", n) + ";"),
        ("for-in", n => Repeat("for (var k in {}) ", n) + ";"),
        ("while", n => Repeat("while (false) ", n) + ";"),
        ("do", n => Repeat("do ", n) + ";" + Repeat(" while (false);", n)),
        ("switch", n => Wrap(string.Empty, "switch (1) { case 1: ", ";", "}", n, string.Empty)),
        ("try", n => Wrap(string.Empty, "try {", ";", "} finally {}", n, string.Empty)),
        ("catch", n => Wrap(string.Empty, "try {} catch (e) {", ";", "}", n, string.Empty)),
        ("labels", n => Join(n, i => "l" + i + ": ", string.Empty) + ";"),
        ("labelled-function", n => Join(n, i => "l" + i + ": ", string.Empty) + "function f() {}"),
        ("if-function", n => Repeat("if (1) ", n) + "function f() {}"),
        ("class-extends-call", n => Wrap("function f(x) { return x } (", "class extends f(", "Object", ") {}", n, ")")),
        ("with", n => Repeat("with ({}) ", n) + ";"),
        ("let-blocks", n => Wrap(string.Empty, "{ let x = 1; ", "x", "}", n, string.Empty)),

        // Functions and classes.
        ("functions", n => Wrap(string.Empty, "function f() {", ";", "}", n, string.Empty)),
        ("functions-called", n => Wrap(string.Empty, "(function () {", ";", "})()", n, string.Empty)),
        ("generators", n => Wrap(string.Empty, "function* g() {", ";", "}", n, string.Empty)),
        ("arrow-blocks", n => Wrap(string.Empty, "() => {", ";", "}", n, string.Empty)),
        ("block-functions", n => Wrap(string.Empty, "{ function f() {", ";", "}}", n, string.Empty)),
        ("methods", n => Wrap("(", "{ m() { return ", "1", " } }", n, ")")),
        ("getters", n => Wrap("(", "{ get x() { return ", "1", " } }", n, ")")),
        ("parameter-defaults", n => Wrap(string.Empty, "(function (a = ", "1", ") {})", n, string.Empty)),
        ("class-methods", n => Wrap(string.Empty, "class A { m() {", ";", "}}", n, string.Empty)),
        ("class-fields", n => Wrap("(", "class { x = ", "1", " }", n, ")")),
        ("class-static-fields", n => Wrap("(", "class { static x = ", "1", " }", n, ")")),
        ("class-static-blocks", n => Wrap(string.Empty, "class A { static {", ";", "}}", n, string.Empty)),
        ("class-extends", n => Wrap("(", "class extends ", "Object", " {}", n, ")")),
        ("class-computed-key", n => Wrap("(", "class { [", "1", "]() {} }", n, ")")),
        ("object-computed-key", n => Wrap("(", "{ [", "1", "]: 1 }", n, ")")),

        // Patterns of regular expressions and JSON, and values as deep as the source that made them.
        ("regexp-groups", n => "/" + Repeat("(", n) + "a" + Repeat(")", n) + "/.test('a')"),
        ("regexp-quantified", n => "new RegExp('" + Repeat("(?:", n) + "a" + Repeat(")*", n) + "').test('a')"),
        ("regexp-lookahead", n => "new RegExp('" + Repeat("(?=", n) + "a" + Repeat(")", n) + "').test('a')"),
        ("regexp-classes", n => "new RegExp('" + Repeat("[", n) + "a" + Repeat("]", n) + "', 'v').test('a')"),
        ("regexp-alternatives", n => "new RegExp('a" + Repeat("|a", n) + "').test('a')"),
        ("json-parse", n => "JSON.parse('" + Repeat("[", n) + Repeat("]", n) + "'); 1"),
        ("json-parse-objects", n => "JSON.parse('" + Repeat("{\"a\":", n) + "1" + Repeat("}", n) + "', (k, v) => v); 1"),
        ("json-stringify", n => "var a = []; for (var i = 0; i < " + n + "; i++) a = [a]; JSON.stringify(a).length"),
        ("value-to-string", n => "var a = []; for (var i = 0; i < " + n + "; i++) a = [a]; String(a)"),
        ("value-thrown", n => "var a = []; for (var i = 0; i < " + n + "; i++) a = [a]; throw a"),
        ("value-in-report", n => "var a = {}; for (var i = 0; i < " + n + "; i++) a = { a }; a.b.c"),
    ];

    /// <summary>Source with type annotations, for the type stripper.</summary>
    internal static readonly (string Name, Func<int, string> Source)[] Typed =
    [
        ("type-arguments", n => Wrap("let a: ", "A<", "B", ">", n, ";")),
        ("type-arrays", n => Wrap("let a: ", "[", "B", "]", n, ";")),
        ("type-objects", n => Wrap("let a: ", "{x:", "B", "}", n, ";")),
        ("type-operators", n => "let a: " + Repeat("keyof ", n) + "B;"),
        ("type-functions", n => "let a: " + Repeat("() => ", n) + "B;"),
        ("type-conditions", n => "let a: " + Repeat("B extends C ? D : ", n) + "E;"),
        ("type-assertions", n => "let a = 1" + Repeat(" as B", n) + ";"),
        ("non-null", n => "let a = b" + Repeat("!", n) + ";"),
        ("typed-new", n => Repeat("new ", n) + "F;"),
        ("decorators", n => Repeat("@ ", n) + "d class A {}"),
        ("declares", n => Repeat("declare ", n) + "const a: B;"),
        ("class-extends", n => Wrap("(", "class extends ", "Object", " {}", n, ")")),
        ("namespaces", n => Wrap(string.Empty, "declare namespace N {", string.Empty, "}", n, string.Empty)),
        ("generic-arrows", n => Repeat("<T,>(x: T) => ", n) + "1"),
        ("typed-patterns", n => Wrap("let ", "[", "a", "]", n, ": B = [];")),
        ("typed-blocks", n => Wrap(string.Empty, "{ let a: B; ", string.Empty, "}", n, string.Empty)),
    ];

    /// <summary>The entry points that take source.</summary>
    internal static readonly string[] Entries =
        ["evaluate", "check", "repair", "repair-broken", "body", "cell", "module", "function", "eval", "prepared", "tree", "explain", "fast-off"];

    /// <summary>Runs one construct through one entry point on a thread with that much stack, and says how it ended.</summary>
    internal static string Run(string source, string entry, int stackKb, CancellationToken ct)
    {
        string outcome = "ran";
        var thread = new Thread(
            () =>
            {
                try
                {
                    Enter(source, entry, ct);
                }
                catch (JsException e)
                {
                    outcome = "error " + First(e.Message);
                }
                catch (Exception e)
                {
                    outcome = e.GetType().Name.EndsWith("LimitException", StringComparison.Ordinal) ? "limit" : "UNEXPECTED " + e.GetType().Name + " " + First(e.Message);
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        return outcome;
    }

    private static void Enter(string source, string entry, CancellationToken ct)
    {
        var limits = new EngineLimits { WallClockMs = 20_000 };
        ScriptEngine Engine(ExecutionMode mode = ExecutionMode.Fast, IJsHost? host = null)
            => new(new ScriptEngineOptions { Limits = limits, Mode = mode, Host = host });

        switch (entry)
        {
            case "evaluate":
                Engine().Evaluate(source, "deep.js", ct);
                break;
            case "check":
                _ = ScriptEngine.Check(source, cancellationToken: ct);
                _ = ScriptEngine.CheckAsyncBody(source, "deep.js", ct);
                break;
            case "repair":
                _ = ScriptEngine.CheckAndRepair(source, cancellationToken: ct);
                break;
            case "repair-broken":
                // One closer too many, and the same text cut off in the middle: both send the source through the repair pass.
                _ = ScriptEngine.CheckAndRepair(source + "\n)", cancellationToken: ct);
                _ = ScriptEngine.CheckAndRepair(source[..(source.Length / 2)], cancellationToken: ct);
                break;
            case "body":
                Engine().EvaluateAsyncBody(source, "deep.js", ct);
                break;
            case "cell":
                Engine().EvaluateCell(source, "deep.js", ct);
                break;
            case "module":
                Engine(host: new InMemoryModuleHost().Add("m", source + "\nexport {};")).EvaluateModule("m", ct);
                break;
            case "function":
                Engine().Evaluate("new Function(\"" + JsonEncodedText.Encode(source) + "\")()", "outer.js", ct);
                break;
            case "eval":
                Engine().Evaluate("eval(\"" + JsonEncodedText.Encode(source) + "\")", "outer.js", ct);
                break;
            case "prepared":
                Engine().Evaluate(PreparedSource.Script(source, "deep.js", ct), ct);
                break;
            case "tree":
                var text = new SourceText(source, "deep.js");
                ParseResult parsed = JsParser.Parse(text, cancellationToken: ct);
                if (parsed.Diagnostics.Count == 0)
                {
                    _ = ScriptEngine.Check(parsed.Program, text, cancellationToken: ct);
                    Engine().Evaluate(parsed.Program, text, ct);
                }

                break;
            case "explain":
                Engine().Evaluate(source + "\n;var missing; missing.name", "deep.js", ct);
                break;
            case "fast-off":
                Engine(ExecutionMode.Friendly).Evaluate(source, "deep.js", ct);
                break;
            case "strip":
                _ = ScriptEngine.StripTypes(source, cancellationToken: ct);
                break;
            default:
                throw new ArgumentException("unknown entry point " + entry, nameof(entry));
        }
    }

    private static string First(string s)
    {
        int end = s.IndexOf('\n', StringComparison.Ordinal);
        s = end < 0 ? s : s[..end];
        return s.Length > 90 ? s[..90] : s;
    }

    private static string Repeat(string s, int n) => new StringBuilder(s.Length * n).Insert(0, s, n).ToString();

    private static string Join(int n, Func<int, string> item, string separator) => string.Join(separator, Enumerable.Range(0, n).Select(item));

    private static string Wrap(string before, string open, string middle, string close, int n, string after)
        => before + Repeat(open, n) + middle + Repeat(close, n) + after;
}
