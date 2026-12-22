using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    private enum Declares
    {
        Field,
        Overload,
        Method,
        Getter,
        Setter,
    }

    private sealed class Declared(Declares kind, Node name)
    {
        public Declares Kind { get; } = kind;

        public Node Name { get; } = name;

        public bool Reported { get; set; }
    }

    // names one class body declares more than once, placed and worded as tsc does
    private void CheckDuplicateMembers(IClassLike node)
    {
        var members = new Dictionary<(bool Static, string Name), List<Declared>>();
        var constructors = new List<ConstructorDeclaration>();
        foreach (var m in node.Members)
        {
            switch (m)
            {
                case PropertyDeclaration p:
                    Declare(members, p.IsStatic, p.Name, Declares.Field);
                    break;
                case MethodDeclaration f:
                    Declare(members, f.IsStatic, f.Name, f.Body is null ? Declares.Overload : Declares.Method);
                    break;
                case AccessorDeclaration a:
                    Declare(members, a.IsStatic, a.Name, a.IsGetter ? Declares.Getter : Declares.Setter);
                    break;
                case ConstructorDeclaration c:
                    if (c.Body is not null)
                    {
                        constructors.Add(c);
                    }

                    foreach (var parameter in c.Parameters.Where(x => x.IsParameterProperty))
                    {
                        Declare(members, false, parameter.Name, Declares.Field);
                    }

                    break;
            }
        }

        if (constructors.Count > 1)
        {
            foreach (var c in constructors)
            {
                Err("TS2392", "Multiple constructor implementations are not allowed.", c);
            }
        }
    }

    private void Declare(Dictionary<(bool Static, string Name), List<Declared>> members, bool isStatic, Node name, Declares kind)
    {
        string? key = name switch
        {
            LiteralExpression { Kind: LiteralKind.Number } n => NumberText.Of(n.Number),
            ComputedPropertyName { Expression: LiteralExpression { Kind: LiteralKind.Number } n } => NumberText.Of(n.Number),
            _ => PropertyKeyName(name),
        };
        if (key is null)
        {
            return;
        }

        bool isPrivate = name is PrivateIdentifier;
        if (isPrivate && members.ContainsKey((!isStatic, key)))
        {
            Err("TS2804", $"Duplicate identifier '{key}'. Static and instance elements cannot share the same private name.", name);
        }

        if (!members.TryGetValue((isStatic, key), out var earlier))
        {
            members[(isStatic, key)] = [new Declared(kind, name)];
            return;
        }

        var added = new Declared(kind, name);
        bool IsMethod(Declares d) => d is Declares.Method or Declares.Overload;
        bool IsAccessor(Declares d) => d is Declares.Getter or Declares.Setter;

        if (IsMethod(kind) && earlier.All(e => IsMethod(e.Kind)))
        {
            // overloads share a name; only a second body is one too many
            earlier.Add(added);
            var bodies = earlier.Where(e => e.Kind == Declares.Method).ToList();
            if (kind == Declares.Method && bodies.Count > 1)
            {
                foreach (var body in bodies)
                {
                    Report(body, "TS2393", "Duplicate function implementation.");
                }
            }

            return;
        }

        bool pair = IsAccessor(kind) && earlier.All(e => IsAccessor(e.Kind) && e.Kind != kind);
        if (!pair)
        {
            // tsc marks every declaration when a method or accessor collides with what came before, and only the
            // newcomer when it is a field
            string message = $"Duplicate identifier '{File.File.Slice(name.Span)}'.";
            if (IsMethod(kind) || IsAccessor(kind))
            {
                foreach (var e in earlier)
                {
                    Report(e, "TS2300", message);
                }
            }

            Report(added, "TS2300", message);
        }

        earlier.Add(added);
    }

    private void Report(Declared declared, string code, string message)
    {
        if (!declared.Reported)
        {
            declared.Reported = true;
            Err(code, message, declared.Name);
        }
    }
}
