using System.Text.Json.Nodes;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Schema;

/// <summary>
/// `TypeSymbol` to JSON Schema (draft 2020-12 subset) for structured output:
/// the same runtime type that drives context assembly and diagnostics, with JSDoc summaries as descriptions.
/// Methods, transient and non-public members are omitted. Recursive types use `$defs` and `$ref`.
/// </summary>
public static class JsonSchema
{
    /// <summary>JSON Schema (draft 2020-12 subset) for <paramref name="type"/>: methods, transient and non-public members are left out.</summary>
    /// <exception cref="NotSupportedException">The type has no schema (a function, for example) or nests too deeply.</exception>
    public static JsonObject From(TypeSymbol type) => Make(type, strict: false);

    /// <summary>
    /// Schema for provider-enforced structured output (OpenAI strict, Anthropic output_config, Gemini): every property is required, a TS-optional
    /// member (`x?: T`, `x: T | undefined`) becomes nullable (`anyOf [T, null]`) so the model can say "absent", every object is closed
    /// (`additionalProperties: false`), `const` is a one-value `enum`, and nothing the providers reject is emitted (no `not`, `allOf`, `if`,
    /// tuples, `uniqueItems`, min/max). The root is always an object: any other root type is wrapped as `{ value: T }` (<see cref="StrictSchema.Wrapped"/>).
    /// Types with no strict form (`any`/`unknown`, tuples, string index signatures, `never`) throw <see cref="NotSupportedException"/>;
    /// the caller then sends <see cref="From"/> non-strict. `TypeValidator` maps null back to absent so the value round-trips as `T`.
    /// </summary>
    public static StrictSchema FromStrict(TypeSymbol type)
    {
        var root = Make(type, strict: true);
        if (root["type"]?.GetValue<string>() == "object" && root["anyOf"] is null)
        {
            return new StrictSchema(root, false);
        }

        var defs = root["$defs"];
        root.Remove("$defs");
        var wrapped = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["value"] = root },
            ["required"] = new JsonArray("value"),
            ["additionalProperties"] = false,
        };
        if (defs is not null)
        {
            wrapped["$defs"] = defs;
        }

        return new StrictSchema(wrapped, true);
    }

    private static JsonObject Make(TypeSymbol type, bool strict)
    {
        try
        {
            return type.Store.Universe.Retry(() => MakeCore(type, strict));
        }
        catch (InsufficientExecutionStackException e)
        {
            throw new NotSupportedException(DeepSource.Message, e);
        }
        catch (TypeLimitException e)
        {
            throw new NotSupportedException(e.Message, e);
        }
    }

    private static JsonObject MakeCore(TypeSymbol type, bool strict)
    {
        var ctx = new Builder(strict);
        var root = ctx.Build(type);
        if (ctx.Defs.Count > 0)
        {
            var defs = new JsonObject();
            foreach (var (k, v) in ctx.Defs)
            {
                defs[k] = v;
            }

            root["$defs"] = defs;
        }

        return root;
    }

    private sealed class Builder(bool strict)
    {
        private const int NestingLimit = 200;

        public Dictionary<string, JsonNode> Defs { get; } = [];

        private readonly List<TypeSymbol> _stack = [];
        private readonly HashSet<int> _recursive = [];
        private readonly Dictionary<int, string> _names = [];

        public JsonObject Build(TypeSymbol t)
        {
            DeepSource.Check();
            switch (t.Kind)
            {
                case TypeKind.String: return new JsonObject { ["type"] = "string" };
                case TypeKind.Number: return new JsonObject { ["type"] = "number" };
                case TypeKind.BigInt: return new JsonObject { ["type"] = "integer" };
                case TypeKind.Null: return new JsonObject { ["type"] = "null" };
                case TypeKind.Any or TypeKind.Unknown:
                    return strict ? throw new NotSupportedException("'any'/'unknown' has no strict JSON Schema.") : [];
                case TypeKind.Undefined or TypeKind.Void or TypeKind.Never:
                    return strict ? throw new NotSupportedException($"'{t}' has no strict JSON Schema.") : new JsonObject { ["not"] = new JsonObject() };
                case TypeKind.StringLiteral: return Const("string", (string)t.Value!);
                case TypeKind.NumberLiteral: return Const("number", (double)t.Value!);
                case TypeKind.BooleanLiteral: return Const("boolean", (bool)t.Value!);
                case TypeKind.EnumMember: return t.Value is string s ? Const("string", s) : Const("number", (double)t.Value!);
                case TypeKind.Enum:
                    {
                        var o = new JsonObject();
                        var values = new JsonArray();
                        foreach (var m in t.Types)
                        {
                            values.Add((JsonNode?)(m.Value is string sv ? JsonValue.Create(sv) : JsonValue.Create((double)m.Value!)));
                        }

                        o["enum"] = values;
                        Describe(o, t.Doc);
                        return o;
                    }

                case TypeKind.Union: return BuildUnion(t);
                case TypeKind.Intersection: return BuildIntersection(t);
                case TypeKind.Tuple: return BuildTuple(t);
                case TypeKind.Object or TypeKind.Interface or TypeKind.Class: return BuildObjectLike(t);
            }

            throw new NotSupportedException($"No JSON Schema for type '{t}' ({t.Kind}).");
        }

        /// <summary>`const` in the plain schema; the providers' strict modes take a one-value `enum` instead.</summary>
        private JsonObject Const(string type, JsonNode value) => strict
            ? new JsonObject { ["type"] = type, ["enum"] = new JsonArray(value) }
            : new JsonObject { ["const"] = value };

        private JsonObject BuildUnion(TypeSymbol t)
        {
            if (ReferenceEquals(t, t.Store.Boolean))
            {
                return new JsonObject { ["type"] = "boolean" };
            }

            var extra = new List<JsonObject>();
            var parts = t.Types.Where(x => x.Kind is not (TypeKind.Undefined or TypeKind.Void)).ToList();
            if (parts.Count == 0)
            {
                return new JsonObject { ["not"] = new JsonObject() };
            }

            bool hasT = parts.Any(x => x.Kind == TypeKind.BooleanLiteral && (bool)x.Value!), hasF = parts.Any(x => x.Kind == TypeKind.BooleanLiteral && !(bool)x.Value!);
            if (hasT && hasF)
            {
                parts = parts.Where(x => x.Kind != TypeKind.BooleanLiteral).ToList();
                extra.Add(new JsonObject { ["type"] = "boolean" });
            }

            // all-literal unions of one base type become an enum
            if (extra.Count == 0 && parts.All(x => x.Kind is TypeKind.StringLiteral))
            {
                return new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(parts.Select(x => JsonValue.Create((string)x.Value!)).ToArray<JsonNode?>()) };
            }

            if (extra.Count == 0 && parts.All(x => x.Kind is TypeKind.NumberLiteral))
            {
                return new JsonObject { ["type"] = "number", ["enum"] = new JsonArray(parts.Select(x => JsonValue.Create((double)x.Value!)).ToArray<JsonNode?>()) };
            }

            if (parts.Count == 1 && extra.Count == 0)
            {
                return Build(parts[0]);
            }

            if (parts.Count == 0 && extra.Count == 1)
            {
                return extra[0];
            }

            return new JsonObject { ["anyOf"] = new JsonArray(parts.Select(p => (JsonNode?)Build(p)).Concat(extra).ToArray()) };
        }

        private JsonObject BuildIntersection(TypeSymbol t)
        {
            var props = new JsonObject();
            var required = new JsonArray();
            foreach (var part in t.Types)
            {
                var s = Build(part);
                if (s["properties"] is JsonObject po)
                {
                    foreach (var kv in po.ToList())
                    {
                        po.Remove(kv.Key);
                        props[kv.Key] = kv.Value;
                    }
                }

                if (s["required"] is JsonArray ra)
                {
                    foreach (var r in ra)
                    {
                        required.Add((JsonNode?)r!.GetValue<string>());
                    }
                }
            }

            var o = new JsonObject { ["type"] = "object", ["properties"] = props };
            if (required.Count > 0)
            {
                o["required"] = required;
            }

            o["additionalProperties"] = false;
            return o;
        }

        private JsonObject BuildTuple(TypeSymbol t)
        {
            if (strict)
            {
                throw new NotSupportedException($"The tuple '{t}' has no strict JSON Schema (prefixItems).");
            }

            var o = new JsonObject { ["type"] = "array" };
            var prefix = new JsonArray();
            JsonObject? rest = null;
            int min = 0;
            for (int i = 0; i < t.Types.Count; i++)
            {
                var e = t.TupleElements[i];
                if (e.IsRest)
                {
                    rest = Build(t.Types[i]);
                    continue;
                }

                prefix.Add((JsonNode?)Build(t.Types[i]));
                if (!e.IsOptional)
                {
                    min++;
                }
            }

            o["prefixItems"] = prefix;
            o["minItems"] = min;
            if (rest is not null)
            {
                o["items"] = rest;
            }
            else
            {
                o["maxItems"] = prefix.Count;
                o["items"] = false;
            }

            return o;
        }

        private JsonObject BuildObjectLike(TypeSymbol t)
        {
            if (t.IsArrayLike && t.Kind != TypeKind.Tuple)
            {
                return new JsonObject { ["type"] = "array", ["items"] = Build(t.ArrayElementType!) };
            }

            var decl = t.Declaration;
            if (decl.ModulePath == "lib" && decl.Name is "Set" or "ReadonlySet" && t.TypeArguments.Count == 1)
            {
                var set = new JsonObject { ["type"] = "array", ["items"] = Build(t.TypeArguments[0]) };
                if (!strict)
                {
                    set["uniqueItems"] = true;
                }

                return set;
            }

            if (decl.ModulePath == "lib" && decl.Name == "Date")
            {
                return new JsonObject { ["type"] = "string", ["format"] = "date-time" };
            }

            if (t.CallSignatures.Count > 0 || t.ConstructSignatures.Count > 0)
            {
                throw new NotSupportedException($"A function type '{t}' has no JSON Schema.");
            }

            bool named = t.Kind is TypeKind.Interface or TypeKind.Class && decl.Name is not null;
            if (_stack.Any(x => ReferenceEquals(x, t)))
            {
                _recursive.Add(t.Id);
                return new JsonObject { ["$ref"] = "#/$defs/" + DefName(t) };
            }

            // a type that grows as it is read has no `$ref` to close it
            if (_stack.Count >= NestingLimit)
            {
                throw new NotSupportedException(DeepSource.Message);
            }

            _stack.Add(t);
            try
            {
                var props = new JsonObject();
                var required = new JsonArray();
                foreach (var m in t.Members.Values)
                {
                    if (m.Kind == MemberKind.Method || m.IsStatic || m.Access != AccessLevel.Public || m.IsPrivateName || m.Doc.IsTransient || m.Name.StartsWith("@@", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var mt = m.Type;
                    if (mt.Kind is TypeKind.Undefined or TypeKind.Void)
                    {
                        continue;
                    }

                    if (mt.CallSignatures.Count > 0 && mt.Kind == TypeKind.Object)
                    {
                        continue;
                    }

                    var ps = Build(mt);
                    var optional = m.IsOptional || Allows(mt, TypeKind.Undefined);
                    if (strict && optional)
                    {
                        ps = Nullable(ps);
                    }

                    Describe(ps, m.Doc);
                    props[m.Name] = ps;
                    if (strict || !optional)
                    {
                        required.Add((JsonNode?)m.Name);
                    }
                }

                var o = new JsonObject { ["type"] = "object", ["properties"] = props };
                if (required.Count > 0)
                {
                    o["required"] = required;
                }

                if (t.StringIndex is { } si)
                {
                    if (strict)
                    {
                        throw new NotSupportedException($"'{t}' has a string index signature; strict schemas are closed objects.");
                    }

                    o["additionalProperties"] = Build(si.ValueType);
                }
                else
                {
                    o["additionalProperties"] = false;
                }

                if (named || t.Doc.Summary.Length > 0)
                {
                    Describe(o, t.Doc.Summary.Length > 0 ? t.Doc : decl.Doc);
                }

                if (_recursive.Contains(t.Id))
                {
                    Defs[DefName(t)] = o;
                    return new JsonObject { ["$ref"] = "#/$defs/" + DefName(t) };
                }

                return o;
            }
            finally
            {
                _stack.RemoveAt(_stack.Count - 1);
            }
        }

        /// <summary>`S` or null: an optional member in a strict schema, where every property must be listed in `required`.</summary>
        private static JsonObject Nullable(JsonObject s)
        {
            var nul = new JsonObject { ["type"] = "null" };
            if (s["anyOf"] is JsonArray any)
            {
                if (!any.Any(x => x is JsonObject xo && xo["type"]?.ToString() == "null"))
                {
                    any.Add((JsonNode?)nul);
                }

                return s;
            }

            if (s["type"]?.ToString() == "null")
            {
                return s;
            }

            return new JsonObject { ["anyOf"] = new JsonArray(s, nul) };
        }

        private string DefName(TypeSymbol t)
        {
            if (!_names.TryGetValue(t.Id, out var n))
            {
                n = (t.Declaration.Name ?? "Type") + (_names.Values.Any(x => x == t.Declaration.Name) ? "_" + t.Id : "");
                _names[t.Id] = n;
            }

            return n;
        }

        private static bool Allows(TypeSymbol t, TypeKind kind) => t.Kind == kind || (t.Kind == TypeKind.Union && t.Types.Any(x => x.Kind == kind));

        private static void Describe(JsonObject o, DocInfo doc)
        {
            if (doc.Summary.Length > 0)
            {
                o["description"] = doc.Summary;
            }
        }
    }
}

/// <summary>A strict-compatible schema; <c>Wrapped</c> means the value travels as <c>{ "value": ... }</c> because the root type is not an object.</summary>
public sealed record StrictSchema(JsonObject Schema, bool Wrapped);
