using RecursiveAI.OneEcma.Diagnostics;
using System.Globalization;
using System.Numerics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

internal sealed partial class Parser
{
    /// <summary>
    /// Early errors that stay pending while an expression might still turn out to be a pattern
    /// (ECMA-262 13.15.5.1: <c>CoverInitializedName</c> is only valid in an assignment pattern).
    /// </summary>
    private sealed class CoverErrors
    {
        internal int ShorthandAssign = -1;
        internal int ShorthandAssignEnd = -1;
        internal int DoubleProto = -1;
        internal CoverErrors? NextFree;
    }

    // Every assignment expression needs a fresh record; returning them to a free list keeps a long script from allocating one per expression.
    private CoverErrors? _freeCover;

    private CoverErrors RentCover()
    {
        CoverErrors? c = _freeCover;
        if (c is null)
        {
            return new CoverErrors();
        }

        _freeCover = c.NextFree;
        c.NextFree = null;
        c.ShorthandAssign = -1;
        c.ShorthandAssignEnd = -1;
        c.DoubleProto = -1;
        return c;
    }

    private void ReturnCover(CoverErrors c)
    {
        c.NextFree = _freeCover;
        _freeCover = c;
    }

    // Array and object literals whose last element was `...x,` — an error only if reinterpreted as a pattern.
    private HashSet<int>? _spreadWithTrailingComma;

    private void CheckExpressionErrors(CoverErrors ce, int from = 0)
    {
        if (ce.ShorthandAssign >= from)
        {
            Report("invalid-shorthand-initializer", Messages.InvalidShorthandInit, ce.ShorthandAssign, ce.ShorthandAssignEnd);
            ce.ShorthandAssign = -1;
        }

        if (ce.DoubleProto >= from)
        {
            Report("duplicate-proto", Messages.DuplicateProto, ce.DoubleProto, ce.DoubleProto + 1);
            ce.DoubleProto = -1;
        }
    }

    // ---- entry points ----------------------------------------------------------------------

    private Expression ParseExpression(bool noIn, CoverErrors? cover = null)
    {
        int start = _tok.Start;
        Expression first = ParseAssignment(noIn, cover);
        if (!Is(TokenType.Comma))
        {
            return first;
        }

        var list = new List<Expression> { first };
        while (Eat(TokenType.Comma))
        {
            list.Add(ParseAssignment(noIn, cover));
        }

        return _nodes.SequenceExpression(start, _prevEnd, list);
    }

    private static AssignOp? ToAssignOp(TokenType t) => t switch
    {
        TokenType.Assign => AssignOp.Assign,
        TokenType.PlusAssign => AssignOp.AddAssign,
        TokenType.MinusAssign => AssignOp.SubtractAssign,
        TokenType.StarAssign => AssignOp.MultiplyAssign,
        TokenType.SlashAssign => AssignOp.DivideAssign,
        TokenType.PercentAssign => AssignOp.RemainderAssign,
        TokenType.StarStarAssign => AssignOp.ExponentAssign,
        TokenType.ShlAssign => AssignOp.ShiftLeftAssign,
        TokenType.ShrAssign => AssignOp.ShiftRightAssign,
        TokenType.UShrAssign => AssignOp.UnsignedShiftRightAssign,
        TokenType.AmpAssign => AssignOp.BitwiseAndAssign,
        TokenType.PipeAssign => AssignOp.BitwiseOrAssign,
        TokenType.CaretAssign => AssignOp.BitwiseXorAssign,
        TokenType.AmpAmpAssign => AssignOp.AndAssign,
        TokenType.PipePipeAssign => AssignOp.OrAssign,
        TokenType.QuestionQuestionAssign => AssignOp.CoalesceAssign,
        _ => null,
    };

    /// <summary>ECMA-262 13.15 AssignmentExpression (including arrow functions and yield).</summary>
    // ECMA-262 15.3: ArrowFunction[In] : ArrowParameters => ConciseBody[?In]. An arrow function is recognised deep inside
    // primary-expression parsing, so the In parameter of the enclosing AssignmentExpression is kept here for its body.
    private bool _assignmentNoIn;

    private Expression ParseAssignment(bool noIn, CoverErrors? cover = null)
    {
        Enter();
        bool savedNoIn = _assignmentNoIn;
        _assignmentNoIn = noIn;
        CoverErrors? ownCover = null;
        try
        {
            if (IsContextual("yield") && _fn.IsGenerator)
            {
                return ParseYield(noIn);
            }

            int start = _tok.Start;
            bool own = cover is null;
            CoverErrors ce = cover ?? (ownCover = RentCover());
            int oldShorthand = ce.ShorthandAssign;
            int oldShorthandEnd = ce.ShorthandAssignEnd;
            int oldProto = ce.DoubleProto;
            if (!own)
            {
                ce.ShorthandAssign = -1;
                ce.DoubleProto = -1;
            }

            Expression left = ParseConditional(noIn, ce);
            if (left is FunctionNode { IsArrow: true, IsParenthesized: false })
            {
                RestoreCover(own, ce, oldShorthand, oldShorthandEnd, oldProto);
                return left;
            }

            AssignOp? op = ToAssignOp(_tok.Type);
            if (op is not null)
            {
                Token opTok = _tok;
                Node target;
                if (op == AssignOp.Assign)
                {
                    target = ToAssignableTarget(left, ce, isForHead: false);
                    if (ce.ShorthandAssign >= left.Start && left is ArrayLiteral or ObjectLiteral)
                    {
                        ce.ShorthandAssign = -1;
                    }

                    if (left is ArrayLiteral or ObjectLiteral && !left.IsParenthesized)
                    {
                        ce.DoubleProto = -1;
                    }
                }
                else
                {
                    target = left;
                    CheckSimpleTarget(left, Messages.InvalidAssignTarget, left.Start, left.End, allowCall: op is not (AssignOp.AndAssign or AssignOp.OrAssign or AssignOp.CoalesceAssign));
                }

                Advance();
                Expression right = ParseAssignment(noIn);
                RestoreCover(own, ce, oldShorthand, oldShorthandEnd, oldProto);
                _ = opTok;
                return _nodes.AssignmentExpression(start, right.End, op.Value, target, right);
            }

            if (own)
            {
                CheckExpressionErrors(ce);
            }
            else
            {
                MergeCover(ce, oldShorthand, oldShorthandEnd, oldProto);
            }

            return left;
        }
        finally
        {
            if (ownCover is not null)
            {
                ReturnCover(ownCover);
            }

            _assignmentNoIn = savedNoIn;
            Leave();
        }
    }

