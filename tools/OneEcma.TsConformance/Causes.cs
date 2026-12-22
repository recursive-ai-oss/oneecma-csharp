using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>Groups findings under the thing that would have to change, as far as the message and the source line tell.</summary>
internal static partial class Causes
{
    private const string Rejected = "rejected syntax";
    private const string False = "false errors";
    private const string Names = "missing library names";
    private const string Behaviour = "behaviour";

    // Names of the standard library (ECMAScript, DOM, JSX and the compiler's helper types) a test can expect to exist.
    private static readonly HashSet<string> LibraryNames = new(StringComparer.Ordinal)
    {
        "Array", "ArrayBuffer", "ArrayBufferLike", "ArrayBufferView", "ArrayLike", "AsyncIterable", "AsyncIterableIterator", "AsyncIterator", "AsyncGenerator", "AsyncDisposable",
        "Atomics", "Awaited", "BigInt", "BigInt64Array", "BigUint64Array", "Boolean", "CallableFunction", "ClassDecorator", "ClassDecoratorContext", "ClassFieldDecoratorContext",
        "ClassMethodDecoratorContext", "ClassAccessorDecoratorContext", "ClassAccessorDecoratorTarget", "ClassAccessorDecoratorResult", "ClassGetterDecoratorContext", "ClassSetterDecoratorContext",
        "ClassMemberDecoratorContext", "DecoratorContext", "DecoratorMetadata", "ConstructorParameters", "DataView", "Date", "Disposable", "DisposableStack", "Error", "ErrorConstructor",
        "ErrorOptions", "EvalError", "Exclude", "Extract", "FinalizationRegistry", "Float16Array", "Float32Array", "Float64Array", "Function", "FunctionConstructor", "Generator",
        "GeneratorFunction", "IArguments", "ImportAttributes", "ImportMeta", "InstanceType", "Int16Array", "Int32Array", "Int8Array", "Intl", "Iterable", "IterableIterator", "Iterator",
        "IteratorObject", "IteratorResult", "BuiltinIteratorReturn", "ArrayIterator", "MapIterator", "SetIterator", "JSON", "Lowercase", "Map", "MapConstructor", "Math",
        "MethodDecorator", "NewableFunction", "NoInfer", "NonNullable", "Number", "Object", "ObjectConstructor", "Omit", "OmitThisParameter", "ParameterDecorator", "Parameters",
        "Partial", "Pick", "Promise", "PromiseConstructor", "PromiseLike", "PromiseSettledResult", "PropertyDecorator", "PropertyDescriptor", "PropertyDescriptorMap", "PropertyKey",
        "Proxy", "ProxyHandler", "RangeError", "Readonly", "ReadonlyArray", "ReadonlyMap", "ReadonlySet", "Record", "ReferenceError", "Reflect", "RegExp", "RegExpExecArray",
        "RegExpMatchArray", "Required", "ReturnType", "Set", "SharedArrayBuffer", "String", "StringConstructor", "SuppressedError", "Symbol", "SymbolConstructor", "SyntaxError",
        "TemplateStringsArray", "Temporal", "ThisParameterType", "ThisType", "TypeError", "TypedPropertyDescriptor", "URIError", "Uint16Array", "Uint32Array", "Uint8Array",
        "Uint8ClampedArray", "Uncapitalize", "Uppercase", "Capitalize", "WeakMap", "WeakRef", "WeakSet", "globalThis", "eval", "isNaN", "isFinite", "parseInt", "parseFloat",
        "escape", "unescape", "encodeURI", "encodeURIComponent", "decodeURI", "decodeURIComponent", "Infinity", "NaN",
        "AbortController", "AbortSignal", "Blob", "BodyInit", "BufferSource", "ChildNode", "Crypto", "CryptoKey", "Element", "Event", "EventTarget", "File", "FileReader", "FormData",
        "Headers", "HeadersInit", "JSX", "Node", "NodeListOf", "ReadableStream", "Request", "RequestInfo", "RequestInit", "Response", "ResponseInit", "TextDecoder", "TextEncoder",
        "TransformStream", "URL", "URLSearchParams", "WebSocket", "Window", "Worker", "WritableStream", "atob", "btoa", "clearInterval", "clearTimeout", "console", "crypto",
        "DOMException", "MessageEvent", "Document", "document", "fetch", "location", "navigator", "performance", "queueMicrotask", "setInterval", "setTimeout", "structuredClone", "window",
    };

