using System.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.BrowserBundle;

/// <summary>
/// The only place in this package that produces JavaScript text: it prints a type-stripped ES module to serve to a browser. Running
/// code in the engine never goes through it; lowering builds syntax trees directly from the typed tree.
/// </summary>
public static partial class BrowserJsPrinter
{
    /// <summary>Prints <paramref name="file"/> as type-stripped ES module JavaScript. The file must have no syntax errors.</summary>
    /// <exception cref="InvalidOperationException">The file has something the printer cannot write, or nests too deeply.</exception>
    public static string Print(SourceFileNode file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return DeepSource.CanSwitch && file.NeedsLargeStack
            ? DeepSource.Run(() => PrintHere(file))
            : PrintHere(file);
    }

    private static string PrintHere(SourceFileNode file)
    {
        try
        {
            return new Printer(file).Run();
        }
        catch (InsufficientExecutionStackException e)
        {
            throw new InvalidOperationException(DeepSource.Message, e);
        }
    }

    /// <summary>
    /// Runtime shim inlined (once, only when a decorator is present) at the top of a bundle. Semantics: member decorators run
    /// bottom-to-top before class decorators, receive `(value, context)` with `kind`, `name`, `static`, `private`, `metadata` and
    /// `addInitializer`; returned functions replace methods/getters/setters/classes; returned initializers of instance fields are applied.
    /// Limits: `addInitializer` callbacks run once after the class is defined (not per instance); static-field initializer mappers and
    /// private-member replacement are not applied; parameter decorators are dropped.
    /// </summary>
    public const string DecoratorShim = """
        const __tsFields = new WeakMap();
        const __tsPending = new WeakMap();
        const __tsField = (self, name, value) => {
          for (let c = self.constructor; c; c = Object.getPrototypeOf(c)) {
            const fns = __tsFields.get(c)?.get(name);
            if (fns) { for (const f of fns) value = f.call(self, value); return value; }
          }
          return value;
        };
        const __tsDecorate = (cls) => {
          const spec = __tsPending.get(cls)();
          __tsPending.delete(cls);
          const metadata = Object.create(null);
          const after = [];
          const mk = (kind, name, isStatic, isPrivate) => ({ kind, name, static: isStatic, private: isPrivate, metadata, addInitializer: (fn) => { after.push(fn); } });
          for (const [kind, name, isStatic, isPrivate, decs] of spec.members) {
            const target = isStatic ? cls : cls.prototype;
            const ctx = mk(kind, name, isStatic, isPrivate);
            const d = isPrivate || kind === 'field' ? undefined : Object.getOwnPropertyDescriptor(target, name);
            if (kind === 'field') {
              if (isStatic) { for (let i = decs.length - 1; i >= 0; i--) decs[i](undefined, ctx); continue; }
              let reg = __tsFields.get(cls); if (!reg) __tsFields.set(cls, reg = new Map());
              const list = reg.get(name) ?? []; reg.set(name, list);
              for (let i = decs.length - 1; i >= 0; i--) { const r = decs[i](undefined, ctx); if (typeof r === 'function') list.push(r); }
            } else if (kind === 'accessor') {
              if (!d) { for (let i = decs.length - 1; i >= 0; i--) decs[i](undefined, ctx); continue; }
              let acc = { get: d.get, set: d.set };
              for (let i = decs.length - 1; i >= 0; i--) { const r = decs[i](acc, ctx); if (r) acc = { get: r.get ?? acc.get, set: r.set ?? acc.set }; }
              Object.defineProperty(target, name, { ...d, get: acc.get, set: acc.set });
            } else {
              if (!d) { for (let i = decs.length - 1; i >= 0; i--) decs[i](undefined, ctx); continue; }
              const slot = kind === 'method' ? 'value' : kind === 'getter' ? 'get' : 'set';
              let fn = d[slot];
              for (let i = decs.length - 1; i >= 0; i--) { const r = decs[i](fn, ctx); if (typeof r === 'function') fn = r; }
              Object.defineProperty(target, name, { ...d, [slot]: fn });
            }
          }
          let result = cls;
          const cctx = { kind: 'class', name: cls.name, metadata, addInitializer: (fn) => { after.push(fn); } };
          for (let i = spec.class.length - 1; i >= 0; i--) { const r = spec.class[i](result, cctx); if (typeof r === 'function') result = r; }
          if (Symbol.metadata) Object.defineProperty(result, Symbol.metadata, { value: metadata, configurable: true });
          for (const fn of after) fn.call(result);
          return result;
        };
        """;

    private sealed partial class Printer
    {
        private readonly SourceFileNode _file;
        private readonly StringBuilder _sb = new();
        private const int MaxIndent = 32;
        private int _indent;
        private bool _lineStart = true;
        private HashSet<string>? _enumMembers;
        private string? _enumName;
        private readonly HashSet<string> _typeOnlyNames = [];
        private bool _usesDecorators;
        private int _anon;

        public Printer(SourceFileNode file)
        {
            _file = file;
            foreach (var s in file.Statements)
            {
                if (s is InterfaceDeclaration i)
                {
                    _typeOnlyNames.Add(i.Name.Name);
                }
                else if (s is TypeAliasDeclaration t)
                {
                    _typeOnlyNames.Add(t.Name.Name);
                }
            }
        }

        public string Run()
        {
            PlanNamespaces(_file.Statements);
            foreach (var s in _file.Statements)
            {
                PStmt(s);
            }

            string body = _sb.ToString();
            return _usesDecorators ? DecoratorShim + "\n" + body : body;
        }

