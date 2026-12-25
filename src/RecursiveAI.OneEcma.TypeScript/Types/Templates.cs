using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.TypeScript.Types;

internal sealed partial class TypeStore
{
    /// <summary>Largest union a template literal type may multiply out to.</summary>
    internal const int TemplateUnionLimit = 100_000;

    /// <summary>Longest text a template literal type may join.</summary>
    private const int TemplateTextLimit = 100_000;

    // Stands for a placeholder of a source template while it is matched against a target template.
    private const char Hole = '\uFFFF';

    /// <summary>The template literal type with these literal chunks and the types between them (one more chunk than types).</summary>
    internal TypeSymbol TemplateType(IReadOnlyList<string> texts, IReadOnlyList<TypeSymbol> types)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        long size = 1;
        foreach (var t in types)
        {
            size *= t.Kind == TypeKind.Union && !t.IsUnfilled ? t.Types.Count : 1;
            if (size >= TemplateUnionLimit)
            {
                throw new TypeLimitException("TS2590", "Expression produces a union type that is too complex to represent.");
            }
        }

        for (int i = 0; i < types.Count; i++)
        {
            if (types[i] is { Kind: TypeKind.Union, IsUnfilled: false } || (types[i].Kind == TypeKind.Enum && types[i].Types.Count > 0))
            {
                var parts = new List<TypeSymbol>();
                var copy = types.ToArray();
                foreach (var m in types[i].Types)
                {
                    copy[i] = m;
                    parts.Add(TemplateType(texts, copy.ToArray()));
                }

                return Union(parts);
            }
        }

        var outTexts = new List<string>();
        var outTypes = new List<TypeSymbol>();
        var text = new StringBuilder(texts[0]);
        for (int i = 0; i < types.Count; i++)
        {
            var t = types[i];
            if (t.Kind == TypeKind.Never)
            {
                return Never;
            }

            if (LiteralText(t) is { } s)
            {
                text.Append(s);
            }
            else if (t.Kind == TypeKind.TemplateLiteral)
            {
                text.Append(t.Texts[0]);
                for (int j = 0; j < t.Types.Count; j++)
                {
                    outTexts.Add(text.ToString());
                    outTypes.Add(t.Types[j]);
                    text.Clear().Append(t.Texts[j + 1]);
                }
            }
            else
            {
                outTexts.Add(text.ToString());
                outTypes.Add(t);
                text.Clear();
            }

            text.Append(texts[i + 1]);
            if (text.Length > TemplateTextLimit || outTypes.Count > TemplateUnionLimit)
            {
                throw new TypeLimitException("TS2590", "Template literal type is too long to represent.");
            }
        }

        outTexts.Add(text.ToString());
        if (outTypes.Count == 0)
        {
            return Literal(outTexts[0]);
        }

        if (outTypes.Count == 1 && outTexts[0].Length == 0 && outTexts[1].Length == 0 && outTypes[0].Kind == TypeKind.String)
        {
            return String;
        }

        string key = "tl:" + string.Join(",", outTypes.Select(t => t.Id)) + ":" + string.Concat(outTexts.Select(t => t.Length + ":" + t));
        if (!TryFind(key, out var r))
        {
            Charge(4L * outTexts.Sum(t => (long)t.Length) + EntrySize * (long)outTypes.Count);
            r = new TypeSymbol(this, _nextId++, TypeKind.TemplateLiteral) { Texts = outTexts, Types = outTypes, IsGeneric = outTypes.Any(t => t.IsGeneric) };
            Intern(key, r);
        }