    private static void RestoreCover(bool own, CoverErrors ce, int oldShorthand, int oldShorthandEnd, int oldProto)
    {
        if (own)
        {
            return;
        }

        MergeCover(ce, oldShorthand, oldShorthandEnd, oldProto);
    }

    // Keeps the earliest pending error of the enclosing level plus any found at this level.
    private static void MergeCover(CoverErrors ce, int oldShorthand, int oldShorthandEnd, int oldProto)
    {
        if (oldShorthand >= 0)
        {
            ce.ShorthandAssign = oldShorthand;
            ce.ShorthandAssignEnd = oldShorthandEnd;
        }

        if (oldProto >= 0)
        {
            ce.DoubleProto = oldProto;
        }
    }

    private YieldExpression ParseYield(bool noIn)
    {
        int start = _tok.Start;
        if (_fn.YieldPos < 0)
        {
            _fn.YieldPos = start;
        }

        Advance();
        bool delegating = false;
        Expression? arg = null;
        if (!_tok.NewlineBefore)
        {
            if (Eat(TokenType.Star))
            {
                delegating = true;
                arg = ParseAssignment(noIn);
            }
            else if (!(_tok.Type is TokenType.RParen or TokenType.RBracket or TokenType.RBrace or TokenType.Comma
                or TokenType.Colon or TokenType.Semicolon or TokenType.EndOfInput or TokenType.In))
            {
                arg = ParseAssignment(noIn);
            }
        }

        return _nodes.YieldExpression(start, _prevEnd, arg, delegating);
    }

    private Expression ParseConditional(bool noIn, CoverErrors ce)
    {
        int start = _tok.Start;
        Expression test = ParseBinary(0, noIn, ce);
        if (test is FunctionNode { IsArrow: true, IsParenthesized: false })
        {
            return test;
        }

        if (!Is(TokenType.Question))
        {
            return test;
        }

        Advance();
        Expression cons = ParseAssignment(noIn: false);
        Expect(TokenType.Colon);
        Expression alt = ParseAssignment(noIn);
        return _nodes.ConditionalExpression(start, _prevEnd, test, cons, alt);
    }

    // ---- binary operators ------------------------------------------------------------------

    private static int Precedence(TokenType t, bool noIn) => t switch
    {
        TokenType.QuestionQuestion => 1,
        TokenType.PipePipe => 2,
        TokenType.AmpAmp => 3,
        TokenType.Pipe => 4,
        TokenType.Caret => 5,
        TokenType.Amp => 6,
        TokenType.EqEq or TokenType.NotEq or TokenType.EqEqEq or TokenType.NotEqEq => 7,
        TokenType.Lt or TokenType.Gt or TokenType.Le or TokenType.Ge or TokenType.Instanceof => 8,
        TokenType.In => noIn ? -1 : 8,
        TokenType.Shl or TokenType.Shr or TokenType.UShr => 9,
        TokenType.Plus or TokenType.Minus => 10,
        TokenType.Star or TokenType.Slash or TokenType.Percent => 11,
        TokenType.StarStar => 12,
        _ => -1,
    };

    private static BinaryOp ToBinaryOp(TokenType t) => t switch
    {
        TokenType.Pipe => BinaryOp.BitwiseOr,
        TokenType.Caret => BinaryOp.BitwiseXor,
        TokenType.Amp => BinaryOp.BitwiseAnd,
        TokenType.EqEq => BinaryOp.Equal,
        TokenType.NotEq => BinaryOp.NotEqual,
        TokenType.EqEqEq => BinaryOp.StrictEqual,
        TokenType.NotEqEq => BinaryOp.StrictNotEqual,
        TokenType.Lt => BinaryOp.LessThan,
        TokenType.Gt => BinaryOp.GreaterThan,
        TokenType.Le => BinaryOp.LessThanOrEqual,
        TokenType.Ge => BinaryOp.GreaterThanOrEqual,
        TokenType.Instanceof => BinaryOp.Instanceof,
        TokenType.In => BinaryOp.In,
        TokenType.Shl => BinaryOp.ShiftLeft,
        TokenType.Shr => BinaryOp.ShiftRight,
        TokenType.UShr => BinaryOp.UnsignedShiftRight,
        TokenType.Plus => BinaryOp.Add,
        TokenType.Minus => BinaryOp.Subtract,
        TokenType.Star => BinaryOp.Multiply,
        TokenType.Slash => BinaryOp.Divide,
        TokenType.Percent => BinaryOp.Remainder,
        _ => BinaryOp.Exponent,
    };

