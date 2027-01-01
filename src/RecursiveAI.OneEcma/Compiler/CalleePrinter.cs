using System.Text;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>
/// How the callee of a failed call, construction or iteration reads in the message. The wording is that of the reference Node, found by
/// running it over every form of expression: the tree is printed, not the source, so spacing, comments and redundant parentheses go,
/// literal arithmetic is already worked out and whatever has no short form reads <c>(intermediate value)</c>.
/// </summary>
internal struct CalleePrinter
{
    private const string Opaque = "(intermediate value)";

    // A message is for reading: past these, and only in text no program writes by hand, the rest reads as an intermediate value. They
    // also bound what compiling a call site costs, since the text is made then.
    private const int MaxDepth = 64;
    private const int MaxLength = 1000;

    private readonly StringBuilder _text;
    private readonly bool _iteration;

    // A text is made for nearly every call site of a function that is compiled, so the thread keeps one builder for them.
    [ThreadStatic]
    private static StringBuilder? s_spare;

    private CalleePrinter(bool iteration)
    {
        _text = s_spare ?? new StringBuilder();
        s_spare = null;
        _iteration = iteration;
    }

    /// <param name="node">The expression.</param>
    /// <param name="iteration">True for the operand of a failed iteration, where calls read as their callees.</param>
    internal static string Print(Node node, bool iteration = false)
    {
        var printer = new CalleePrinter(iteration);
        printer.Add(node, 0);
        string text = printer._text.ToString();
        // A long name can take the text far past MaxLength; such a builder is not worth keeping.
        if (printer._text.Capacity <= 2 * MaxLength)
        {
            s_spare = printer._text.Clear();
        }

        return text;
    }

    private void Add(Node? node, int depth)
    {
        if (node is null || depth > MaxDepth || _text.Length > MaxLength)
        {
            _text.Append(Opaque);
            return;
        }

        if (Literal(node, depth) is { } literal)
        {
            Write(literal);
            return;
        }

        depth++;
        switch (node)
        {
            case Identifier id:
                _text.Append(id.Name);
                break;
            case PrivateIdentifier pi:
                _text.Append('#').Append(pi.Name);
                break;
            case ThisExpression:
                _text.Append("this");
                break;
            case MemberExpression m:
                Member(m, depth);
                break;
            case CallExpression c:
                Add(c.Callee, depth);
                Called();
                break;
            case TaggedTemplate tt:
                Add(tt.Tag, depth);
                Called();
                break;
            case NewExpression n when _iteration:
                Add(n.Callee, depth);
                break;
            case RegExpLiteral r:
                _text.Append('/').Append(r.Pattern).Append('/').Append(r.Flags);
                break;
            case TemplateLiteral t:
                // Only the substitutions are printed, one after another.
                foreach (Expression e in t.Expressions)
                {
                    Add(e, depth);
                }

                break;
            case ImportCall import:
                _text.Append("import(");
                Add(import.Source, depth);
                _text.Append(')');
                break;
            case MetaProperty { Meta: "new" }:
                _text.Append(".new.target");
                break;
            case ArrayLiteral a:
                Array(a.Elements, depth);
                break;
            case ArrayPattern a:
                Array(a.Elements, depth);
                break;
            case ObjectLiteral o:
                Object(o.Properties.Count);
                break;
            case ObjectPattern o:
                Object(o.Properties.Count);
                break;
            case SpreadElement s:
                _text.Append("(...");
                Add(s.Argument, depth);
                _text.Append(')');
                break;
            case RestElement s:
                _text.Append("(...");
                Add(s.Argument, depth);
                _text.Append(')');
                break;
            case SequenceExpression seq:
                _text.Append('(');
                for (int i = 0; i < seq.Expressions.Count; i++)
                {
                    _text.Append(i == 0 ? "" : " , ");
                    Add(seq.Expressions[i], depth);
                }

                _text.Append(')');
                break;
            case BinaryExpression or LogicalExpression:
                Operation(node, depth);
                break;
            case UnaryExpression u:
                _text.Append('(').Append(u.Operator switch
                {
                    UnaryOp.Minus => "-",
                    UnaryOp.Plus => "+",
                    UnaryOp.Not => "!",
                    UnaryOp.BitwiseNot => "~",
                    UnaryOp.Typeof => "typeof ",
                    UnaryOp.Void => "void ",
                    _ => "delete ",
                });
                Add(u.Argument, depth);
                _text.Append(')');
                break;
            case UpdateExpression u:
                string op = u.IsIncrement ? "++" : "--";
                _text.Append('(').Append(u.IsPrefix ? op : "");
                Add(u.Argument, depth);
                _text.Append(u.IsPrefix ? "" : op).Append(')');
                break;
            case AssignmentExpression a:
                Add(a.Left, depth);
                break;
            case ConditionalExpression:
                _text.Append(Opaque).Append(Opaque).Append(Opaque);
                break;
            default:
                // Functions, classes, new, await, yield, super, big integers and an optional chain that is only part of the callee.
                _text.Append(Opaque);
                break;
        }
    }