        // ---------- output ----------

        private void W(string s)
        {
            if (_lineStart && s.Length > 0)
            {
                // stops growing far in, or deeply nested source would print as mostly spaces
                _sb.Append(' ', Math.Min(_indent, MaxIndent) * 2);
                _lineStart = false;
            }

            _sb.Append(s);
        }

        private void NL()
        {
            _sb.Append('\n');
            _lineStart = true;
        }

        // ---------- statements ----------

        private bool IsErased(Statement s) => s switch
        {
            InterfaceDeclaration or TypeAliasDeclaration or NamespaceExportDeclaration => true,
            NamespaceDeclaration n => !Runs(n),
            ImportAliasDeclaration a => !KeepsAlias(a),
            Declaration d when d.IsAmbient => true,
            FunctionDeclaration { Body: null } => true,
            _ => false,
        };

        private void PStmt(Statement s)
        {
            DeepSource.Check();
            if (IsErased(s))
            {
                return;
            }

            switch (s)
            {
                case EmptyStatement:
                    return;
                case NamespaceDeclaration ns:
                    PNamespace(ns);
                    return;
                case ImportAliasDeclaration ia:
                    PImportAlias(ia);
                    return;
                case ExportAssignment xa:
                    W("export default ");
                    PExpr(xa.Expression);
                    W(";");
                    NL();
                    return;
                case VariableStatement exported when exported.IsExported && _namespace is not null:
                    PNamespaceVariables(exported);
                    return;
                case ExpressionStatement es:
                    {
                        var inner = StripTypes(es.Expression);
                        bool wrap = inner is ObjectLiteral or FunctionExpression or ClassExpression || StartsWithBrace(inner);
                        if (wrap)
                        {
                            W("(");
                        }

                        PExpr(es.Expression);
                        if (wrap)
                        {
                            W(")");
                        }

                        W(";");
                        NL();
                        return;
                    }

                case Block b:
                    PBlock(b);
                    NL();
                    return;
                case VariableStatement vs:
                    if (Exports(vs))
                    {
                        W("export ");
                    }

                    PVarList(vs.List);
                    W(";");
                    NL();
                    return;
                case FunctionDeclaration fd:
                    if (Exports(fd))
                    {
                        W("export ");
                        if ((fd.Modifiers & Modifiers.Default) != 0)
                        {
                            W("default ");
                        }
                    }

                    PFunctionHead(fd.IsAsync, fd.IsGenerator, fd.Name?.Name, fd.Parameters);
                    W(" ");
                    PBlock(fd.Body!);
                    NL();
                    return;
                case ClassDeclaration cd:
                    PClassDeclaration(cd);
                    return;
                case EnumDeclaration ed:
                    PEnum(ed);
                    return;
                case ImportDeclaration imp:
                    PImport(imp);
                    return;
                case ExportNamedDeclaration en:
                    PExportNamed(en);
                    return;
                case ExportAllDeclaration ea:
                    if (ea.IsTypeOnly)
                    {
                        return;
                    }

                    W("export *");
                    if (ea.Alias is not null)
                    {
                        W(" as ");
                        PModuleName(ea.Alias);
                    }

                    W($" from {ea.SourceRaw};");
                    NL();
                    return;
                case ExportDefaultExpression ed2:
                    W("export default ");
                    PExpr(ed2.Expression);
                    W(";");
                    NL();
                    return;
                case IfStatement ifs:
                    W("if (");
                    PExpr(ifs.Test);
                    W(") ");
                    PBody(ifs.Consequent);
                    if (ifs.Alternate is not null)
                    {
                        W("else ");
                        PBody(ifs.Alternate);
                    }

                    return;
                case ForStatement fs:
                    W("for (");
                    if (fs.Init is VariableDeclarationList il)
                    {
                        PVarList(il);
                    }
                    else if (fs.Init is Expression ie)
                    {
                        PExpr(ie);
                    }

                    W("; ");
                    if (fs.Test is not null)
                    {
                        PExpr(fs.Test);
                    }

                    W("; ");
                    if (fs.Update is not null)
                    {
                        PExpr(fs.Update);
                    }

                    W(") ");
                    PBody(fs.Body);
                    return;
                case ForInStatement fi:
                    W("for (");
                    PForLeft(fi.Left);
                    W(" in ");
                    PExpr(fi.Right);
                    W(") ");
                    PBody(fi.Body);
                    return;
                case ForOfStatement fo:
                    W(fo.IsAwait ? "for await (" : "for (");
                    PForLeft(fo.Left);
                    W(" of ");
                    PExpr(fo.Right);
                    W(") ");
                    PBody(fo.Body);
                    return;
                case WhileStatement ws:
                    W("while (");
                    PExpr(ws.Test);
                    W(") ");
                    PBody(ws.Body);
                    return;
                case DoWhileStatement dw:
                    W("do ");
                    if (dw.Body is Block db)
                    {
                        PBlock(db);
                        W(" ");
                    }
                    else
                    {
                        NL();
                        _indent++;
                        PEmbedded(dw.Body);
                        _indent--;
                    }

                    W("while (");
                    PExpr(dw.Test);
                    W(");");
                    NL();
                    return;
                case ReturnStatement rs:
                    W("return");
                    if (rs.Argument is not null)
                    {
                        W(" ");
                        PExpr(rs.Argument);
                    }

                    W(";");
                    NL();
                    return;
                case BreakStatement bs:
                    W(bs.Label is null ? "break;" : $"break {bs.Label.Name};");
                    NL();
                    return;
                case ContinueStatement cs:
                    W(cs.Label is null ? "continue;" : $"continue {cs.Label.Name};");
                    NL();
                    return;
                case ThrowStatement ts:
                    W("throw ");
                    PExpr(ts.Argument);
                    W(";");
                    NL();
                    return;
                case TryStatement tr:
                    W("try ");
                    PBlock(tr.Block);
                    if (tr.Handler is not null)
                    {
                        W(" catch");
                        if (tr.Handler.Param is not null)
                        {
                            W(" (");
                            PBinding(tr.Handler.Param);
                            W(")");
                        }

                        W(" ");
                        PBlock(tr.Handler.Body);
                    }

                    if (tr.Finalizer is not null)
                    {
                        W(" finally ");
                        PBlock(tr.Finalizer);
                    }

                    NL();
                    return;
                case SwitchStatement sw:
                    W("switch (");
                    PExpr(sw.Discriminant);
                    W(") {");
                    NL();
                    _indent++;
                    foreach (var c in sw.Cases)
                    {
                        if (c.Test is null)
                        {
                            W("default:");
                        }
                        else
                        {
                            W("case ");
                            PExpr(c.Test);
                            W(":");
                        }

                        NL();
                        _indent++;
                        foreach (var st in c.Consequent)
                        {
                            PStmt(st);
                        }

                        _indent--;
                    }

                    _indent--;
                    W("}");
                    NL();
                    return;
                case LabeledStatement ls:
                    W(ls.Label.Name + ": ");
                    PEmbedded(ls.Body);
                    return;
                case DebuggerStatement:
                    W("debugger;");
                    NL();
                    return;
                case WithStatement wi:
                    W("with (");
                    PExpr(wi.Object);
                    W(") ");
                    PBody(wi.Body);
                    return;
            }

            throw new InvalidOperationException($"Printer: unhandled statement {s.GetType().Name} at {s.Span}");
        }