    /// <summary>Precedence climbing over ECMA-262 13.6 - 13.13; only right-associative <c>**</c> recurses, under the depth guard.</summary>
    private Expression ParseBinary(int minPrec, bool noIn, CoverErrors ce)
    {
        int start = _tok.Start;
        Node left;
        if (Is(TokenType.PrivateName))
        {
            // 13.10: `#x in obj`
            Token pt = _tok;
            Advance();
            left = _nodes.PrivateIdentifier(pt.Start, pt.End, pt.Text!);
            RecordPrivateReference(pt.Text!, new Span(pt.Start, pt.End));
            if (!Is(TokenType.In) || noIn || minPrec > 8)
            {
                Unexpected();
                left = new ErrorExpression(pt.Start, pt.End);
            }
        }
        else
        {
            left = ParseUnary(ce);
            if (left is FunctionNode { IsArrow: true, IsParenthesized: false })
            {
                return (Expression)left;
            }
        }

        while (true)
        {
            TokenType t = _tok.Type;
            int prec = Precedence(t, noIn);
            if (prec < 0 || prec < minPrec)
            {
                break;
            }

            Token opTok = _tok;
            if (t == TokenType.StarStar && left is UnaryExpression or AwaitExpression && !((Expression)left).IsParenthesized)
            {
                Report("unary-before-exponent", Messages.UnaryBeforeExponent, left.Start, left.End);
            }

            Advance();
            Expression right;
            if (t == TokenType.StarStar)
            {
                Enter();
                right = ParseBinary(prec, noIn, ce);
                Leave();
            }
            else
            {
                right = ParseBinary(prec + 1, noIn, ce);
            }

            if (right is FunctionNode { IsArrow: true, IsParenthesized: false })
            {
                Report("unexpected-token", "Unexpected token '=>'", right.Start, right.Start + 1);
            }

            if (t is TokenType.QuestionQuestion or TokenType.PipePipe or TokenType.AmpAmp)
            {
                LogicalOp lop = t == TokenType.QuestionQuestion ? LogicalOp.Coalesce : t == TokenType.PipePipe ? LogicalOp.Or : LogicalOp.And;
                CheckLogicalMixing(lop, left, right, opTok);
                left = _nodes.LogicalExpression(start, right.End, lop, (Expression)left, right);
            }
            else
            {
                left = _nodes.BinaryExpression(start, right.End, ToBinaryOp(t), left, right);
            }
        }

        return (Expression)left;
    }

    // 13.13: `??` cannot be mixed with `||` or `&&` without parentheses.
    private void CheckLogicalMixing(LogicalOp op, Node left, Expression right, in Token opTok)
    {
        if (left is LogicalExpression { IsParenthesized: false } l && (op == LogicalOp.Coalesce) != (l.Operator == LogicalOp.Coalesce))
        {
            Report("logical-mixing", string.Concat("Unexpected token '", _s.AsSpan(opTok.Start, opTok.End - opTok.Start), "'"), opTok.Start, opTok.End);
        }

        if (right is LogicalExpression { IsParenthesized: false } r && (op == LogicalOp.Coalesce) != (r.Operator == LogicalOp.Coalesce))
        {
            int pos = OperatorStart(r);
            string text = r.Operator switch { LogicalOp.Or => "||", LogicalOp.And => "&&", _ => "??" };
            Report("logical-mixing", "Unexpected token '" + text + "'", pos, pos + 2);
        }
    }

    /// <summary>Where the operator of <paramref name="e"/> is written: the first token after its left operand that is not a closing parenthesis.</summary>
    private int OperatorStart(LogicalExpression e)
    {
        Token t = _lex.ScanAhead(e.Left.End);
        while (t.Type == TokenType.RParen)
        {
            t = _lex.ScanAhead(t.End);
        }

        return t.Start;
    }

    // ---- unary and postfix -----------------------------------------------------------------

    private Expression ParseUnary(CoverErrors ce)
    {
        Enter();
        try
        {
            int start = _tok.Start;
            UnaryOp? op = _tok.Type switch
            {
                TokenType.Minus => UnaryOp.Minus,
                TokenType.Plus => UnaryOp.Plus,
                TokenType.Bang => UnaryOp.Not,
                TokenType.Tilde => UnaryOp.BitwiseNot,
                TokenType.Typeof => UnaryOp.Typeof,
                TokenType.Void => UnaryOp.Void,
                TokenType.Delete => UnaryOp.Delete,
                _ => null,
            };
            if (op is not null)
            {
                Advance();
                // An operand is not a cover grammar: `typeof {a = 1}` is an error, not a pattern.
                CoverErrors operandErrors = RentCover();
                Expression arg = ParseUnary(operandErrors);
                CheckExpressionErrors(operandErrors);
                ReturnCover(operandErrors);
                if (op == UnaryOp.Delete)
                {
                    CheckDelete(arg);
                }

                return _nodes.UnaryExpression(start, arg.End, op.Value, arg);
            }

            if (Is(TokenType.PlusPlus) || Is(TokenType.MinusMinus))
            {
                bool inc = Is(TokenType.PlusPlus);
                Advance();
                // An operand is not a cover grammar: `typeof {a = 1}` is an error, not a pattern.
                CoverErrors operandErrors = RentCover();
                Expression arg = ParseUnary(operandErrors);
                CheckExpressionErrors(operandErrors);
                ReturnCover(operandErrors);
                CheckSimpleTarget(arg, Messages.InvalidPrefixTarget, arg.Start, arg.End);
                return _nodes.UpdateExpression(start, arg.End, inc, true, arg);
            }

            if (IsContextual("await") && AwaitIsKeyword())
            {
                return ParseAwait();
            }

            Expression e = ParseLeftHandSide(ce);
            if ((Is(TokenType.PlusPlus) || Is(TokenType.MinusMinus)) && !_tok.NewlineBefore && e is not FunctionNode { IsArrow: true, IsParenthesized: false })
            {
                bool inc = Is(TokenType.PlusPlus);
                CheckSimpleTarget(e, Messages.InvalidPostfixTarget, e.Start, e.End);
                Advance();
                return _nodes.UpdateExpression(start, _prevEnd, inc, false, e);
            }

            return e;
        }
        finally
        {
            Leave();
        }
    }

    private bool AwaitIsKeyword() => _fn.IsAsync;

