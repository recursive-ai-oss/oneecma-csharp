// Writes and loops in the shapes the interpreter has one-step forms for: setters, frozen and inherited targets, proxies,
// and loop steps whose counter or bound is not a number.
function targets() {
  return [{}, { x: 1 }, [], [1], Object.freeze({ x: 1 }), Object.seal({}), Object.preventExtensions({}),
    Object.create({ set x(v) { print("inherited set " + String(v)); } }), Object.create(Object.freeze({ x: 1 })),
    { set x(v) { print("set " + String(v)); }, get x() { return 1; } }, { get x() { return 2; } }, { set x(v) { throw new Error("from setter"); } },
    new Proxy({}, { set(t, k, v, r) { print("trap set " + String(k)); return Reflect.set(t, k, v, r); }, defineProperty(t, k, d) { print("trap define " + String(k)); return Reflect.defineProperty(t, k, d); } }),
    new Proxy({}, { set() { return false; } }), 1, "text", true, null, undefined, 2n, function () { }, new Uint8Array(1)];
}

function run(name, f) {
  for (let i = 0; i < targets().length; i++) {
    const t = targets()[i];
    try {
      const r = f(t, 7);
      print(name + " " + i + " " + String(r) + " " + (t === null || t === undefined ? t : String(Object.getOwnPropertyNames(Object(t)))));
    } catch (e) {
      print(name + " " + i + " threw " + e.stack);
    }
  }
}

run("local set", function (o, v) { o.x = v; return o.x; });
run("local set constant", function (o) { o.x = 5; return o.x; });
run("strict local set", function (o, v) { "use strict"; o.x = v; return o.x; });
run("strict set constant", function (o) { "use strict"; o.x = null; return o.x; });
run("set result used", function (o, v) { var y = o.x = v; return y; });
run("set from call", function (o, v) { o.x = String(v); return o.x; });
run("this set", function (o, v) { return (function (w) { this.x = w; return this.x; }).call(o, v); });
run("strict this set", function (o, v) { return (function (w) { "use strict"; this.x = w; return this.x; }).call(o, v); });
run("define", function (o, v) { return Object.keys({ a: o, b: v, c: 1, d: "s", e: null, f: undefined, g: true, __proto__: null }).join(); });
run("class field", function (o, v) { class A { x = v; y = 1; z; } return Object.keys(new A()).join(); });

function bounds() {
  return [0, 3, 2.5, -1, NaN, "3", "a", null, undefined, true, 3n, [1, 2, 3], "abcd", { length: 2 },
    { valueOf() { print("valueOf"); return 2; } }, { get length() { print("get length"); return 2; } }, new Uint8Array(2),
    { get length() { throw new Error("from length"); } }, Symbol("s")];
}

function loop(name, f) {
  for (const n of names()) {
    try {
      print(name + " " + String(n.label) + " " + String(f(n.value)));
    } catch (e) {
      print(name + " " + n.label + " threw " + e.stack);
    }
  }
}

function names() {
  return bounds().map(function (v, i) { return { label: i, value: v }; });
}

loop("below bound", function (n) { var c = 0; for (var i = 0; i < n; i++) c++; return c; });
loop("below length", function (a) { var c = ""; for (var i = 0; i < a.length; i++) c += a[i]; return c; });
loop("let below length", function (a) { var c = 0; for (let i = 0; i < a.length; i++) c += 1; return c; });
loop("captured counter", function (n) { var fs = []; for (let i = 0; i < n; i++) fs.push(function () { return i; }); return fs.map(function (f) { return f(); }).join(); });
loop("counter starts there", function (s) { var c = 0; for (var i = s; i < 4 && c < 6; i++) c++; return c + " " + String(i); });
loop("step by two", function (s) { var c = 0; for (var i = s; i <= 5 && c < 9; i += 2) c++; return c + " " + String(i); });
loop("step by three", function (s) { var c = 0; var i = s; while (c < 5) { i = i + 3; c++; } return String(i); });
loop("down", function (s) { var c = 0; for (var i = s; i > 0 && c < 6; i--) c++; return c; });
loop("strict loop", function (s) { var c = 0; for (var i = s; i !== 5 && c < 7; i++) c++; return c + " " + String(i); });
loop("sum", function (a) { var t = a; for (var i = 0; i < 4; i++) { t += i; } return String(t); });