    private void Called()
    {
        if (!_iteration)
        {
            _text.Append("(...)");
        }
    }

    private void Member(MemberExpression m, int depth)
    {
        Add(m.Object, depth);
        if (m.Property is PrivateIdentifier)
        {
            _text.Append(m.IsOptional ? "?.[" : "[");
            Add(m.Property, depth);
            _text.Append(']');
        }
        else if (!m.Computed || IsString(m.Property))
        {
            _text.Append(m.IsOptional ? "?." : ".");
            _text.Append(m.Property switch
            {
                Identifier p => p.Name,
                StringLiteral s => s.Value,
                TemplateLiteral t => t.Quasis[0].Cooked,
                _ => Opaque,
            });
        }
        else
        {
            _text.Append(m.IsOptional ? "?.[" : "[");
            Add(m.Property, depth);
            _text.Append(']');
        }
    }

    private static bool IsString(Node n) => n is StringLiteral or TemplateLiteral { Expressions.Count: 0 };

    private void Array(IReadOnlyList<Node?> elements, int depth)
    {
        _text.Append('[');
        for (int i = 0; i < elements.Count && _text.Length <= MaxLength; i++)
        {
            _text.Append(i == 0 ? "" : ",");
            Add(elements[i], depth);
        }

        _text.Append(']');
    }

    // Each property, whatever it is, reads as one intermediate value.
    private void Object(int properties)
    {
        _text.Append('{');
        for (int i = 0; i < properties && _text.Length <= MaxLength; i++)
        {
            _text.Append(Opaque);
        }

        _text.Append('}');
    }

    private static (string Text, int Precedence, bool Chains) Operator(Node n) => n switch
    {
        LogicalExpression l => (l.Operator switch { LogicalOp.And => "&&", LogicalOp.Or => "||", _ => "??" }, (int)l.Operator, true),
        BinaryExpression b => b.Operator switch
        {
            BinaryOp.Add => ("+", 10, true),
            BinaryOp.Subtract => ("-", 11, true),
            BinaryOp.Multiply => ("*", 12, true),
            BinaryOp.Divide => ("/", 13, true),
            BinaryOp.Remainder => ("%", 14, true),
            BinaryOp.Exponent => ("**", 15, false),
            BinaryOp.ShiftLeft => ("<<", 16, true),
            BinaryOp.ShiftRight => (">>", 17, true),
            BinaryOp.UnsignedShiftRight => (">>>", 18, true),
            BinaryOp.BitwiseAnd => ("&", 19, true),
            BinaryOp.BitwiseOr => ("|", 20, true),
            BinaryOp.BitwiseXor => ("^", 21, true),
            BinaryOp.Equal => ("==", 22, false),
            BinaryOp.NotEqual => ("!=", 23, false),
            BinaryOp.StrictEqual => ("===", 24, false),
            BinaryOp.StrictNotEqual => ("!==", 25, false),
            BinaryOp.LessThan => ("<", 26, false),
            BinaryOp.LessThanOrEqual => ("<=", 27, false),
            BinaryOp.GreaterThan => (">", 28, false),
            BinaryOp.GreaterThanOrEqual => (">=", 29, false),
            BinaryOp.In => ("in", 30, false),
            _ => ("instanceof", 31, false),
        },
        _ => ("", -1, false),
    };