    private AwaitExpression ParseAwait()
    {
        int start = _tok.Start;
        if (_fn.AwaitPos < 0)
        {
            _fn.AwaitPos = start;
        }

        Advance();
        // An operand is not a cover grammar: `typeof {a = 1}` is an error, not a pattern.
        CoverErrors operandErrors = RentCover();
        Expression arg = ParseUnary(operandErrors);
        CheckExpressionErrors(operandErrors);
        ReturnCover(operandErrors);
        return _nodes.AwaitExpression(start, arg.End, arg);
    }

    private void CheckDelete(Expression arg)
    {
        Expression e = arg;
        if (_strict && e is Identifier)
        {
            Report("strict-delete", Messages.StrictDelete, arg.Start, arg.End);
        }

        // 13.5.1.1: delete of a private reference, also through an optional chain or parentheses.
        Expression inner = e;
        if (inner is ChainExpression ch)
        {
            inner = ch.Expression;
        }

        if (inner is MemberExpression { Property: PrivateIdentifier })
        {
            Report("delete-private", Messages.DeletePrivate, arg.Start, arg.End);
        }
    }

    /// <summary>Whether an expression is a valid target of <c>++</c>, <c>--</c> or a compound assignment (ECMA-262 AssignmentTargetType is simple).</summary>
    private bool CheckSimpleTarget(Expression e, string message, int start, int end, bool allowCall = true)
    {
        switch (e)
        {
            case Identifier id:
                if (_strict && id.Name is "eval" or "arguments")
                {
                    Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
                }

                return true;
            case MemberExpression:
                return true;
            case CallExpression when !_strict && allowCall:
                // Annex B (web compatibility): in sloppy code a call is accepted as a target and throws a ReferenceError when evaluated.
                return true;
            default:
                Report("invalid-assignment-target", message, start, end);
                return false;
        }
    }

    // ---- left-hand-side expressions --------------------------------------------------------

    private Expression ParseLeftHandSide(CoverErrors ce)
    {
        int start = _tok.Start;
        Expression e;
        switch (_tok.Type)
        {
            case TokenType.New:
                e = ParseNew();
                break;
            case TokenType.Super:
                e = ParseSuper();
                break;
            case TokenType.Import:
                e = ParseImportExpression();
                break;
            default:
                e = ParsePrimary(ce);
                if (e is FunctionNode { IsArrow: true, IsParenthesized: false })
                {
                    return e;
                }

                // A literal that is subscripted can no longer become a pattern, so what only a pattern allows is an error now.
                if (e is ObjectLiteral or ArrayLiteral && _tok.Type is TokenType.Dot or TokenType.LBracket or TokenType.QuestionDot or TokenType.LParen or TokenType.Template)
                {
                    CheckExpressionErrors(ce, start);
                }

                break;
        }

        return ParseSubscripts(e, start, noCalls: false);
    }

    private Expression ParseSubscripts(Expression expr, int start, bool noCalls)
    {
        bool optional = false;
        while (true)
        {
            switch (_tok.Type)
            {
                case TokenType.Dot:
                    {
                        Advance();
                        Node prop = ParseMemberName();
                        if (expr is SuperExpression && prop is PrivateIdentifier)
                        {
                            Report("super-private", Messages.SuperUnexpected, prop.Start, prop.End);
                        }

                        expr = _nodes.MemberExpression(start, _prevEnd, expr, prop, false, false);
                        continue;
                    }

                case TokenType.QuestionDot:
                    {
                        if (noCalls)
                        {
                            Report("invalid-optional-new", Messages.InvalidOptionalNew, _tok.Start, _tok.End);
                        }

                        Advance();
                        optional = true;
                        if (Is(TokenType.LParen))
                        {
                            var args = ParseArguments(out _, start);
                            expr = _nodes.CallExpression(start, _prevEnd, expr, args, true, false);
                        }
                        else if (Is(TokenType.LBracket))
                        {
                            Advance();
                            Expression idx = ParseExpression(noIn: false);
                            Expect(TokenType.RBracket);
                            expr = _nodes.MemberExpression(start, _prevEnd, expr, idx, true, true);
                        }
                        else if (Is(TokenType.Template))
                        {
                            Report("invalid-optional-template", Messages.InvalidOptionalTemplate, _tok.Start, _tok.End);
                            TemplateLiteral junk = ParseTemplate(tagged: true);
                            expr = _nodes.TaggedTemplate(start, _prevEnd, expr, junk);
                        }
                        else
                        {
                            Node prop = ParseMemberName();
                            expr = _nodes.MemberExpression(start, _prevEnd, expr, prop, false, true);
                        }

                        continue;
                    }

                case TokenType.LBracket:
                    {
                        Advance();
                        Expression idx = ParseExpression(noIn: false);
                        Expect(TokenType.RBracket);
                        expr = _nodes.MemberExpression(start, _prevEnd, expr, idx, true, false);
                        continue;
                    }

                case TokenType.LParen when !noCalls:
                    {
                        var args = ParseArguments(out _, start);
                        // 13.3.6.1: parentheses keep the reference, so `(eval)(x)` is a direct eval too.
                        bool evalCandidate = expr is Identifier { Name: "eval" };
                        if (evalCandidate)
                        {
                            MarkDirectEval();
                        }

                        NoteCalledInPlace(expr);
                        expr = _nodes.CallExpression(start, _prevEnd, expr, args, false, evalCandidate);
                        continue;
                    }

                case TokenType.Template:
                    {
                        if (optional)
                        {
                            Report("invalid-optional-template", Messages.InvalidOptionalTemplate, _tok.Start, _tok.End);
                        }

                        TemplateLiteral quasi = ParseTemplate(tagged: true);
                        expr = _nodes.TaggedTemplate(start, _prevEnd, expr, quasi);
                        continue;
                    }
            }

            break;
        }

        if (optional)
        {
            expr = _nodes.ChainExpression(start, _prevEnd, expr);
        }

        return expr;
    }