        return r;
    }

    /// <summary>What a literal type contributes to a template, or null when it is not a literal.</summary>
    private static string? LiteralText(TypeSymbol t) => t.Kind switch
    {
        TypeKind.StringLiteral => (string)t.Value!,
        TypeKind.NumberLiteral => NumberText.Of((double)t.Value!),
        TypeKind.BooleanLiteral => (bool)t.Value! ? "true" : "false",
        TypeKind.BigIntLiteral => (string)t.Value!,
        TypeKind.EnumMember => t.Value is double d ? NumberText.Of(d) : t.Value as string,
        TypeKind.Null => "null",
        TypeKind.Undefined => "undefined",
        _ => null,
    };

    /// <summary>
    /// Splits <paramref name="s"/> over the placeholders of a template, as TypeScript infers it: each placeholder takes as little as possible up to
    /// the next literal chunk, and one followed directly by another takes a single character. Null when the chunks do not fit.
    /// </summary>
    private static List<string>? SplitByTemplate(string s, IReadOnlyList<string> texts)
    {
        string head = texts[0], tail = texts[^1];
        if (s.Length < head.Length + tail.Length || !s.StartsWith(head, StringComparison.Ordinal) || !s.EndsWith(tail, StringComparison.Ordinal))
        {
            return null;
        }

        int pos = head.Length, end = s.Length - tail.Length;
        var parts = new List<string>();
        for (int i = 1; i < texts.Count - 1; i++)
        {
            string delim = texts[i];
            if (delim.Length == 0)
            {
                if (pos >= end)
                {
                    return null;
                }

                parts.Add(s.Substring(pos, 1));
                pos++;
                continue;
            }

            int at = s.IndexOf(delim, pos, end - pos, StringComparison.Ordinal);
            if (at < 0)
            {
                return null;
            }

            parts.Add(s[pos..at]);
            pos = at + delim.Length;
        }

        parts.Add(s[pos..end]);
        return parts;
    }

    /// <summary>The text of a string-like type with a marker for each placeholder.</summary>
    private static string WithHoles(TypeSymbol source) =>
        source.Kind != TypeKind.TemplateLiteral ? LiteralText(source) ?? "" : string.Join(Hole, source.Texts);

    /// <summary>Whether every string of the source type (a string literal or template) fits the target template.</summary>
    private bool MatchesTemplate(TypeSymbol source, TypeSymbol template)
    {
        var parts = SplitByTemplate(WithHoles(source), template.Texts);
        if (parts is null)
        {
            return false;
        }

        int hole = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var slot = template.Types[i];
            string p = parts[i];
            int holes = p.Count(c => c == Hole);
            if (p.Length == 1 && holes == 1)
            {
                var from = source.Types[hole];
                if (!(slot.Kind is TypeKind.String or TypeKind.Any || ReferenceEquals(slot, from) || IsAssignable(from, slot)))
                {
                    return false;
                }
            }
            else if (holes > 0)
            {
                if (slot.Kind is not (TypeKind.String or TypeKind.Any))
                {
                    return false;
                }
            }
            else if (!FitsPlaceholder(p, slot))
            {
                return false;
            }

            hole += holes;
        }

        return true;
    }

    private static bool FitsPlaceholder(string s, TypeSymbol slot)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        return slot.Kind switch
        {
            TypeKind.String or TypeKind.Any => true,
            TypeKind.Number => TryNumberText(s, out _),
            TypeKind.BigInt => s.Length > 0 && s.TrimStart('-').All(char.IsAsciiDigit) && s != "-",
            TypeKind.Union => slot.Types.Any(m => FitsPlaceholder(s, m)),
            TypeKind.Intersection => slot.Types.All(m => m.Kind is TypeKind.Object || FitsPlaceholder(s, m)),
            TypeKind.TemplateLiteral => SplitByTemplate(s, slot.Texts) is { } p && p.Select((x, i) => FitsPlaceholder(x, slot.Types[i])).All(b => b),
            _ => LiteralText(slot) == s,
        };
    }

    private static bool TryNumberText(string s, out double d) =>
        double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out d)
        && double.IsFinite(d);

    /// <summary>Infers the type parameters in a template target from a string literal or template source.</summary>
    private void InferFromTemplate(TypeSymbol source, TypeSymbol target, InferenceContext ctx, bool contra, int depth)
    {
        if (source.Kind is not (TypeKind.StringLiteral or TypeKind.TemplateLiteral))
        {
            return;
        }

        var parts = SplitByTemplate(WithHoles(source), target.Texts);
        if (parts is null)
        {
            return;
        }

        int hole = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var pieces = parts[i].Split(Hole);
            var slot = target.Types[i];
            TypeSymbol value;
            if (pieces.Length == 1)
            {
                value = Literal(pieces[0]);
                var want = slot.Kind == TypeKind.TypeParameter ? slot.Constraint : null;
                if (want is not null)
                {
                    foreach (var w in Constituents(want))
                    {
                        if (w.Kind == TypeKind.Number && TryNumberText(pieces[0], out double d) && NumberText.Of(d) == pieces[0])
                        {
                            value = Literal(d);
                        }
                        else if (w.Kind == TypeKind.BooleanLiteral && LiteralText(w) == pieces[0])
                        {
                            value = w;
                        }
                    }
                }
            }
            else if (pieces is ["", ""])
            {
                value = source.Types[hole];
            }
            else
            {
                value = TemplateType(pieces, source.Types.Skip(hole).Take(pieces.Length - 1).ToList());
            }

            hole += pieces.Length - 1;
            InferFrom(value, slot, ctx, contra, depth + 1);
        }
    }

    /// <summary><c>Uppercase</c>, <c>Lowercase</c>, <c>Capitalize</c> and <c>Uncapitalize</c> of a type that is not generic.</summary>
    private TypeSymbol StringMapping(string name, TypeSymbol arg)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        string Map(string s) => name switch
        {
            "Uppercase" => s.ToUpperInvariant(),
            "Lowercase" => s.ToLowerInvariant(),
            "Capitalize" => s.Length == 0 ? s : s[..1].ToUpperInvariant() + s[1..],
            _ => s.Length == 0 ? s : s[..1].ToLowerInvariant() + s[1..],
        };

        switch (arg.Kind)
        {
            case TypeKind.StringLiteral:
                return Literal(Map((string)arg.Value!));
            case TypeKind.Union:
                return Union(arg.Types.Select(a => StringMapping(name, a)));
            case TypeKind.TemplateLiteral:
                {
                    // placeholders keep their own type; only the written text is mapped
                    bool whole = name is "Uppercase" or "Lowercase";
                    var texts = arg.Texts.Select((s, i) => whole || i == 0 ? Map(s) : s).ToList();
                    return TemplateType(texts, arg.Types);
                }
        }

        return arg;
    }

    internal static bool IsStringMapping(string name) => name is "Uppercase" or "Lowercase" or "Capitalize" or "Uncapitalize";
}

/// <summary>A type computation went past one of its limits. The checker reports it with <see cref="Code"/> on the statement.</summary>
public sealed class TypeLimitException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public TypeLimitException(string code, string message)
        : base(message) => Code = code;

    /// <summary>The diagnostic code.</summary>
    public string Code { get; }

    /// <summary>The checker of the module that declares the alias whose expansion was stopped, when one alias is to blame.</summary>
    internal object? DeclaredIn { get; init; }

    /// <summary>Where that alias is named in its module.</summary>
    internal RecursiveAI.OneEcma.TypeScript.Syntax.SourceSpan DeclaredAt { get; init; }
}