        private void PBody(Statement s)
        {
            if (s is Block b)
            {
                PBlock(b);
                NL();
            }
            else
            {
                NL();
                _indent++;
                PEmbedded(s);
                _indent--;
            }
        }

        // a statement that another one needs: an empty one is left out of a list, but not out of here
        private void PEmbedded(Statement s)
        {
            if (s is EmptyStatement)
            {
                W(";");
                NL();
                return;
            }

            PStmt(s);
        }

        private void PBlock(Block b, IEnumerable<string>? prelude = null)
        {
            if (b.Statements.Count == 0 && prelude is null)
            {
                W("{}");
                return;
            }

            W("{");
            NL();
            _indent++;
            if (prelude is not null)
            {
                foreach (string l in prelude)
                {
                    W(l);
                    NL();
                }
            }

            foreach (var s in b.Statements)
            {
                PStmt(s);
            }

            _indent--;
            W("}");
        }

        private void PForLeft(Node left)
        {
            if (left is VariableDeclarationList l)
            {
                PVarList(l);
            }
            else if (left is Expression e)
            {
                PExpr(e);
            }
        }

        private void PVarList(VariableDeclarationList l)
        {
            W(l.Kind switch { VariableKind.Var => "var ", VariableKind.Let => "let ", VariableKind.Using => "using ", VariableKind.AwaitUsing => "await using ", _ => "const " });
            for (int i = 0; i < l.Declarations.Count; i++)
            {
                if (i > 0)
                {
                    W(", ");
                }

                var d = l.Declarations[i];
                PBinding(d.Name);
                if (d.Initializer is not null)
                {
                    W(" = ");
                    PExpr(d.Initializer);
                }
            }
        }

        private static Expression StripTypes(Expression e)
        {
            while (true)
            {
                switch (e)
                {
                    case AsExpression a: e = a.Expression; break;
                    case SatisfiesExpression s: e = s.Expression; break;
                    case NonNullExpression n: e = n.Expression; break;
                    case TypeAssertionExpression t: e = t.Expression; break;
                    default: return e;
                }
            }
        }

        // `({}).x` etc. is parenthesised in the source already; this catches leftmost-brace cases created by erased wrappers.
        private static bool StartsWithBrace(Expression e) => DeepSource.Checked(e) switch
        {
            MemberExpression m => StartsWithBrace(StripTypes(m.Object)) || StripTypes(m.Object) is ObjectLiteral or FunctionExpression or ClassExpression,
            ElementAccessExpression m => StartsWithBrace(StripTypes(m.Object)) || StripTypes(m.Object) is ObjectLiteral or FunctionExpression or ClassExpression,
            CallExpression c => StripTypes(c.Callee) is ObjectLiteral or FunctionExpression or ClassExpression || StartsWithBrace(StripTypes(c.Callee)),
            _ => false,
        };

        // ---------- modules ----------

        private void PModuleName(Node n)
        {
            if (n is Identifier i)
            {
                W(i.Name);
            }
            else if (n is LiteralExpression l)
            {
                W(l.Raw);
            }
        }