    /// <summary>After <c>.</c> or <c>?.</c>: an IdentifierName (reserved words included) or a private name.</summary>
    private Node ParseMemberName()
    {
        Token t = _tok;
        if (t.Type == TokenType.PrivateName)
        {
            Advance();
            RecordPrivateReference(t.Text!, new Span(t.Start, t.End));
            return _nodes.PrivateIdentifier(t.Start, t.End, t.Text!);
        }

        if (IsIdentifierName(t))
        {
            Advance();
            return Id(t.Start, t.End, NameOf(t));
        }

        Unexpected();
        return Id(t.Start, t.Start, "");
    }

    private string NameOf(in Token t) => t.Text ?? _s.Substring(t.Start, t.End - t.Start);

    /// <summary>True for an Identifier token or a reserved word (an IdentifierName, 12.7).</summary>
    private static bool IsIdentifierName(in Token t) => t.Type == TokenType.Identifier || t.Type >= TokenType.Break;

    private Node[] ParseArguments(out bool trailingComma, int calleeStart)
    {
        // `(` has not been consumed yet.
        trailingComma = false;
        List<Node> args = RentNodes();
        Token open = _tok;
        Advance();
        while (!Is(TokenType.RParen))
        {
            if (Is(TokenType.EndOfInput))
            {
                break;
            }

            int before = _tok.Start;
            if (Is(TokenType.Ellipsis))
            {
                int s = _tok.Start;
                Advance();
                Expression a = ParseAssignment(noIn: false);
                args.Add(_nodes.SpreadElement(s, a.End, a));
            }
            else
            {
                args.Add(ParseAssignment(noIn: false));
            }

            if (Is(TokenType.RParen))
            {
                break;
            }

            if (!Is(TokenType.Comma))
            {
                ReportMissingParen(open, calleeStart, args[^1]);
                if (_tok.Start == before || _tok.Type is TokenType.Semicolon or TokenType.RBrace or TokenType.RBracket or TokenType.EndOfInput)
                {
                    return TakeNodes(args);
                }

                // A value follows without a comma: carry on as if the comma were there.
                continue;
            }

            Advance();
            if (Is(TokenType.RParen))
            {
                trailingComma = true;
            }
        }

        Expect(TokenType.RParen);
        return TakeNodes(args);
    }

    /// <summary>
    /// V8 reports a missing <c>)</c> or <c>,</c> in an argument list at the last token before the offending one.
    /// </summary>
    private void ReportMissingParen(in Token open, int calleeStart, Node previousArgument)
    {
        Token offending = _tok;
        if (offending.Type == TokenType.Invalid)
        {
            return;
        }

        Diagnostic? d = Report("missing-paren-after-args", Messages.MissingParenAfterArgs, _prevStart, _prevEnd, syntactic: true);
        if (d is null)
        {
            return;
        }

        bool valueFollows = offending.Type is TokenType.Identifier or TokenType.String or TokenType.Number or TokenType.BigInt or TokenType.Template
            or TokenType.True or TokenType.False or TokenType.Null or TokenType.This or TokenType.LBracket or TokenType.LBrace;
        string offendingText = _s.Substring(offending.Start, Math.Max(0, offending.End - offending.Start));
        if (valueFollows && offending.NewlineBefore)
        {
            d.PrimaryLabel = "expected `,` before this argument";
            d.SecondaryLabels.Add(new Label(previousArgument.Span, "the previous argument ends here"));
            d.Help.Add("add `,` after `" + SourceOf(previousArgument) + "`");
            NoteInserted(d, _prevEnd, ",");
        }
        else
        {
            bool atEnd = offending.Type == TokenType.EndOfInput;
            d.PrimaryLabel = atEnd ? "expected `,` or `)` before the end of the input" : "expected `,` or `)` before this `" + offendingText + "`";
            d.SecondaryLabels.Add(new Label(new Span(calleeStart, open.End), "the argument list opened here is never closed"));
            if (atEnd)
            {
                d.Help.Add("add `)` at the end of the input");
            }
            else if (offending.Type is TokenType.Semicolon or TokenType.RBrace or TokenType.RBracket)
            {
                // Every group opened on this line and still open at the offending token needs its closer; the help shows the whole run.
                string closers = offending.Type == TokenType.Semicolon ? OpenGroupsOnLine(offending.Start) : ")";
                int from = Math.Max(calleeStart, 0);
                string before = _s.Substring(from, offending.Start - from);
                // A very long statement is shown by its last stretch only: the insertion point is what the reader needs.
                if (before.Length > MaxHelpSnippet)
                {
                    before = "…" + before[^(MaxHelpSnippet - 24)..].TrimStart();
                }

                d.Help.Add("add `" + closers + "` before `" + offendingText + "`: `" + before + closers + offendingText + "`");
            }

            NoteInserted(d, offending.Start, offending.Type == TokenType.Semicolon ? OpenGroupsOnLine(offending.Start) : ")");
        }
    }

    private const int MaxHelpSnippet = 72;

    /// <summary>
    /// The closers, innermost first, for the <c>(</c> and <c>[</c> groups opened on the line of <paramref name="at"/> and still open there.
    /// Falls back to a single <c>)</c> when the line does not say (strings and comments are skipped; a template literal spanning lines is not followed).
    /// </summary>
    private string OpenGroupsOnLine(int at)
    {
        int lineStart = _s.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        var open = new List<char>();
        for (int i = lineStart; i < at; i++)
        {
            char c = _s[i];
            if (c is '"' or '\'' or '`')
            {
                int j = i + 1;
                while (j < at && _s[j] != c)
                {
                    j += _s[j] == '\\' ? 2 : 1;
                }

                i = j;
            }
            else if (c == '/' && i + 1 < at && _s[i + 1] == '/')
            {
                break;
            }
            else if (c is '(' or '[')
            {
                open.Add(c == '(' ? ')' : ']');
            }
            else if (c is ')' or ']' && open.Count > 0)
            {
                open.RemoveAt(open.Count - 1);
            }
        }

        if (open.Count == 0 || open[^1] != ')')
        {
            return ")";
        }

        open.Reverse();
        return new string(open.ToArray());
    }

