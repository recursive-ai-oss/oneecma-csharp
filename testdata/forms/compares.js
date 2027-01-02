// Comparisons and the jumps after them, in the shapes the interpreter has one-step forms for, over pairs of operands of
// every kind.
function values() {
  return [3, 4, 0, -0, 1.5, NaN, 4294967301, -2, "", "3", "number", "object", "undefined", true, false, null, undefined, 3n, Symbol.for("s"),
    {}, [], [3], { x: 3, flags: 7 }, { x: null }, { x: "3", flags: "5" }, { flags: 3n },
    { valueOf() { print("valueOf"); return 3; } }, { valueOf() { throw new Error("from valueOf"); } },
    { toString() { print("toString"); return "3"; } }, { get x() { print("get x"); return 3; }, get flags() { print("get flags"); return 2; } },
    { get x() { throw new Error("from x"); }, get flags() { throw new Error("from flags"); } },
    function () { }, new Number(3)];
}

function run(name, f, unary) {
  const all = values();
  for (let i = 0; i < all.length; i++) {
    for (let j = 0; j < (unary ? 1 : all.length); j++) {
      try {
        print(name + " " + i + " " + j + " " + String(f(all[i], all[j])));
      } catch (e) {
        print(name + " " + i + " " + j + " threw " + e.stack);
      }
    }
  }
}

run("lt", function (a, b) { if (a < b) return 1; return 0; });
run("le", function (a, b) { if (a <= b) return 1; return 0; });
run("gt", function (a, b) { if (a > b) return 1; return 0; });
run("ge", function (a, b) { if (a >= b) return 1; return 0; });
run("seq", function (a, b) { if (a === b) return 1; return 0; });
run("sne", function (a, b) { if (a !== b) return 1; return 0; });
run("eq", function (a, b) { if (a == b) return 1; return 0; });
run("ne", function (a, b) { if (a != b) return 1; return 0; });
run("seq value", function (a, b) { return (a === b) ? 1 : 0; });
run("seq stack and", function (a, b) { return a && b && a === b ? 1 : 0; });
run("add", function (a, b) { var s; s = a + b; return typeof s; });
run("add constant", function (a) { return typeof (a + "k") + typeof (a + 2) + typeof ("k" + a); }, true);
run("add integer", function (a) { var x = a; x = x + 1; return x; }, true);
run("add assign", function (a) { var x = a; x += 2; return x; }, true);
run("increment", function (a) { var x = a; x++; return x; }, true);
run("less than integer", function (a) { var x = a; if (x < 3) return 1; if (x <= 3) return 2; if (x > 3) return 3; if (x >= 3) return 4; return 0; }, true);
run("captured less than integer", function (a) { var x = a; return (function () { if (x < 3) return 1; if (x >= 3) return 2; return 0; })(); }, true);
run("captured increment", function (a) { var x = a; return (function () { x++; x = x + 5; return x; })(); }, true);
run("constant equals local", function (a) { if (3 === a) return 1; if ("3" === a) return 2; if (null === a) return 3; if (null != a) return 4; if (3 == a) return 5; return 0; }, true);
run("constant below local", function (a) { if (3 < a) return 1; if (3 > a) return 2; if ("3" <= a) return 3; return 0; }, true);
run("constant against property", function (a) { if (3 === a.x) return 1; if (null === a.x) return 2; if (0 < a.x) return 3; return 0; }, true);
run("property against value", function (a, b) { if (a.x === b) return 1; if (a.x !== 3) return 2; return 0; });
run("property bits", function (a) { if (a.flags & 4) return 1; if (4 & a.flags) return 2; var r = a.flags & 2; var s = 1 & a.flags; return r + s; }, true);
run("typeof", function (a) {
  if (typeof a === "number") return 1;
  if ("string" === typeof a) return 2;
  if (typeof a !== "object") return typeof a == "undefined" ? 3 : 4;
  return 5;
}, true);
run("truth", function (a) { if (a) return 1; return 0; }, true);
run("not", function (a) { if (!a) return 1; return 0; }, true);
run("and or", function (a, b) { return [a && 1, a || 2, a ?? 3].length + (a && b ? 1 : 0); });
run("dup store", function (a) { var y; if (y = a) return y === a; return [y]; }, true);
run("dup store value", function (a) { var y, z; z = (y = a); return [y === z]; }, true);
run("switch", function (a) {
  switch (a) {
    case 3: return "three";
    case "3": return "text";
    case null: return "null";
    case 0: return "zero";
    case 4294967301: return "big";
    case -2: return "negative";
    case true: return "true";
    case "": return "empty";
    case undefined: return "undefined";
    case 4: case "number": return "either";
  }
  return "none";
}, true);
run("switch integers", function (a) { var x = a; switch (x) { case 1: return 1; case 2: return 2; case 3: return 3; case 4: return 4; default: return 0; } }, true);
run("completion", function (a) { return eval("var t; t = a"); }, true);
run("completion add", function (a) { return eval("var t = a; t += 1"); }, true);