        private void PImport(ImportDeclaration imp)
        {
            if (imp.IsTypeOnly)
            {
                return;
            }

            bool sideEffectOnly = imp.DefaultName is null && imp.NamespaceName is null && !imp.HasNamedClause;
            string? def = imp.DefaultName is not null && _file.ValueReferences.Contains(imp.DefaultName.Name) ? imp.DefaultName.Name : null;
            string? ns = imp.NamespaceName is not null && _file.ValueReferences.Contains(imp.NamespaceName.Name) ? imp.NamespaceName.Name : null;
            var named = imp.Named.Where(s => !s.IsTypeOnly && _file.ValueReferences.Contains(s.Local.Name)).ToList();
            if (!sideEffectOnly && def is null && ns is null && named.Count == 0)
            {
                return; // everything imported was only used as a type
            }

            W("import ");
            if (!sideEffectOnly)
            {
                var parts = new List<string>();
                if (def is not null)
                {
                    parts.Add(def);
                }

                if (ns is not null)
                {
                    parts.Add("* as " + ns);
                }

                if (named.Count > 0)
                {
                    var items = named.Select(s =>
                    {
                        string imported = s.ImportedName is LiteralExpression l ? l.Raw : s.Imported!.Name;
                        return imported == s.Local.Name && s.ImportedName is not LiteralExpression ? imported : $"{imported} as {s.Local.Name}";
                    });
                    parts.Add("{ " + string.Join(", ", items) + " }");
                }

                W(string.Join(", ", parts));
                W(" from ");
            }

            W(imp.SourceRaw + ";");
            NL();
        }

        private void PExportNamed(ExportNamedDeclaration en)
        {
            if (en.IsTypeOnly)
            {
                return;
            }

            var specs = en.Specifiers.Where(s => !s.IsTypeOnly && (en.Source is not null || s.Local is not Identifier i || !_typeOnlyNames.Contains(i.Name))).ToList();
            if (specs.Count == 0 && en.Specifiers.Count > 0)
            {
                return;
            }

            W("export { ");
            for (int i = 0; i < specs.Count; i++)
            {
                if (i > 0)
                {
                    W(", ");
                }

                PModuleName(specs[i].Local);
                if (specs[i].Exported is not null)
                {
                    W(" as ");
                    PModuleName(specs[i].Exported!);
                }
            }

            W(" }");
            if (en.SourceRaw is not null)
            {
                W(" from " + en.SourceRaw);
            }

            W(";");
            NL();
        }

        // ---------- enums ----------

        private void PEnum(EnumDeclaration ed)
        {
            string name = ed.Name.Name;
            if (!_mergedEnums.Contains(ed))
            {
                if (Exports(ed))
                {
                    W("export ");
                }

                W($"var {name};");
                NL();
            }
            else if (_declaring.Contains(ed))
            {
                DeclareShared(ed, name);
            }

            W($"(function ({name}) {{");
            NL();
            _indent++;
            var members = new HashSet<string>(_enumParts.TryGetValue(ed, out var every) ? every : ed.Members.Select(m => EnumKey(m.Name)));
            var consts = new Dictionary<string, object>();
            object? prev = null; // double | string | null when unknown
            bool prevKnown = true; // false after a non-constant initializer
            string? prevName = null;
            var saveMembers = _enumMembers;
            var saveName = _enumName;
            _enumMembers = members;
            _enumName = name;
            foreach (var m in ed.Members)
            {
                string key = EnumKey(m.Name);
                string quoted = JsString(key);
                object? value;
                if (m.Initializer is not null)
                {
                    value = ConstEval(m.Initializer, consts);
                }
                else if (prevName is null)
                {
                    value = 0.0;
                }
                else if (prevKnown && prev is double pd)
                {
                    value = pd + 1;
                }
                else
                {
                    value = null;
                }

                if (value is string sv)
                {
                    W($"{name}[{quoted}] = {JsString(sv)};");
                }
                else if (value is double dv)
                {
                    string lit = FormatNumber(dv);
                    W($"{name}[{name}[{quoted}] = {lit}] = {quoted};");
                }
                else
                {
                    // non-constant: evaluate at runtime
                    W($"{name}[{name}[{quoted}] = ");
                    if (m.Initializer is not null)
                    {
                        PExpr(m.Initializer);
                    }
                    else
                    {
                        W($"{name}[{JsString(prevName ?? "")}] + 1");
                    }

                    W($"] = {quoted};");
                }

                NL();
                if (value is not null)
                {
                    consts[key] = value;
                }

                prev = value;
                prevKnown = value is not null;
                prevName = key;
            }

            _enumMembers = saveMembers;
            _enumName = saveName;
            _indent--;
            W($"}})({name} || ({name} = {{}}));");
            NL();
        }

        private static string EnumKey(Node n) => n switch { Identifier i => i.Name, LiteralExpression l => l.Value, _ => "" };