    /// <summary>
    /// When the next element or property starts on a new line, the likely mistake is a forgotten comma: say where the
    /// previous one ends and what to add.
    /// </summary>
    private void LabelMissingComma(Diagnostic? d, Node previous, string what)
    {
        Token t = _tok;
        bool startsValue = t.Type is TokenType.Identifier or TokenType.String or TokenType.Number or TokenType.BigInt or TokenType.Template
            or TokenType.True or TokenType.False or TokenType.Null or TokenType.This or TokenType.LBracket or TokenType.LBrace
            or TokenType.PrivateName or TokenType.Star;
        if (d is null || !t.NewlineBefore || !startsValue)
        {
            return;
        }

        Node shown = previous is Property { PropertyKind: PropertyKind.Init, Shorthand: false } p ? p.Value : previous;
        d.PrimaryLabel = "expected `,` before this " + what;
        d.SecondaryLabels.Add(new Label(shown.Span, "the previous " + what + " ends here"));
        d.Help.Add("add `,` after `" + SourceOf(shown) + "`");
    }

    private string SourceOf(Node n) => _s.Substring(n.Start, n.End - n.Start);

    private Expression ParseNew()
    {
        int start = _tok.Start;
        Advance(); // new
        if (Is(TokenType.Dot))
        {
            Advance();
            if (IsContextual("target"))
            {
                if (!_fn.AllowNewTarget)
                {
                    Report("new-target", Messages.NewTargetUnexpected, start, _tok.End);
                }

                MarkUsesThis();
                Advance();
                return _nodes.MetaProperty(start, _prevEnd, "new", "target");
            }

            Unexpected();
            return new ErrorExpression(start, _prevEnd);
        }

        int calleeStart = _tok.Start;
        Expression callee;
        if (Is(TokenType.New))
        {
            Enter();
            callee = ParseNew();
            Leave();
        }
        else if (Is(TokenType.Super))
        {
            callee = ParseSuper();
        }
        else if (Is(TokenType.Import))
        {
            Token next = PeekToken();
            if (next.Type == TokenType.LParen)
            {
                Unexpected();
                Advance();
                callee = new ErrorExpression(calleeStart, _prevEnd);
            }
            else
            {
                callee = ParseImportExpression();
            }
        }
        else
        {
            CoverErrors calleeErrors = RentCover();
            callee = ParsePrimary(calleeErrors);
            CheckExpressionErrors(calleeErrors);
            ReturnCover(calleeErrors);
        }

        callee = ParseSubscripts(callee, calleeStart, noCalls: true);
        Node[] args = [];
        if (Is(TokenType.LParen))
        {
            args = ParseArguments(out _, calleeStart);
        }

        return _nodes.NewExpression(start, _prevEnd, callee, args);
    }

    private SuperExpression ParseSuper()
    {
        int start = _tok.Start;
        Token t = _tok;
        Advance();
        if (Is(TokenType.LParen))
        {
            if (!_fn.AllowSuperCall)
            {
                Report("super-unexpected", Messages.SuperUnexpected, t.Start, t.End);
            }
        }
        else if (Is(TokenType.Dot) || Is(TokenType.LBracket))
        {
            if (!_fn.AllowSuperProperty)
            {
                Report("super-unexpected", Messages.SuperUnexpected, t.Start, t.End);
            }
        }
        else
        {
            Report("super-unexpected", Messages.SuperUnexpected, t.Start, t.End);
        }

        MarkUsesThis();
        return _nodes.SuperExpression(start, t.End);
    }

    private Expression ParseImportExpression()
    {
        int start = _tok.Start;
        Advance(); // import
        if (Is(TokenType.Dot))
        {
            Advance();
            if (IsContextual("meta"))
            {
                if (!_module)
                {
                    Report("import-meta", Messages.ImportMetaOutsideModule, start, _tok.End);
                }

                Advance();
                return _nodes.MetaProperty(start, _prevEnd, "import", "meta");
            }

            Unexpected();
            return new ErrorExpression(start, _prevEnd);
        }

        if (!Is(TokenType.LParen))
        {
            Unexpected();
            return new ErrorExpression(start, _prevEnd);
        }

        Advance();
        Expression source = ParseAssignment(noIn: false);
        Expression? options = null;
        if (Eat(TokenType.Comma) && !Is(TokenType.RParen))
        {
            options = ParseAssignment(noIn: false);
            Eat(TokenType.Comma);
        }

        Expect(TokenType.RParen);
        return _nodes.ImportCall(start, _prevEnd, source, options);
    }

    private void MarkUsesThis() => _fn.MarkUsesThis();

    private void MarkUsesArguments() => _fn.MarkUsesArguments();

    // ---- identifiers -----------------------------------------------------------------------

    /// <summary>Checks an identifier token used as an IdentifierReference or label (ECMA-262 13.1.1 Early Errors).</summary>
    private void CheckIdentifierReference(in Token t)
    {
        if (t.Type != TokenType.Identifier)
        {
            return;
        }

        if (!IdentifierRules.IsValid(t.Text!, t.Escaped, _strict, _module, _fn.IsGenerator, _fn.IsAsync, _fn.InStaticBlock, out string code, out string message, out bool awaitIdent))
        {
            Report(code, message, t.Start, t.End);
        }
        else if (awaitIdent && _fn.AwaitIdentPos < 0)
        {
            _fn.AwaitIdentPos = t.Start;
        }
    }

