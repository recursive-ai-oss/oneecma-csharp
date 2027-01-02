namespace RecursiveAI.OneEcma;

/// <summary>Which operation is about to compile a string (see <see cref="CompileStringsRequest"/>).</summary>
public enum CompileStringsKind
{
    /// <summary>An indirect <c>eval</c> (global scope).</summary>
    IndirectEval,

    /// <summary>A direct <c>eval</c> (the caller's scope).</summary>
    DirectEval,

    /// <summary><c>new Function(…)</c> or <c>Function(…)</c>.</summary>
    Function,

    /// <summary>The <c>GeneratorFunction</c> constructor.</summary>
    GeneratorFunction,

    /// <summary>The <c>AsyncFunction</c> constructor.</summary>
    AsyncFunction,

    /// <summary>The <c>AsyncGeneratorFunction</c> constructor.</summary>
    AsyncGeneratorFunction,
}

/// <summary>What <see cref="IJsHost.EnsureCanCompileStrings"/> is asked about: the arguments of HostEnsureCanCompileStrings (ECMA-262 19.2.1.2).</summary>
public sealed class CompileStringsRequest
{
    private readonly Realm _realm;

    internal CompileStringsRequest(Realm realm, CompileStringsKind kind, IReadOnlyList<string> parameters, string body, string code, IReadOnlyList<JsValue> arguments, string callerName)
    {
        _realm = realm;
        Kind = kind;
        Parameters = parameters;
        Body = body;
        Code = code;
        Arguments = arguments;
        CallerName = callerName;
    }

    /// <summary>
    /// The realm whose function is asked to compile (the <c>calleeRealm</c> of HostEnsureCanCompileStrings): the one of the <c>eval</c> or
    /// <c>Function</c> that was called, which need not be the caller's. Read it on the engine's thread.
    /// </summary>
    public JsRealm Realm => _realm.Agent.Engine.HostRealmFor(_realm);

    /// <summary>The operation.</summary>
    public CompileStringsKind Kind { get; }

    /// <summary>The parameter strings of a dynamic function (<c>new Function("a", "b", body)</c> gives <c>a</c>, <c>b</c>); empty for <c>eval</c>.</summary>
    public IReadOnlyList<string> Parameters { get; }

    /// <summary>The body string of a dynamic function; for <c>eval</c>, the code.</summary>
    public string Body { get; }

    /// <summary>The whole text that will be compiled: the <c>eval</c> code, or the function source the constructor builds.</summary>
    public string Code { get; }

    /// <summary>The arguments as the script passed them (parameterArgs and bodyArg): objects such as trusted-type wrappers are seen here as themselves. For <c>eval</c> it holds the one argument, a string or a code-like object.</summary>
    public IReadOnlyList<JsValue> Arguments { get; }

    /// <summary>The script function that made the call, as it appears in a stack (<c>eval</c>, <c>Function</c>, …); for reports.</summary>
    public string CallerName { get; }
}
