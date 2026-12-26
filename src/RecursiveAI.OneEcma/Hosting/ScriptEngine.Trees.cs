using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Runs a classic script the host built as a syntax tree (see <see cref="SyntaxFactory"/>), then drains the job queue, exactly as
    /// <see cref="Evaluate(string, string, CancellationToken)"/> does for text. The engine does not trust the tree: it runs its own scope analysis and every early
    /// error over it first, and a tree that is not what a parser could produce fails with a <c>SyntaxError</c> report at the offending node.
    /// </summary>
    /// <param name="program">A script tree (<see cref="Program.IsModule"/> false).</param>
    /// <param name="source">The original text the tree's spans are offsets into, and its name. Reports, <c>err.stack</c> and every location use it, so a script written in another language shows its own file, line and column.</param>
    /// <param name="cancellationToken">Cancels the run; the call then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>The completion value of the script.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The tree is invalid or the script threw; <see cref="JsException.Report"/> explains it.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue Evaluate(Program program, SourceText source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(source);
        return EvaluateTree(new BuiltUnit(program, source), cancellationToken);
    }

    internal JsValue EvaluateTree(BuiltUnit unit, CancellationToken cancellationToken)
    {
        // The tree itself cannot go into the log's bytes; the log keeps a list of trees and the bytes say which one (a replay in this process runs the same tree).
        long number = !_recorder.Replaying && _active == 0 ? _recorder.Log.AddTree(unit) : -1;
        return Entry(LogTag.TreeEval, null, null, () => EvaluateTreeIn(_realm, unit, cancellationToken), number);
    }

    internal JsValue EvaluateTreeIn(Realm realm, BuiltUnit unit, CancellationToken cancellationToken)
    {
        return Guard(() =>
        {
            ParseResult pr = TreeBinder.Bind(unit.Tree, unit.Source, ParseGoal.Script, cancellationToken);
            if (pr.HasErrors)
            {
                throw SyntaxFailure(pr.Diagnostics[0]);
            }

            _agent.Sources[pr.Source.Name] = pr.Source;
            FunctionCode code = Compiler.CompileScript(pr.Program, pr.Source);
            var frame = new Frame(code, realm) { Env = null, This = JsValue.FromObject(realm.GlobalThis) };
            JsValue v = Vm.RunEntry(_agent, frame);
            DrainJobs();
            return v;
        }, cancellationToken, realm);
    }

    /// <summary>
    /// Runs statements the host built as a syntax tree as the body of an anonymous async function, as <see cref="EvaluateAsyncBody(string, string, CancellationToken)"/>
    /// does for text: <c>await</c> and <c>return</c> work at the top level, declarations are local to the call, and the returned promise settles with the <c>return</c> value.
    /// The tree is validated as in <see cref="Evaluate(Program, SourceText, CancellationToken)"/>.
    /// </summary>
    /// <param name="body">A tree whose statements are the body (<see cref="Program.IsModule"/> false).</param>
    /// <param name="source">The original text the tree's spans are offsets into, and its name.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The promise for the body's completion.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The tree is invalid, or the body threw or rejected without being handled.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue EvaluateAsyncBody(Program body, SourceText source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(source);
        return EvaluateTreeAsyncBody(new BuiltUnit(body, source), cancellationToken);
    }

    internal JsValue EvaluateTreeAsyncBody(BuiltUnit unit, CancellationToken cancellationToken)
    {
        long number = !_recorder.Replaying && _active == 0 ? _recorder.Log.AddTree(unit) : -1;
        return Entry(LogTag.TreeAsyncBody, null, null, () => Guard(() =>
        {
            ParseResult pr = TreeBinder.Bind(unit.Tree, unit.Source, ParseGoal.AsyncFunctionBody, cancellationToken);
            if (pr.HasErrors)
            {
                throw SyntaxFailure(pr.Diagnostics[0]);
            }

            _agent.Sources[pr.Source.Name] = pr.Source;
            FunctionCode code = Compiler.CompileAsyncBody(pr);
            var frame = new Frame(code, _realm) { Env = null, This = JsValue.FromObject(_realm.GlobalThis) };
            JsValue fn = Vm.RunEntry(_agent, frame);
            if (fn.Ref is ScriptFunction sf)
            {
                sf.Code.IsBody = true;
            }

            JsValue promise = Ops.Call(fn, JsValue.FromObject(_realm.GlobalThis), []);
            DrainJobs();
            return promise;
        }, cancellationToken), number);
    }

    /// <summary>
    /// Validates a syntax tree the host built, as <see cref="Check(string, ParseOptions?, CancellationToken)"/> does for text, and returns every problem without running it:
    /// the early errors a parser would report for the same program, and the ways a tree can be one no parser could produce (a node used twice, a child of the wrong
    /// kind, a span outside the text, an invalid name). Each diagnostic points at the node's span in <paramref name="source"/>.
    /// </summary>
    /// <param name="program">The tree.</param>
    /// <param name="source">The original text the tree's spans are offsets into, and its name.</param>
    /// <param name="goal">What the tree is: <see cref="ParseGoal.Script"/> (the default), <see cref="ParseGoal.Module"/> (the tree's <see cref="Program.IsModule"/> must be true) or <see cref="ParseGoal.AsyncFunctionBody"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Every error found; an empty list when the tree is valid.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="goal"/> is <see cref="ParseGoal.Eval"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static IReadOnlyList<Diagnostic> Check(Program program, SourceText source, ParseGoal goal = ParseGoal.Script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            return TreeBinder.Bind(program, source, goal, cancellationToken).Diagnostics;
        }
        catch (Exception e) when (Faults.IsSourceFault(e))
        {
            throw Faults.Wrap(e);
        }
    }

    /// <summary>
    /// Runs an async script cell, the unit of a REPL or notebook, given as text: top-level <c>await</c> works, and the top-level <c>let</c>, <c>const</c>,
    /// <c>class</c>, <c>function</c> and <c>var</c> declarations are instantiated in the realm's global environment (ECMA-262 16.1.7 GlobalDeclarationInstantiation),
    /// so a later cell, or a script run with <see cref="Evaluate(string, string, CancellationToken)"/>, sees them exactly as successive scripts do, and redeclaring a
    /// <c>let</c> or <c>const</c> is the same <c>SyntaxError</c>. The statements then run as the body of an async function: the call returns a promise for the
    /// cell's completion value (the value of its last expression statement, or of an explicit <c>return</c>) after draining the job queue, and the promise is still
    /// pending while the cell waits on something the host has not finished; the host settles it by calling <see cref="RunJobs"/> as its work completes and reads
    /// the outcome with the promise APIs (<see cref="Await(JsValue, CancellationToken)"/>).
    /// </summary>
    /// <remarks>
    /// The declarations are instantiated before the body starts, so a redeclaration error is thrown by this call, not delivered as a rejection. An error the body
    /// throws rejects the promise; with <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/> (the default) a rejection nobody handled by the time the queue is empty
    /// is thrown as a <see cref="JsException"/> with its full report instead. <c>this</c> is the global object and the code is sloppy unless it starts with <c>"use strict"</c>.
    /// </remarks>
    /// <param name="source">The cell text.</param>
    /// <param name="fileName">The name reports and <c>err.stack</c> use.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The promise for the cell's completion value.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The cell has a syntax error or redeclares a global lexical name, or threw or rejected without being handled.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue EvaluateCell(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        return Entry(LogTag.Cell, source, fileName, () => RunCell(() => JsParser.Parse(source, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = fileName, LazyBodies = true, NoteKeptBodies = true, LazySourceMinLength = _agent.TreeThreshold(source.Length) }, cancellationToken), cancellationToken));
    }

    /// <summary>
    /// Runs an async script cell the host built as a syntax tree: the statements of <paramref name="cell"/> run as in <see cref="EvaluateCell(string, string, CancellationToken)"/>,
    /// with top-level <c>await</c> and global declarations, and the tree is validated as in <see cref="Evaluate(Program, SourceText, CancellationToken)"/>.
    /// </summary>
    /// <param name="cell">A tree whose statements are the cell (<see cref="Program.IsModule"/> false).</param>
    /// <param name="source">The original text the tree's spans are offsets into, and its name.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The promise for the cell's completion value.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The tree is invalid or redeclares a global lexical name, or the cell threw or rejected without being handled.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue EvaluateCell(Program cell, SourceText source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(source);
        return EvaluateTreeCell(new BuiltUnit(cell, source), cancellationToken);
    }

    internal JsValue EvaluateTreeCell(BuiltUnit unit, CancellationToken cancellationToken)
    {
        long number = !_recorder.Replaying && _active == 0 ? _recorder.Log.AddTree(unit) : -1;
        return Entry(LogTag.TreeCell, null, null, () => RunCell(() => TreeBinder.Bind(unit.Tree, unit.Source, ParseGoal.AsyncFunctionBody, cancellationToken), cancellationToken), number);
    }

    private JsValue RunCell(Func<ParseResult> parse, CancellationToken cancellationToken) => Guard(() =>
    {
        ParseResult pr = parse();
        if (pr.HasErrors)
        {
            throw SyntaxFailure(pr.Diagnostics[0]);
        }

        _agent.Sources[pr.Source.Name] = pr.Source;
        FunctionCode code = Compiler.CompileCell(pr);
        var frame = new Frame(code, _realm) { Env = null, This = JsValue.FromObject(_realm.GlobalThis) };
        JsValue fn = Vm.RunEntry(_agent, frame);
        if (fn.Ref is ScriptFunction sf)
        {
            sf.Code.IsBody = true;
        }

        JsValue promise = Ops.Call(fn, JsValue.FromObject(_realm.GlobalThis), []);
        DrainJobs();
        return promise;
    }, cancellationToken);
}
