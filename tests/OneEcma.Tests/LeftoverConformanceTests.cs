namespace RecursiveAI.OneEcma.Tests;

/// <summary>Cases the conformance suite's staging directory found, and one message that named no class.</summary>
public sealed class LeftoverConformanceTests
{
    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class A { [Object.preventExtensions({}).p = 1]() {} }")]
    [InlineData("var A = class { static [Object.preventExtensions([])[0] = 1] = 2; };")]
    [InlineData("class A extends (Object.preventExtensions({}).p = Object) {}")]
    [InlineData("class A extends (eval('undeclared = 1'), Object) {}")]
    public void ClassHeritageAndKeysAreStrictInsideASloppyFunction(string source) =>
        Assert.Throws<JsException>(() => Run("(function () { " + source + " })()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void CodeRunByEvalIsNoCaller() => Assert.Equal(
        "nest,nest2,nest",
        Run("function who() { return arguments.callee.caller; } function nest() { return eval('who()'); } function nest2() { return nest(); }"
            + "var a = nest2().name; who = function who() { return arguments.callee.caller.caller; }; var b = nest2().name;"
            + "who = function () { return eval('eval(\"arguments.callee.caller\")'); }; [a, b, nest2().name].join()"));

    [Fact]
    public void TheLegacyRegExpPropertiesStartEmpty() => Assert.Equal(
        "|||",
        Run("[RegExp.$1, RegExp.lastMatch, RegExp.input, RegExp.leftContext].join('|')"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class A { [Object.preventExtensions({}).p = 1]() {} }")]
    [InlineData("var A = class { static [Object.preventExtensions([])[0] = 1] = 2; };")]
    [InlineData("class A extends (Object.preventExtensions({}).p = Object) {}")]
    [InlineData("class A extends (eval('undeclared = 1'), Object) {}")]
    public void ClassHeritageAndKeysAreStrictInsideASloppyFunction(string source) =>
        Assert.Throws<JsException>(() => Run("(function () { " + source + " })()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void CodeRunByEvalIsNoCaller() => Assert.Equal(
        "nest,nest2,nest",
        Run("function who() { return arguments.callee.caller; } function nest() { return eval('who()'); } function nest2() { return nest(); }"
            + "var a = nest2().name; who = function who() { return arguments.callee.caller.caller; }; var b = nest2().name;"
            + "who = function () { return eval('eval(\"arguments.callee.caller\")'); }; [a, b, nest2().name].join()"));

    [Fact]
    public void TheLegacyRegExpPropertiesStartEmpty() => Assert.Equal(
        "|||||||",
        Run("[RegExp.$1, RegExp.$9, RegExp.lastMatch, RegExp.lastParen, RegExp.input, RegExp.leftContext, RegExp.rightContext, RegExp['$_']].join('|')"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void CodeRunByEvalIsNoCaller() => Assert.Equal(
        "nest,nest2,nest",
        Run("function who() { return arguments.callee.caller; } function nest() { return eval('who()'); } function nest2() { return nest(); }"
            + "var a = nest2().name; who = function who() { return arguments.callee.caller.caller; }; var b = nest2().name;"
            + "who = function () { return eval('eval(\"arguments.callee.caller\")'); }; [a, b, nest2().name].join()"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void CodeRunByEvalIsNoCaller() => Assert.Equal(
        "nest,nest2,nest",
        Run("function who() { return arguments.callee.caller; } function nest() { return eval('who()'); } function nest2() { return nest(); }"
            + "var a = nest2().name; who = function who() { return arguments.callee.caller.caller; }; var b = nest2().name;"
            + "who = function () { return eval('eval(\"arguments.callee.caller\")'); }; [a, b, nest2().name].join()"));

    [Fact]
    public void TheLegacyRegExpPropertiesStartEmpty() => Assert.Equal(
        "|||||||",
        Run("[RegExp.$1, RegExp.$9, RegExp.lastMatch, RegExp.lastParen, RegExp.input, RegExp.leftContext, RegExp.rightContext, RegExp['$_']].join('|')"));

    [Fact]
    public void AParenthesizedEvalIsADirectEval() => Assert.Equal(
        "local local global",
        Run("var t = 'global'; function f() { var t = 'local'; return [(eval)('t'), ((eval))('t'), (0, eval)('t')].join(' '); } f()"));

    [Theory]
    [InlineData("[{a = 0}.x] = [];")]
    [InlineData("[...{a = 0}.x] = [];")]
    [InlineData("({a: {b = 0}.x} = {});")]
    [InlineData("({...{b = 0}.x} = {});")]
    [InlineData("[{__proto__: 1, __proto__: 2}.x] = [];")]
    [InlineData("var f; [f() = 1] = [];")]
    [InlineData("var f; ({a: f() = 1} = {});")]
    [InlineData("var f; for ([f() = 1] of []) ;")]
    public void WhatOnlyAPatternOrNoPatternAllowsIsASyntaxError(string source) => Assert.Throws<JsException>(() => Run(source));

    [Fact]
    public void SubscriptedLiteralsAreStillTargets() => Assert.Equal(
        "1 2",
        Run("var o = {}; [{a: o}.a.x] = [1]; ({b: [o][0].y} = {b: 2}); o.x + ' ' + o.y"));

    [Fact]
    public void DeletingAChainThatStoppedEarlyIsTrue() => Assert.Equal(
        "true,true,true,true,true",
        Run("var n = null, o = {}; [delete n?.a, delete n?.['a'], delete n?.(), delete o.z?.(), delete (o.a?.b.c)].join()"));

    [Fact]
    public void AComputedFieldNamesItsAnonymousFunction() => Assert.Equal(
        "a,1,[s],B,own,m",
        Run("const s = Symbol('s'); class K { ['a'] = () => {}; [1] = function () {}; [s] = async () => {}; ['b'] = function B() {}; ['c'] = class { static name = 'own'; }; static ['m'] = class {}; }"
            + "const k = new K(); [k.a.name, k[1].name, k[s].name, k.b.name, k.c.name, K.m.name].join()"));

    [Fact]
    public void ADynamicFunctionDoesNotBindItsName() => Assert.Equal(
        "undefined,undefined,anonymous",
        Run("[new Function('return typeof anonymous')(), new Function('return () => eval(\"typeof anonymous\")')()(), Function('').name].join()"));

    [Theory]
    [InlineData("class X extends Object { constructor() { Object.setPrototypeOf(X, Math.sin); super(); } } new X", "sin of X")]
    [InlineData("class A extends null { constructor() { super(); } } new A", "null of A")]
    [InlineData("class D extends Object {} Object.setPrototypeOf(D, parseInt); new D", "parseInt of D")]
    [InlineData("class W extends Object { constructor() { Object.setPrototypeOf(W, () => {}); (() => super())(); } } new W", "null of anonymous class")]
    [InlineData("class V extends Object { constructor() { Object.setPrototypeOf(V, {}); eval('super()'); } } new V", "#<Object> of anonymous class")]
    public void TheSuperConstructorMessageNamesBothAsNodeDoes(string source, string names) =>
        Assert.Contains("Super constructor " + names + " is not a constructor", Assert.Throws<JsException>(() => Run(source)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("super(swap())")]
    [InlineData("super(...[swap()])")]
    public void TheSuperConstructorIsTakenBeforeTheArguments(string call) => Assert.Equal(
        "base 7",
        Run("function Base(x) { this.v = 'base ' + x; } class D extends Base { constructor() { const swap = () => { Object.setPrototypeOf(D, Math.sin); return 7; }; " + call + "; } } new D().v"));

    [Fact]
    public void CodeRunByEvalIsNoCaller() => Assert.Equal(
        "nest,nest2,nest",
        Run("function who() { return arguments.callee.caller; } function nest() { return eval('who()'); } function nest2() { return nest(); }"
            + "var a = nest2().name; who = function who() { return arguments.callee.caller.caller; }; var b = nest2().name;"
            + "who = function () { return eval('eval(\"arguments.callee.caller\")'); }; [a, b, nest2().name].join()"));

    [Fact]
    public void TheLegacyRegExpPropertiesStartEmpty() => Assert.Equal(
        "|||||||",
        Run("[RegExp.$1, RegExp.$9, RegExp.lastMatch, RegExp.lastParen, RegExp.input, RegExp.leftContext, RegExp.rightContext, RegExp['$_']].join('|')"));

    [Theory]
    [InlineData("class A { [Object.preventExtensions({}).p = 1]() {} }")]
    [InlineData("var A = class { static [Object.preventExtensions([])[0] = 1] = 2; };")]
    [InlineData("class A extends (Object.preventExtensions({}).p = Object) {}")]
    [InlineData("class A extends (eval('undeclared = 1'), Object) {}")]
    public void ClassHeritageAndKeysAreStrictInsideASloppyFunction(string source) =>
        Assert.Throws<JsException>(() => Run("(function () { " + source + " })()"));

    private static string Run(string source)
    {
        var engine = new ScriptEngine();
        return engine.ToDisplayString(engine.Evaluate(source, "t.js", TestContext.Current.CancellationToken));
    }
}
