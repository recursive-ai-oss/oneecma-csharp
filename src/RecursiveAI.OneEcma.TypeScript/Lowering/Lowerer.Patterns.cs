using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;
using Es = RecursiveAI.OneEcma.Syntax;
using F = RecursiveAI.OneEcma.Syntax.SyntaxFactory;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>Binding and assignment patterns.</summary>
internal sealed partial class Lowerer
{
    /// <summary>A declaration target: identifier or destructuring pattern, with defaults and rest.</summary>
    private Es.Node BindingTarget(Expression b)
    {
        DeepSource.Check();
        switch (b)
        {
            case Identifier id:
                return Lower(id);
            case ObjectBindingPattern op:
                {
                    var props = new List<Es.Node>();
                    foreach (var el in op.Elements)
                    {
                        if (el.IsRest)
                        {
                            props.Add(F.RestElement(BindingTarget(el.Name), Sp(el)));
                            continue;
                        }

                        Es.Node value = BindingTarget(el.Name);
                        if (el.Initializer is not null)
                        {
                            value = F.AssignmentPattern(value, Lower(el.Initializer), Sp(el));
                        }

                        if (el.PropertyName is null)
                        {
                            props.Add(F.Property(Es.PropertyKind.Init, F.Identifier(((Identifier)el.Name).Name, Sp(el.Name)), false, value, el.Name is not Identifier { NamespaceQualifier: not null }, Sp(el)));
                        }
                        else
                        {
                            var (k, c) = PropKey(el.PropertyName);
                            props.Add(F.Property(Es.PropertyKind.Init, k, c, value, false, Sp(el)));
                        }
                    }

                    return F.ObjectPattern(props, Sp(op));
                }

            case ArrayBindingPattern ap:
                {
                    var elems = new List<Es.Node?>();
                    foreach (var el in ap.Elements)
                    {
                        if (el is null)
                        {
                            elems.Add(null);
                            continue;
                        }

                        Es.Node t = BindingTarget(el.Name);
                        if (el.Initializer is not null)
                        {
                            t = F.AssignmentPattern(t, Lower(el.Initializer), Sp(el));
                        }

                        elems.Add(el.IsRest ? F.RestElement(t, Sp(el)) : t);
                    }

                    return F.ArrayPattern(elems, Sp(ap));
                }
        }

        return AssignTarget(b);
    }

    /// <summary>The left side of an assignment or a for-in/of head without declaration: a reference or a destructuring assignment pattern.</summary>
    private Es.Node AssignTarget(Expression e)
    {
        DeepSource.Check();
        e = StripTypes(e);
        return e switch
        {
            ObjectLiteral or ArrayLiteral => ToPattern(e),
            MemberExpression or ElementAccessExpression => Spine(e, AccessMode.Write),
            _ => Lower(e),
        };
    }

    private Es.Expression AssignTargetExpr(Expression e) => StripTypes(e) is MemberExpression or ElementAccessExpression ? Spine(StripTypes(e), AccessMode.Write) : Lower(StripTypes(e));

    private Es.Node ToPattern(Expression e)
    {
        DeepSource.Check();
        e = StripTypes(e);
        switch (e)
        {
            case ObjectLiteral o:
                {
                    var props = new List<Es.Node>();
                    foreach (var p in o.Properties)
                    {
                        switch (p)
                        {
                            case PropertyAssignment pa:
                                {
                                    var (k, c) = PropKey(pa.Name);
                                    props.Add(F.Property(Es.PropertyKind.Init, k, c, PatternElement(pa.Value), false, Sp(pa)));
                                    break;
                                }

                            case ShorthandProperty sh:
                                {
                                    Es.Node v = Lower(sh.Name);
                                    if (sh.Initializer is not null)
                                    {
                                        v = F.AssignmentPattern(v, Lower(sh.Initializer), Sp(sh));
                                    }

                                    props.Add(F.Property(Es.PropertyKind.Init, F.Identifier(sh.Name.Name, Sp(sh.Name)), false, v, sh.Name.NamespaceQualifier is null, Sp(sh)));
                                    break;
                                }

                            case SpreadElement sp:
                                props.Add(F.RestElement(ToPattern(sp.Expression), Sp(sp)));
                                break;
                            default:
                                throw new LoweringException($"cannot destructure {p.GetType().Name} at line {p.Span.Line}");
                        }
                    }

                    return F.ObjectPattern(props, Sp(o));
                }

            case ArrayLiteral a:
                return F.ArrayPattern(a.Elements.Select(el => el switch
                {
                    null => null,
                    SpreadElement sp => F.RestElement(ToPattern(sp.Expression), Sp(sp)),
                    _ => PatternElement(el),
                }), Sp(a));
            default:
                return Lower(e);
        }
    }

    private Es.Node PatternElement(Expression v) =>
        StripTypes(v) is AssignmentExpression { Operator: "=" } a
            ? F.AssignmentPattern(ToPattern(a.Left), Lower(a.Right), Sp(a))
            : ToPattern(v);
}
