// Reads, calls and moves in the shapes the interpreter has one-step forms for, each over every kind of operand: a form
// that does not fall back where it must shows up as a different value, error, stack or order of effects.
function value(name) {
  switch (name) {
    case "int": return 3;
    case "zero": return 0;
    case "minuszero": return -0;
    case "fraction": return 1.5;
    case "nan": return NaN;
    case "big": return 4294967301;
    case "empty": return "";
    case "text": return "ab";
    case "true": return true;
    case "null": return null;
    case "undefined": return undefined;
    case "bigint": return 7n;
    case "symbol": return Symbol("s");
    case "object": return { x: 1, flags: 7, length: 3, m() { return this.x; } };
    case "missing": return {};
    case "array": return [5, 6];
    case "sparse": return [, 2];
    case "getter": return { get x() { print("get x"); return 5; }, get flags() { print("get flags"); return 5; }, get length() { print("get length"); return 1; } };
    case "thrower": return { get x() { throw new Error("from x"); }, get flags() { throw new Error("from flags"); }, get length() { throw new Error("from length"); } };
    case "converts": return { valueOf() { print("valueOf"); return 2; } };
    case "refuses": return { valueOf() { throw new Error("from valueOf"); } };
    case "proxy": return new Proxy({ x: 2, flags: 6 }, { get(t, k, r) { print("trap " + String(k)); return Reflect.get(t, k, r); } });
    case "inherited": return Object.create({ x: 9, flags: 1 });
    case "bare": return Object.assign(Object.create(null), { x: 4 });
    case "string": return new String("abc");
    case "function": return function two(a, b) { return this; };
    case "typed": return new Uint8Array([1, 2, 3]);
  }
}
const names = ["int", "zero", "minuszero", "fraction", "nan", "big", "empty", "text", "true", "null", "undefined", "bigint",
  "symbol", "object", "missing", "array", "sparse", "getter", "thrower", "converts", "refuses", "proxy", "inherited", "bare",
  "string", "function", "typed"];

function show(v) {
  return typeof v === "symbol" || typeof v === "function" ? typeof v : typeof v + " " + (Object.is(v, -0) ? "-0" : v && typeof v === "object" ? Object.keys(v).join() : v);
}

function run(name, f) {
  for (const n of names) {
    // Twice, so that the second pass meets filled caches.
    for (let pass = 0; pass < 2; pass++) {
      try {
        print(name + " " + n + " " + show(f(value(n))));
      } catch (e) {
        print(name + " " + n + " threw " + (e && e.stack !== undefined ? e.stack : String(e)));
      }
    }
  }
}

run("local.prop", function (o) { return o.x; });
run("local.prop to local", function (o) { var y = 0; y = o.x; return y; });
run("local.length", function (o) { return o.length; });
run("local.length to local", function (o) { var y; y = o.length; return y; });
run("local.method", function (o) { return o.m(); });
run("local.prop jump", function (o) { if (o.x) { return "yes"; } return "no"; });
run("local[local]", function (o) { var i = 0; return o[i]; });
run("local[const]", function (o) { return o[1]; });
run("local[text]", function (o) { return o["x"]; });
run("two locals", function (o) { var a = o, b = 2; return [a, b].length; });
run("move", function (o) { var a = 1; a = o; return a; });
run("move constants", function (o) { var a, b, c; a = true; b = null; c = undefined; return [o, a, b, c].join === undefined; });
run("call", function (f) { return f(1); });
run("call value", function (f) { var a = 2; return f(a); });
run("dup prop", function (o) { o.x += 1; return o.x; });
run("this.prop", function (o) { return function () { "use strict"; return this.x; }.call(o); });
run("this.prop to local", function (o) { return function () { "use strict"; var y = this.x; return y; }.call(o); });
run("captured.prop", function (o) { return (function () { return o.x; })(); });
run("captured two", function (o) { var p = 1; return (function () { return [o, p].length; })(); });
run("captured call", function (f) { return (function () { return f(); })(); });
run("captured call value", function (f) { var a = 1; return (function () { return f(a); })(); });
run("checked slot", function (o) { let p = o; return (function () { return p.x; })(); });
run("checked slot call", function (f) { const g = f; return (function () { return g(1); })(); });
run("unready slot", function (o) { var r = function () { return late.x; }; if (o === 3) { return r(); } let late = o; return r(); });
run("unready slot call", function (o) { var r = function () { return late(o); }; if (o === 3) { return r(); } let late = String; return r(); });
run("unready two", function (o) { var r = function () { return [o, late].length; }; if (o === 3) { return r(); } let late = 1; return r(); });
run("unready slot increment", function (o) { var r = function () { late++; return late; }; if (o === 3) { return r(); } let late = o; return r(); });
run("const slot increment", function (o) { const k = o; return (function () { k++; return k; })(); });
run("slot increment", function (o) { let k = o; return (function () { k++; return k; })(); });
run("void", function (o) { return [o === void 0, void 0]; });
run("not and negated constants", function (o) { return [o, !0, !1, -1, -0]; });
run("parameters", function (o) {
  function f(a, b, c) { var x = a, y = b, z = c; return [x, y, z, arguments.length]; }
  function g(a, b) { return function () { return [a, b]; }; }
  return String(f(1, 2).length + g(3)().length);
});