        private static string FormatNumber(double d) =>
            d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture) : d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        private static object? ConstEval(Expression e, Dictionary<string, object> consts)
        {
            DeepSource.Check();
            switch (e)
            {
                case LiteralExpression { Kind: LiteralKind.Number } n:
                    return n.Number;
                case LiteralExpression { Kind: LiteralKind.String } s:
                    return s.Value;
                case ParenthesizedExpression p:
                    return ConstEval(p.Expression, consts);
                case TemplateExpression t:
                    {
                        var text = new StringBuilder(t.Quasis[0].Cooked);
                        for (int i = 0; i < t.Expressions.Count; i++)
                        {
                            if (ConstEval(t.Expressions[i], consts) is not string part)
                            {
                                return null;
                            }

                            text.Append(part).Append(t.Quasis[i + 1].Cooked);
                        }

                        return text.ToString();
                    }
                case Identifier id when consts.TryGetValue(id.Name, out var v):
                    return v;
                case MemberExpression { Property: Identifier pn } when consts.TryGetValue(pn.Name, out var v2):
                    return v2;
                case UnaryExpression u when ConstEval(u.Operand, consts) is double d:
                    return u.Operator switch { "-" => -d, "+" => d, "~" => (double)~(int)d, _ => null };
                case BinaryExpression b:
                    {
                        object? l = ConstEval(b.Left, consts), r = ConstEval(b.Right, consts);
                        if (l is string ls && r is string rs && b.Operator == "+")
                        {
                            return ls + rs;
                        }

                        if (l is double x && r is double y)
                        {
                            return b.Operator switch
                            {
                                "+" => x + y,
                                "-" => x - y,
                                "*" => x * y,
                                "/" => x / y,
                                "%" => x % y,
                                "**" => Math.Pow(x, y),
                                "<<" => (double)((int)x << (int)y),
                                ">>" => (double)((int)x >> (int)y),
                                ">>>" => (double)((uint)(int)x >> (int)y),
                                "&" => (double)((int)x & (int)y),
                                "|" => (double)((int)x | (int)y),
                                "^" => (double)((int)x ^ (int)y),
                                _ => null,
                            };
                        }

                        return null;
                    }
            }

            return null;
        }