    [GeneratedRegex(@"^(?:HTML\w*Element|SVG\w*|\w+Event)$")]
    private static partial Regex DomName();

    [GeneratedRegex(@"^(?:set(?:UTC)?(?:Date|FullYear|Hours|Milliseconds|Minutes|Month|Seconds|Time)|getTimezoneOffset|getUTC\w+)$")]
    private static partial Regex DateMember();

    [GeneratedRegex(@" \(line \d+\)")]
    private static partial Regex LineNote();

    [GeneratedRegex("'[^']*'")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"^(?:Cannot find (?:name|namespace) '([^']+)')")]
    private static partial Regex MissingName();

    [GeneratedRegex(@"^Property '([^']+)' does not exist on type '([^']+)'")]
    private static partial Regex MissingMember();

    public static IEnumerable<(string Kind, string Cause)> Of(TestResult r)
    {
        if (r.Failure is not null)
        {
            yield return ("failure", $"{r.Failure} in {r.FailureStage}: {r.FailureDetail}");
        }

        if (r.Parse == "false-reject" && r.ParseFindings.Count > 0)
        {
            yield return (Rejected, Syntax(r.ParseFindings[0]));
        }
        else
        {
            foreach (var f in r.FalseErrors)
            {
                foreach (var cause in Check(f))
                {
                    yield return cause;
                }
            }
        }

        if (r.Run is "different" or "not-lowered")
        {
            yield return (Behaviour, Run(r.Run, r.RunDetail ?? ""));
        }
    }

    private static string Plain(string message) => LineNote().Replace(message, "");

    private static string Shape(string code, string message) => code + " " + Worker.Clip(Quoted().Replace(Plain(message), "'_'"), 110);

    private static string Syntax(Finding f)
    {
        if (f.Code.StartsWith("TS9", StringComparison.Ordinal))
        {
            return Plain(f.Message).Replace("Unsupported TypeScript construct: ", "unsupported: ", StringComparison.Ordinal);
        }

        if (f.File.EndsWith(".tsx", StringComparison.Ordinal))
        {
            return "JSX";
        }

        string s = f.Source;
        return s.Contains("import defer", StringComparison.Ordinal) || s.Contains("import /", StringComparison.Ordinal) ? "import defer"
            : s.Contains("import(", StringComparison.Ordinal) && s.Contains("with", StringComparison.Ordinal) ? "import attributes inside an import() type"
            : s.Contains("import()", StringComparison.Ordinal) ? "import() without arguments (recovery)"
            : s.Contains("await using", StringComparison.Ordinal) ? "unsupported: 'await using' declaration"
            : Shape(f.Code, f.Message);
    }

    private static IEnumerable<(string, string)> Check(Finding f)
    {
        string m = f.Message;
        if (f.Source.StartsWith(Worker.Suppressed, StringComparison.Ordinal))
        {
            yield return (False, "@ts-ignore / @ts-expect-error are not honoured");
            yield break;
        }

        if (MissingName().Match(m) is { Success: true } name && (LibraryNames.Contains(name.Groups[1].Value) || DomName().IsMatch(name.Groups[1].Value)))
        {
            yield return (False, "missing library declaration: global value or type");
            yield return (Names, name.Groups[1].Value);
            yield break;
        }

        if (MissingMember().Match(m) is { Success: true } member)
        {
            string property = member.Groups[1].Value;
            string type = member.Groups[2].Value;
            string root = type.EndsWith("[]", StringComparison.Ordinal) ? "Array" : type.Split('<')[0].Replace("typeof ", "", StringComparison.Ordinal);
            root = root is "string" ? "String" : root is "number" ? "Number" : root;
            if (DateMember().IsMatch(property))
            {
                yield return (False, "missing library declaration: member of a built-in type");
                yield return (Names, "Date." + property);
            }
            else if (type == "never")
            {
                yield return (False, "a type wrongly becomes never (narrowing, or mapped/conditional evaluation)");
            }
            else if (type.Contains(" | ", StringComparison.Ordinal))
            {
                yield return (False, "a union is not narrowed (assignment, loop, destructured discriminant)");
            }
            else if (LibraryNames.Contains(root) || DomName().IsMatch(root))
            {
                yield return (False, "missing library declaration: member of a built-in type");
                yield return (Names, root + "." + property);
            }
            else
            {
                yield return (False, "member not found on a type");
            }

            yield break;
        }

        yield return (False, f.Code switch
        {
            "TS2503" when m.Contains("'React'", StringComparison.Ordinal) || m.Contains("'Deno'", StringComparison.Ordinal) => "imports a package that is not installed or not declared (partly the setup)",
            "TS2315" when m.Contains("Array'", StringComparison.Ordinal) => "missing library declaration: typed arrays are not generic",
            "TS2315" => "'not generic': imported or self-constrained generic types lose their parameters",
            _ when f.Code.StartsWith("TS9", StringComparison.Ordinal) => "unsupported in the checker: " + Plain(m).Replace(" is not supported by the type checker.", "", StringComparison.Ordinal),
            "TS2307" when !m.Contains("module '.", StringComparison.Ordinal) && !m.Contains("module '#", StringComparison.Ordinal) => "imports a package that is not installed or not declared (partly the setup)",
            "TS2307" => "module resolution of a relative or # specifier",
            "TS7005" => "no control-flow typing of `let x;` / `const a = []` (implicit any)",
            "TS7022" or "TS7023" => "self-reference from a callback is treated as circular",
            "TS7006" when f.Source.Contains("set ", StringComparison.Ordinal) => "setter parameter is not typed from the getter",
            "TS7006" => "parameter is not contextually typed (implicit any)",
            "TS2362" or "TS2363" or "TS2365" => "arithmetic/comparison operand rules (branded numbers, constrained type parameters, Date)",
            "TS2370" => "rest parameter typed by a generic array type is rejected",
            "TS17011" or "TS2335" => "`super` in static initializers and static blocks is rejected",
            "TS2300" => "declaration merging (class + interface, enum + enum, ...) reports duplicates",
            "TS2322" or "TS2345" when m.Contains("to type 'undefined'", StringComparison.Ordinal) || m.Contains("to type 'null'", StringComparison.Ordinal) => "`let x = undefined` / `null` is not widened",
            "TS2322" or "TS2345" or "TS2741" or "TS2739" or "TS2740" => "assignability: " + Family(m),
            "TS2538" or "TS7053" or "TS2678" or "TS2536" => "indexed access / key types (`string & {}`, mapped types over intersections)",
            "TS2769" => "overload resolution / generic inference",
            "TS2349" or "TS2351" => "call or construct signature not found",
            "TS18046" or "TS18047" or "TS18048" or "TS18049" or "TS2531" or "TS2532" or "TS2533" => "narrowing gap: possibly undefined/null/unknown",
            "TS2540" => "read-only property rules",
            _ when f.Code.Length == 6 && f.Code.StartsWith("TS1", StringComparison.Ordinal) => "grammar error where the baseline has none (mostly recovery in files with expected errors)",
            _ => Shape(f.Code, m),
        });
    }

    private static string Family(string message) =>
        message.Contains(" extends ", StringComparison.Ordinal) ? "conditional types left unresolved"
        : message.Contains("[k in", StringComparison.OrdinalIgnoreCase) || message.Contains("keyof", StringComparison.Ordinal) || message.Contains("{ ... }", StringComparison.Ordinal) ? "mapped, keyof or indexed types"
        : message.Contains("never", StringComparison.Ordinal) ? "a type wrongly becomes never"
        : message.Contains("readonly", StringComparison.Ordinal) ? "readonly arrays and properties"
        : message.Contains("=>", StringComparison.Ordinal) ? "function types"
        : TypeParameter().IsMatch(message) ? "generic type parameters"
        : "other";

    [GeneratedRegex(@"'(?:[A-Z]\d?|T[A-Z]\w*)(?:\[\])?'")]
    private static partial Regex TypeParameter();

    private static string Run(string run, string detail)
    {
        if (run == "not-lowered")
        {
            return "not lowered: " + Worker.Clip(Quoted().Replace(Plain(detail), "'_'"), 90);
        }

        int split = detail.IndexOf(" | lowered: ", StringComparison.Ordinal);
        string left = split < 0 ? detail : detail[..split];
        string right = split < 0 ? "" : detail[(split + 12)..];
        return right.StartsWith("threw ", StringComparison.Ordinal) && !left.Contains("threw ", StringComparison.Ordinal) ? "lowered code " + Worker.Clip(Quoted().Replace(right, "'_'"), 90)
            : right.Contains("!ReferenceError", StringComparison.Ordinal) ? "a top-level binding of the emitted JavaScript does not exist after lowering"
            : right.Contains(":undefined", StringComparison.Ordinal) && !left.Contains(":undefined", StringComparison.Ordinal) ? "an uninitialised class field is defined where the emitted JavaScript has none"
            : "a value or output differs";
    }
}