    /// <summary>Checks an identifier token used as a BindingIdentifier (adds the strict-mode <c>eval</c>/<c>arguments</c> rule, 13.1.1).</summary>
    private void CheckBindingIdentifier(in Token t)
    {
        CheckIdentifierReference(t);
        if (_strict && t.Type == TokenType.Identifier && t.Text is "eval" or "arguments")
        {
            Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, t.Start, t.End);
        }
    }

    // ---- primary expressions ---------------------------------------------------------------

    private Expression ParsePrimary(CoverErrors ce)
    {
        Token t = _tok;
        int start = t.Start;
        switch (t.Type)
        {
            case TokenType.Identifier:
                return ParseIdentifierPrimary();
            case TokenType.Number:
                Advance();
                CheckNumberToken(t);
                return _nodes.NumberLiteral(start, t.End, t.Number);
            case TokenType.BigInt:
                Advance();
                return _nodes.BigIntLiteral(start, t.End, ParseBigInt(t.Text!));
            case TokenType.String:
                Advance();
                CheckStringToken(t);
                return _nodes.StringLiteral(start, t.End, t.Text!);
            case TokenType.Template:
                return ParseTemplate(tagged: false);
            case TokenType.True:
                Advance();
                return _nodes.BooleanLiteral(start, t.End, true);
            case TokenType.False:
                Advance();
                return _nodes.BooleanLiteral(start, t.End, false);
            case TokenType.Null:
                Advance();
                return _nodes.NullLiteral(start, t.End);
            case TokenType.This:
                Advance();
                MarkUsesThis();
                return _nodes.ThisExpression(start, t.End);
            case TokenType.Slash:
            case TokenType.SlashAssign:
                return ParseRegExp();
            case TokenType.LParen:
                return ParseParenthesized(ce);
            case TokenType.LBracket:
                return ParseArrayLiteral(ce);
            case TokenType.LBrace:
                return ParseObjectLiteral(ce);
            case TokenType.Function:
                return ParseFunctionExpression(start, isAsync: false);
            case TokenType.Class:
                return ParseClassExpression();
            case TokenType.New:
                return ParseNew();
            default:
                {
                    Diagnostic? d = Unexpected();
                    if (d is not null && t.Type != TokenType.EndOfInput && t.Type != TokenType.Invalid)
                    {
                        d.PrimaryLabel = string.Concat("expected an expression before `", _s.AsSpan(t.Start, t.End - t.Start), "`");
                        AddExpressionHelp(d);
                    }

                    return new ErrorExpression(start, start);
                }
        }
    }

    // Help for a missing operand: names what is incomplete.
    private void AddExpressionHelp(Diagnostic d)
    {
        if (_prevEnd <= 0)
        {
            return;
        }

        // Only a bounded window before the token is searched: scanning the whole prefix for every error
        // would make a long file full of errors quadratic. A leading newline stands for the file start.
        int from = Math.Max(0, _prevEnd - 300);
        string before = string.Concat(from == 0 ? "\n" : "", _s.AsSpan(from, _prevEnd - from));
        System.Text.RegularExpressions.Match decl = System.Text.RegularExpressions.Regex.Match(before, @"[;{}\n]\s*(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*=$");
        if (decl.Success)
        {
            d.Help.Add("give `" + decl.Groups[1].Value + "` a value, or remove the declaration");
        }
        else if (_prevEnd - _prevStart is >= 1 and <= 3 && "+-*/%&|^<>=!?,:".Contains(_s[_prevStart], StringComparison.Ordinal))
        {
            d.Help.Add(string.Concat("complete the expression after `", _s.AsSpan(_prevStart, _prevEnd - _prevStart), "`"));
        }
    }

    private Expression ParseIdentifierPrimary()
    {
        Token t = _tok;
        int start = t.Start;
        if (!t.Escaped && t.Text == "async")
        {
            Token next = PeekToken();
            if (!next.NewlineBefore)
            {
                if (next.Type == TokenType.Function)
                {
                    Advance();
                    return ParseFunctionExpression(start, isAsync: true);
                }

                if (next.Type == TokenType.Identifier)
                {
                    // `async x => ...`
                    Advance();
                    return ParseAsyncArrowSingleParam(start);
                }

                if (next.Type == TokenType.LParen)
                {
                    return ParseAsyncCallOrArrow(start);
                }
            }
        }

        Token after = PeekToken();
        if (after.Type == TokenType.Arrow)
        {
            return ParseArrowFromIdentifier(start);
        }

        CheckIdentifierReference(t);
        Advance();
        if (t.Text == "arguments")
        {
            NoteArgumentsReference(t);
        }

        return Id(start, t.End, t.Text!);
    }

    private void NoteArgumentsReference(in Token t)
    {
        if (_fn.InClassFieldInit)
        {
            Report("arguments-in-field", Messages.ArgumentsInClassField, t.Start, t.End);
        }

        MarkUsesArguments();
    }

    private void CheckNumberToken(in Token t)
    {
        if (_strict)
        {
            if ((t.Flags & TokenFlags.LegacyOctal) != 0)
            {
                Report("octal-literal", Messages.OctalLiteralStrict, t.Start, t.End);
            }
            else if ((t.Flags & TokenFlags.LeadingZeroDecimal) != 0)
            {
                Report("octal-literal", Messages.LeadingZeroStrict, t.Start, t.End);
            }
        }
    }

    private void CheckStringToken(in Token t)
    {
        if (_strict && t.AuxStart >= 0)
        {
            bool eightNine = (t.Flags & TokenFlags.NonOctalEscape) != 0 && (t.Flags & TokenFlags.OctalEscape) == 0;
            Report("octal-escape", eightNine ? Messages.EightNineStrict : Messages.OctalEscapeStrict, t.AuxStart, t.AuxStart + 2);
        }
    }

    private static BigInteger ParseBigInt(string text)
    {
        int radix = 10;
        int from = 0;
        if (text.Length > 2 && text[0] == '0' && (text[1] | 0x20) is 'x' or 'o' or 'b')
        {
            radix = (text[1] | 0x20) switch { 'x' => 16, 'o' => 8, _ => 2 };
            from = 2;
        }

        // Source text can come from eval, so a long literal must be quick and must not outlive a deadline. Its polls are not numbered:
        // a replay may parse text the recording did not (a prepared script), or the other way round.
        ReadOnlySpan<char> digits = text.AsSpan(from);
        if (digits.Length <= BigMath.LongDigits || Agent.CurrentOrNull is not { } ag)
        {
            return BigMath.FromDigits(null, digits, radix, NumberConv.DigitValue);
        }

        bool outer = ag.UnnumberedPolls;
        ag.UnnumberedPolls = true;
        try
        {
            return BigMath.FromDigits(ag, digits, radix, NumberConv.DigitValue);
        }
        finally
        {
            ag.UnnumberedPolls = outer;
        }
    }

    private RegExpLiteral ParseRegExp()
    {
        Token slash = _tok;
        _hasNext = false;
        Token r = _lex.RescanRegExp(slash);
        _tok = r;
        Advance();
        string body = r.Raw!;
        string flags = r.Text!;
        if ((r.Flags & TokenFlags.Unterminated) == 0)
        {
            ValidateRegExp(r, body, flags);
        }

        return _nodes.RegExpLiteral(r.Start, r.End, body, flags);
    }

    private void ValidateRegExp(in Token r, string body, string flags)
    {
        bool flagsOk = true;
        int seen = 0;
        foreach (char c in flags)
        {
            int bit = c switch { 'd' => 1, 'g' => 2, 'i' => 4, 'm' => 8, 's' => 16, 'u' => 32, 'v' => 64, 'y' => 128, _ => 0 };
            if (bit == 0 || (seen & bit) != 0)
            {
                flagsOk = false;
                break;
            }

            seen |= bit;
        }

        if (flagsOk && (seen & 32) != 0 && (seen & 64) != 0)
        {
            flagsOk = false;
        }

        if (!flagsOk)
        {
            Report("invalid-regexp-flags", Messages.InvalidRegExpFlags, r.Start, r.End);
            return;
        }

        // The body starts right after the opening slash; the validator returns spans in source offsets.
        var found = _regExpValidator?.Invoke(body, flags, r.Start + 1);
        if (found is { Count: > 0 })
        {
            var d = found[0];
            Report("invalid-regexp", d.Message, d.Start, d.Start + Math.Max(1, d.Length));
        }
    }

    private TemplateLiteral ParseTemplate(bool tagged)
    {
        int start = _tok.Start;
        var quasis = new List<TemplateElement>();
        var exprs = new List<Expression>();
        while (true)
        {
            Token t = _tok;
            if ((t.Flags & TokenFlags.InvalidEscape) != 0 && !tagged)
            {
                Report("invalid-escape", t.Aux!, t.AuxStart, t.AuxStart + 2);
            }

            bool tail = (t.Flags & TokenFlags.TemplateTail) != 0;
            quasis.Add(_nodes.TemplateElement(t.Start, t.End, t.Text, t.Raw ?? "", tail));
            Advance();
            if (tail)
            {
                break;
            }

            exprs.Add(ParseExpression(noIn: false));
            if (!Is(TokenType.RBrace))
            {
                Diagnostic? d = Unexpected();
                NoteInserted(d, _tok.Start, "}");
                break;
            }

            _hasNext = false;
            _tok = _lex.RescanTemplateContinuation(_tok);
            if (_tok.Type != TokenType.Template)
            {
                break;
            }
        }

        return _nodes.TemplateLiteral(start, _prevEnd, quasis, exprs);
    }

    private ArrayLiteral ParseArrayLiteral(CoverErrors ce)
    {
        int start = _tok.Start;
        Advance();
        List<Node> elements = RentNodes();
        bool spreadTrailing = false;
        while (!Is(TokenType.RBracket))
        {
            if (Is(TokenType.EndOfInput))
            {
                break;
            }

            if (Is(TokenType.Comma))
            {
                Advance();
                elements.Add(null!); // a hole
                continue;
            }

            int before = _tok.Start;
            Node el;
            if (Is(TokenType.Ellipsis))
            {
                int s = _tok.Start;
                Advance();
                Expression a = ParseAssignment(noIn: false, ce);
                el = _nodes.SpreadElement(s, a.End, a);
            }
            else
            {
                el = ParseAssignment(noIn: false, ce);
            }

            elements.Add(el);
            if (Is(TokenType.RBracket))
            {
                break;
            }

            if (!Is(TokenType.Comma))
            {
                Diagnostic? d = Unexpected();
                NoteInserted(d, _prevEnd, ",");
                LabelMissingComma(d, el, "element");
                if (_tok.Start == before || _tok.Type is TokenType.Semicolon or TokenType.RBrace or TokenType.RParen)
                {
                    break;
                }

                continue;
            }

            Advance();
            if (el is SpreadElement && !Is(TokenType.RBracket))
            {
                // `[...a, b]` is a fine literal but never a pattern; only a trailing comma right after is flagged below.
            }

            if (el is SpreadElement && Is(TokenType.RBracket))
            {
                spreadTrailing = true;
            }
        }

        Expect(TokenType.RBracket);
        var lit = _nodes.ArrayLiteral(start, _prevEnd, TakeNodes(elements));
        if (spreadTrailing)
        {
            (_spreadWithTrailingComma ??= []).Add(lit.Start);
        }

        return lit;
    }
}