        private static string JsString(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\u2028': sb.Append("\\u2028"); break;
                    case '\u2029': sb.Append("\\u2029"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            return sb.Append('"').ToString();
        }

        // ---------- functions ----------

        private void PFunctionHead(bool isAsync, bool isGen, string? name, IReadOnlyList<Parameter> ps)
        {
            if (isAsync)
            {
                W("async ");
            }

            W("function");
            if (isGen)
            {
                W("*");
            }

            if (name is not null)
            {
                W(" " + name);
            }

            PParams(ps);
        }

        private void PParams(IReadOnlyList<Parameter> ps)
        {
            W("(");
            bool first = true;
            foreach (var p in ps)
            {
                if (p.Name is Identifier { Name: "this" })
                {
                    continue;
                }

                if (!first)
                {
                    W(", ");
                }

                first = false;
                if (p.IsRest)
                {
                    W("...");
                }

                PBinding(p.Name);
                if (p.Initializer is not null)
                {
                    W(" = ");
                    PExpr(p.Initializer);
                }
            }

            W(")");
        }

        private void PBinding(Expression b)
        {
            DeepSource.Check();
            switch (b)
            {
                case Identifier id:
                    W(Read(id));
                    break;
                case ObjectBindingPattern op:
                    W("{ ");
                    for (int i = 0; i < op.Elements.Count; i++)
                    {
                        if (i > 0)
                        {
                            W(", ");
                        }

                        var el = op.Elements[i];
                        if (el.IsRest)
                        {
                            W("...");
                        }

                        if (el.PropertyName is not null)
                        {
                            PPropName(el.PropertyName);
                            W(": ");
                        }

                        else if (el.Name is Identifier { NamespaceQualifier: not null } shorthand)
                        {
                            W(shorthand.Name + ": ");
                        }

                        PBinding(el.Name);
                        if (el.Initializer is not null)
                        {
                            W(" = ");
                            PExpr(el.Initializer);
                        }
                    }

                    W(" }");
                    break;
                case ArrayBindingPattern ap:
                    W("[");
                    for (int i = 0; i < ap.Elements.Count; i++)
                    {
                        if (i > 0)
                        {
                            W(", ");
                        }

                        var el = ap.Elements[i];
                        if (el is null)
                        {
                            continue;
                        }

                        if (el.IsRest)
                        {
                            W("...");
                        }

                        PBinding(el.Name);
                        if (el.Initializer is not null)
                        {
                            W(" = ");
                            PExpr(el.Initializer);
                        }
                    }

                    if (ap.Elements.Count > 0 && ap.Elements[^1] is null)
                    {
                        W(",");
                    }

                    W("]");
                    break;
                default:
                    PExpr(b);
                    break;
            }
        }

        private void PPropName(Node n)
        {
            switch (n)
            {
                case Identifier i:
                    W(i.Name);
                    break;
                case LiteralExpression l:
                    W(l.Raw);
                    break;
                case PrivateIdentifier p:
                    W("#" + p.Name);
                    break;
                case ComputedPropertyName c:
                    W("[");
                    PExpr(c.Expression);
                    W("]");
                    break;
            }
        }

        // ---------- classes ----------

        private void PClassDeclaration(ClassDeclaration cd)
        {
            bool isDefault = (cd.Modifiers & Modifiers.Default) != 0;
            bool decorated = HasAnyDecorators(cd);
            if (!decorated)
            {
                if (Exports(cd))
                {
                    W("export ");
                    if (isDefault)
                    {
                        W("default ");
                    }
                }

                PClassBody(cd, cd.Name?.Name);
                NL();
                return;
            }

            string name = cd.Name?.Name ?? ("__tsDefault" + _anon++);
            if (cd.IsExported && !isDefault)
            {
                W("export ");
            }

            W($"let {name} = ");
            PDecoratedClassExpr(cd, cd.Name?.Name, cd.Decorators);
            W(";");
            NL();
            if (cd.IsExported && isDefault)
            {
                W($"export default {name};");
                NL();
            }
        }

        private static bool HasAnyDecorators(IClassLike c) =>
            c.Decorators.Count > 0 || c.Members.Any(m => m is MemberNode { Decorators.Count: > 0 });

        private void PDecoratedClassExpr(IClassLike c, string? name, IReadOnlyList<Decorator> decs)
        {
            // Decorator expressions are evaluated inside the class scope (Stage-3), so they can name #private members:
            // the spec is built by a thunk registered from a trailing static block, and the shim reads it back.
            _usesDecorators = true;
            W("__tsDecorate(");
            PClassBody(c, name, () =>
            {
                W("static { __tsPending.set(this, () => ({ class: [");
                for (int i = 0; i < decs.Count; i++)
                {
                    if (i > 0)
                    {
                        W(", ");
                    }

                    PExpr(decs[i].Expression);
                }

                W("], members: [");
                PDecoratedMemberSpecs(c);
                W("] })); }");
                NL();
            });
            W(")");
        }

        private void PDecoratedMemberSpecs(IClassLike c)
        {
            bool first = true;
            foreach (var m in c.Members)
            {
                if (m is not MemberNode { Decorators.Count: > 0 } mn)
                {
                    continue;
                }

                (string kind, Node? nameNode) = m switch
                {
                    MethodDeclaration md => ("method", md.Name),
                    AccessorDeclaration ad => (ad.IsGetter ? "getter" : "setter", ad.Name),
                    PropertyDeclaration pd => (pd.IsAccessor ? "accessor" : "field", pd.Name),
                    _ => ("", null),
                };
                if (nameNode is null)
                {
                    continue;
                }

                if (!first)
                {
                    W(", ");
                }

                first = false;
                W($"[\"{kind}\", ");
                bool isPrivate = nameNode is PrivateIdentifier;
                switch (nameNode)
                {
                    case Identifier i: W(JsString(i.Name)); break;
                    case LiteralExpression l when l.Kind == LiteralKind.String: W(l.Raw); break;
                    case LiteralExpression l: W(JsString(l.Raw)); break;
                    case PrivateIdentifier p: W(JsString("#" + p.Name)); break;
                    case ComputedPropertyName cp: PExpr(cp.Expression); break;
                }

                W($", {(mn.IsStatic ? "true" : "false")}, {(isPrivate ? "true" : "false")}, [");
                for (int i = 0; i < mn.Decorators.Count; i++)
                {
                    if (i > 0)
                    {
                        W(", ");
                    }

                    PExpr(mn.Decorators[i].Expression);
                }

                W("]]");
            }
        }

        private void PClassBody(IClassLike c, string? name, Action? tail = null)
        {
            W("class");
            if (name is not null)
            {
                W(" " + name);
            }

            if (c.Extends is not null)
            {
                W(" extends ");
                PExpr(c.Extends.Expression);
            }

            W(" {");
            NL();
            _indent++;
            var fieldDecorated = new HashSet<string>();
            foreach (var m in c.Members)
            {
                if (m is PropertyDeclaration { Decorators.Count: > 0, IsStatic: false, Name: Identifier or LiteralExpression } pd)
                {
                    fieldDecorated.Add(pd.Name is Identifier i ? i.Name : ((LiteralExpression)pd.Name).Value);
                }
            }

            foreach (var m in c.Members)
            {
                PMember(m, c.Extends is not null, fieldDecorated);
            }

            tail?.Invoke();
            _indent--;
            W("}");
        }

        private void PMember(Node m, bool derived, HashSet<string> fieldDecorated)
        {
            switch (m)
            {
                case SemicolonClassElement or IndexSignature:
                    return;
                case StaticBlock sb:
                    W("static ");
                    PBlock(sb.Body);
                    NL();
                    return;
                case ConstructorDeclaration ctor:
                    {
                        if (ctor.Body is null)
                        {
                            return;
                        }

                        W("constructor");
                        PParams(ctor.Parameters);
                        W(" ");
                        var props = ctor.Parameters.Where(p => p.IsParameterProperty && p.Name is Identifier).ToList();
                        if (props.Count == 0)
                        {
                            PBlock(ctor.Body);
                        }
                        else
                        {
                            var assigns = props.Select(p => $"this.{((Identifier)p.Name).Name} = {((Identifier)p.Name).Name};").ToList();
                            PBlockWithInserted(ctor.Body, assigns, derived);
                        }

                        NL();
                        return;
                    }

                case MethodDeclaration md:
                    if (md.Body is null || (md.Modifiers & (Modifiers.Abstract | Modifiers.Declare)) != 0)
                    {
                        return;
                    }

                    if (md.IsStatic)
                    {
                        W("static ");
                    }

                    if (md.IsAsync)
                    {
                        W("async ");
                    }

                    if (md.IsGenerator)
                    {
                        W("*");
                    }

                    PPropName(md.Name);
                    PParams(md.Parameters);
                    W(" ");
                    PBlock(md.Body);
                    NL();
                    return;
                case AccessorDeclaration ad:
                    if (ad.Body is null || (ad.Modifiers & (Modifiers.Abstract | Modifiers.Declare)) != 0)
                    {
                        return;
                    }

                    if (ad.IsStatic)
                    {
                        W("static ");
                    }

                    W(ad.IsGetter ? "get " : "set ");
                    PPropName(ad.Name);
                    PParams(ad.Parameters);
                    W(" ");
                    PBlock(ad.Body);
                    NL();
                    return;
                case PropertyDeclaration pd:
                    PProperty(pd, fieldDecorated);
                    return;
            }
        }

        private void PProperty(PropertyDeclaration pd, HashSet<string> fieldDecorated)
        {
            if ((pd.Modifiers & (Modifiers.Declare | Modifiers.Abstract)) != 0)
            {
                return;
            }

            if (pd.IsAccessor)
            {
                // `accessor x = v` -> private slot + get/set (decorators are applied to the get/set pair by the shim)
                string slot = "#__tsAccessor_" + (pd.Name is Identifier i ? i.Name : pd.Name is PrivateIdentifier pi ? "p_" + pi.Name : "k" + _anon++);
                string st = pd.IsStatic ? "static " : "";
                W($"{st}{slot}");
                if (pd.Initializer is not null)
                {
                    W(" = ");
                    PExpr(pd.Initializer);
                }

                W(";");
                NL();
                W($"{st}get ");
                PPropName(pd.Name);
                W($"() {{ return this.{slot}; }}");
                NL();
                W($"{st}set ");
                PPropName(pd.Name);
                W($"(v) {{ this.{slot} = v; }}");
                NL();
                return;
            }

            if (pd.IsStatic)
            {
                W("static ");
            }

            PPropName(pd.Name);
            bool wrap = !pd.IsStatic && pd.Decorators.Count > 0 && pd.Name is Identifier or LiteralExpression;
            if (wrap)
            {
                string key = pd.Name is Identifier i ? i.Name : ((LiteralExpression)pd.Name).Value;
                W($" = __tsField(this, {JsString(key)}, ");
                if (pd.Initializer is not null)
                {
                    PExpr(pd.Initializer);
                }
                else
                {
                    W("undefined");
                }

                W(")");
            }
            else if (pd.Initializer is not null)
            {
                W(" = ");
                PExpr(pd.Initializer);
            }

            W(";");
            NL();
            _ = fieldDecorated;
        }

        private void PBlockWithInserted(Block body, List<string> assigns, bool derived)
        {
            int at = 0;
            if (derived)
            {
                for (int i = 0; i < body.Statements.Count; i++)
                {
                    if (body.Statements[i] is ExpressionStatement { Expression: CallExpression { Callee: SuperExpression } })
                    {
                        at = i + 1;
                        break;
                    }
                }
            }

            W("{");
            NL();
            _indent++;
            for (int i = 0; i <= body.Statements.Count; i++)
            {
                if (i == at)
                {
                    foreach (string a in assigns)
                    {
                        W(a);
                        NL();
                    }
                }

                if (i < body.Statements.Count)
                {
                    PStmt(body.Statements[i]);
                }
            }

            _indent--;
            W("}");
        }

        // ---------- expressions ----------

        private void PExpr(Expression e)
        {
            DeepSource.Check();
            switch (e)
            {
                case Identifier id:
                    if (_enumMembers is not null && _enumMembers.Contains(id.Name))
                    {
                        W($"{_enumName}[{JsString(id.Name)}]");
                    }
                    else
                    {
                        W(Read(id));
                    }

                    return;
                case PrivateIdentifier p:
                    W("#" + p.Name);
                    return;
                case LiteralExpression l:
                    W(l.Raw);
                    return;
                case TemplateExpression t:
                    PTemplate(t);
                    return;
                case TaggedTemplateExpression tt:
                    PExpr(tt.Tag);
                    PTemplate(tt.Template);
                    return;
                case ArrayLiteral a:
                    W("[");
                    for (int i = 0; i < a.Elements.Count; i++)
                    {
                        if (i > 0)
                        {
                            W(", ");
                        }

                        if (a.Elements[i] is { } el)
                        {
                            PExpr(el);
                        }
                    }

                    if (a.Elements.Count > 0 && a.Elements[^1] is null)
                    {
                        W(",");
                    }

                    W("]");
                    return;
                case ObjectLiteral o:
                    PObject(o);
                    return;
                case SpreadElement sp:
                    W("...");
                    PExpr(sp.Expression);
                    return;
                case FunctionExpression f:
                    PFunctionHead(f.IsAsync, f.IsGenerator, f.Name?.Name, f.Parameters);
                    W(" ");
                    PBlock(f.Body);
                    return;
                case ArrowFunction af:
                    if (af.IsAsync)
                    {
                        W("async ");
                    }

                    PParams(af.Parameters);
                    W(" => ");
                    if (af.Body is Block ab)
                    {
                        PBlock(ab);
                    }
                    else
                    {
                        var be = (Expression)af.Body;
                        bool wrap = StripTypes(be) is ObjectLiteral;
                        if (wrap)
                        {
                            W("(");
                        }

                        PExpr(be);
                        if (wrap)
                        {
                            W(")");
                        }
                    }

                    return;
                case ClassExpression ce:
                    if (HasAnyDecorators(ce))
                    {
                        PDecoratedClassExpr(ce, ce.Name?.Name, ce.Decorators);
                    }
                    else
                    {
                        PClassBody(ce, ce.Name?.Name);
                    }

                    return;
                case UnaryExpression u:
                    W(u.Operator);
                    if (u.Operator.Length > 1)
                    {
                        W(" ");
                    }
                    else if ((u.Operator is "+" or "-") && (u.Operand is UnaryExpression { Operator: "+" or "-" } || u.Operand is UpdateExpression { IsPrefix: true }))
                    {
                        W(" ");
                    }

                    PExpr(u.Operand);
                    return;
                case UpdateExpression ue:
                    if (ue.IsPrefix)
                    {
                        W(ue.Operator);
                        PExpr(ue.Operand);
                    }
                    else
                    {
                        PExpr(ue.Operand);
                        W(ue.Operator);
                    }

                    return;
                case BinaryExpression b:
                    PExpr(b.Left);
                    W($" {b.Operator} ");
                    PExpr(b.Right);
                    return;
                case AssignmentExpression asg:
                    PExpr(asg.Left);
                    W($" {asg.Operator} ");
                    PExpr(asg.Right);
                    return;
                case ConditionalExpression c:
                    PExpr(c.Test);
                    W(" ? ");
                    PExpr(c.Consequent);
                    W(" : ");
                    PExpr(c.Alternate);
                    return;
                case CallExpression call:
                    PExpr(call.Callee);
                    W(call.IsOptional ? "?.(" : "(");
                    PArgs(call.Arguments);
                    W(")");
                    return;
                case NewExpression n:
                    W("new ");
                    PExpr(n.Callee);
                    W("(");
                    PArgs(n.Arguments);
                    W(")");
                    return;
                case MemberExpression m:
                    PExpr(m.Object);
                    W(m.IsOptional ? "?." : ".");
                    PExpr(m.Property);
                    return;
                case ElementAccessExpression ea:
                    PExpr(ea.Object);
                    W(ea.IsOptional ? "?.[" : "[");
                    PExpr(ea.Index);
                    W("]");
                    return;
                case SequenceExpression s:
                    for (int i = 0; i < s.Expressions.Count; i++)
                    {
                        if (i > 0)
                        {
                            W(", ");
                        }

                        PExpr(s.Expressions[i]);
                    }

                    return;
                case YieldExpression y:
                    W(y.IsDelegate ? "yield* " : "yield");
                    if (y.Argument is not null)
                    {
                        if (!y.IsDelegate)
                        {
                            W(" ");
                        }

                        PExpr(y.Argument);
                    }

                    return;
                case AwaitExpression aw:
                    W("await ");
                    PExpr(aw.Argument);
                    return;
                case ThisExpression:
                    W("this");
                    return;
                case SuperExpression:
                    W("super");
                    return;
                case MetaProperty mp:
                    W($"{mp.Meta}.{mp.Property}");
                    return;
                case ImportCall ic:
                    W("import(");
                    PExpr(ic.Argument);
                    if (ic.Options is not null)
                    {
                        W(", ");
                        PExpr(ic.Options);
                    }

                    W(")");
                    return;
                case ParenthesizedExpression pe:
                    W("(");
                    PExpr(pe.Expression);
                    W(")");
                    return;
                case AsExpression a2:
                    PExpr(a2.Expression);
                    return;
                case SatisfiesExpression s2:
                    PExpr(s2.Expression);
                    return;
                case NonNullExpression nn:
                    PExpr(nn.Expression);
                    return;
                case TypeAssertionExpression ta:
                    PExpr(ta.Expression);
                    return;
                case InstantiationExpression ie:
                    PExpr(ie.Expression);
                    return;
                case ComputedPropertyName cp:
                    W("[");
                    PExpr(cp.Expression);
                    W("]");
                    return;
                case ObjectBindingPattern or ArrayBindingPattern:
                    PBinding(e);
                    return;
            }

            throw new InvalidOperationException($"Printer: unhandled expression {e.GetType().Name} at {e.Span}");
        }

        private void PArgs(IReadOnlyList<Expression> args)
        {
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0)
                {
                    W(", ");
                }

                PExpr(args[i]);
            }
        }

        private void PTemplate(TemplateExpression t)
        {
            W("`");
            for (int i = 0; i < t.Quasis.Count; i++)
            {
                W(t.Quasis[i].Raw);
                if (i < t.Expressions.Count)
                {
                    W("${");
                    PExpr(t.Expressions[i]);
                    W("}");
                }
            }

            W("`");
        }

        private void PObject(ObjectLiteral o)
        {
            if (o.Properties.Count == 0)
            {
                W("{}");
                return;
            }

            W("{ ");
            for (int i = 0; i < o.Properties.Count; i++)
            {
                if (i > 0)
                {
                    W(", ");
                }

                switch (o.Properties[i])
                {
                    case PropertyAssignment pa:
                        PPropName(pa.Name);
                        W(": ");
                        PExpr(pa.Value);
                        break;
                    case ShorthandProperty sh:
                        if (_enumMembers is not null && _enumMembers.Contains(sh.Name.Name))
                        {
                            W($"{sh.Name.Name}: {_enumName}[{JsString(sh.Name.Name)}]");
                        }
                        else
                        {
                            W(sh.Name.NamespaceQualifier is null ? sh.Name.Name : $"{sh.Name.Name}: {Read(sh.Name)}");
                        }

                        if (sh.Initializer is not null)
                        {
                            W(" = ");
                            PExpr(sh.Initializer);
                        }

                        break;
                    case SpreadElement sp:
                        W("...");
                        PExpr(sp.Expression);
                        break;
                    case MethodDeclaration md:
                        if (md.IsAsync)
                        {
                            W("async ");
                        }

                        if (md.IsGenerator)
                        {
                            W("*");
                        }

                        PPropName(md.Name);
                        PParams(md.Parameters);
                        W(" ");
                        PBlock(md.Body!);
                        break;
                    case AccessorDeclaration ad:
                        W(ad.IsGetter ? "get " : "set ");
                        PPropName(ad.Name);
                        PParams(ad.Parameters);
                        W(" ");
                        PBlock(ad.Body!);
                        break;
                }
            }

            W(" }");
        }
    }
}