    private static (Node Left, Node Right) Operands(Node n) => n is BinaryExpression b ? (b.Left, b.Right) : (((LogicalExpression)n).Left, ((LogicalExpression)n).Right);

    // a + b + c reads (a + b + c): a left operand with the same operator is not parenthesised again. A loop, as such chains can be long.
    private void Operation(Node node, int depth)
    {
        (string op, int id, bool chains) = Operator(node);
        var rights = new Stack<Node>();
        Node left = node;
        do
        {
            (left, Node right) = Operands(left);
            rights.Push(right);
        }
        while (chains && Operator(left).Precedence == id && Literal(left, depth) is null && rights.Count <= MaxLength);

        _text.Append('(');
        Add(left, depth);
        while (rights.Count > 0 && _text.Length <= MaxLength)
        {
            _text.Append(' ').Append(op).Append(' ');
            Add(rights.Pop(), depth);
        }

        _text.Append(')');
    }

    private void Write(object literal) => _text.Append(literal switch
    {
        string s => "\"" + s + "\"",
        double d => Ops.NumberToStr(d),
        bool b => b ? "true" : "false",
        _ => "null",
    });

    private static readonly object Null = new();

    /// <summary>The value of a literal, or of the arithmetic on literals that reads as its result; null for anything else.</summary>
    private static object? Literal(Node n, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        switch (n)
        {
            case NumberLiteral number:
                return number.Value;
            case StringLiteral s:
                return s.Value;
            case TemplateLiteral { Expressions.Count: 0 } t:
                return t.Quasis[0].Cooked;
            case BooleanLiteral b:
                return b.Value;
            case NullLiteral:
                return Null;
            case UnaryExpression u:
                object? v = Literal(u.Argument, depth + 1);
                return u.Operator switch
                {
                    UnaryOp.Minus when v is double d => -d,
                    UnaryOp.Plus when v is double d => d,
                    UnaryOp.BitwiseNot when v is double d => (double)~Ops.ToInt32(d),
                    UnaryOp.Not when v is double d => d == 0 || double.IsNaN(d),
                    UnaryOp.Not when v is string s => s.Length == 0,
                    UnaryOp.Not when v is bool b => !b,
                    UnaryOp.Not when v == Null => true,
                    UnaryOp.Not when u.Argument is BigIntLiteral big => big.Value.IsZero,
                    _ => null,
                };
            case BinaryExpression { Left: Expression left } b:
                object? x = Literal(left, depth + 1);
                if (x is not (double or string))
                {
                    return null;
                }

                object? y = Literal(b.Right, depth + 1);
                if (x is string xs)
                {
                    return b.Operator == BinaryOp.Add && y is string ys && xs.Length + ys.Length <= MaxLength ? xs + ys : null;
                }

                return y is double r ? Arithmetic(b.Operator, (double)x, r) : null;
            default:
                return null;
        }
    }

    private static object? Arithmetic(BinaryOp op, double x, double y) => op switch
    {
        BinaryOp.Add => x + y,
        BinaryOp.Subtract => x - y,
        BinaryOp.Multiply => x * y,
        BinaryOp.Divide => x / y,
        BinaryOp.Remainder => x % y,
        BinaryOp.Exponent => double.IsNaN(y) || (Math.Abs(x) == 1 && double.IsInfinity(y)) ? double.NaN : Math.Pow(x, y),
        BinaryOp.ShiftLeft => (double)(Ops.ToInt32(x) << (Ops.ToInt32(y) & 31)),
        BinaryOp.ShiftRight => (double)(Ops.ToInt32(x) >> (Ops.ToInt32(y) & 31)),
        BinaryOp.UnsignedShiftRight => (double)((uint)Ops.ToInt32(x) >> (Ops.ToInt32(y) & 31)),
        BinaryOp.BitwiseAnd => (double)(Ops.ToInt32(x) & Ops.ToInt32(y)),
        BinaryOp.BitwiseOr => (double)(Ops.ToInt32(x) | Ops.ToInt32(y)),
        BinaryOp.BitwiseXor => (double)(Ops.ToInt32(x) ^ Ops.ToInt32(y)),
        _ => null,
    };
}
