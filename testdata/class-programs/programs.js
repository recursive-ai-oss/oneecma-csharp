// Random class hierarchies: program(seed) is a script whose value is a log of what constructing and calling them did.
function program(seed) {
  let state = seed * 2654435761 % 4294967296 || 1;
  const rand = n => { state = (state * 1103515245 + 12345) % 2147483648; return Math.floor(state / 65536) % n; };
  const pick = list => list[rand(list.length)];
  const roots = [
    'class K0 { constructor(a, b) { L("K0", a, new.target.name); this.a = a; } m(x) { return "m0:" + x + this.a; } get g() { return "g0" + this.a; } set s(v) { this.stored = v; } }',
    'class K0 extends Array { m(x) { return "m0:" + x + this.length; } get g() { return "g0"; } set s(v) { this.stored = v; } }',
    'class K0 extends Error { m(x) { return "m0:" + x + this.message; } get g() { return this.name; } set s(v) { this.stored = v; } }',
    'class K0 extends Map { constructor(a) { super(); this.set("a", a); } m(x) { return "m0:" + x + this.size; } get g() { return "g0"; } set s(v) { this.stored = v; } }',
    'class K0 extends Promise { constructor(f) { super(typeof f === "function" ? f : r => r(f)); } m(x) { return "m0:" + x; } get g() { return "g0"; } set s(v) { this.stored = v; } }',
    'function K0(a) { L("K0", a, typeof new.target); this.a = a; } K0.prototype.m = function (x) { return "m0:" + x + this.a; }; Object.defineProperty(K0.prototype, "g", { get() { return "g0"; }, configurable: true }); Object.defineProperty(K0.prototype, "s", { set(v) { this.stored = v; }, configurable: true })',
  ];
  const lines = [roots[rand(roots.length)]];
  const depth = 1 + rand(3);
  for (let k = 1; k <= depth; k++) {
    const fields = [];
    if (rand(3) === 0) fields.push(`f${k} = L("field f${k}", typeof this);`);
    if (rand(3) === 0) fields.push(`#p${k} = ${k}; get priv${k}() { return this.#p${k}; } bump() { this.#p${k} += 1; return #p${k} in this; }`);
    if (rand(5) === 0) fields.push(`["c" + ${k}] = (L("computed"), ${k});`);
    const methods = [
      `m(x) { return "m${k}(" + super.m(x + 1) + ")"; }`,
      `get g() { return "g${k}:" + super.g; }`,
      `set s(v) { super.s = v + ${k}; super["s"] += "!"; }`,
      `call(x) { const k = "m"; return super[k](x) + super[k].call(this, x); }`,
    ].filter(() => rand(2) === 0);
    const superCall = pick(['super(a, b);', 'super(...arguments);', 'super(a, b);', '(() => super(a, b))();', 'const up = () => super(a, b); up();']);
    const body = [];
    if (rand(4) === 0) body.push('try { this.early = 1; } catch (e) { L(e.name, e.message); }');
    if (rand(8) === 0) body.push('try { super.m(1); } catch (e) { L(e.name, e.message); }');
    if (rand(5) === 0) body.push('const peek = () => this; try { peek(); } catch (e) { L(e.name, e.message); }');
    body.push(rand(4) === 0 ? `try { ${superCall} } catch (e) { L("caught", e.name, e.message); throw e; }` : superCall);
    if (rand(5) === 0) body.push('try { super(a, b); } catch (e) { L(e.name, e.message); }');
    if (rand(2) === 0) body.push(`L("after super ${k}", new.target.name, typeof this);`);
    if (rand(3) === 0) body.push(`this.t${k} = (() => this.constructor.name + new.target.name)();`);
    if (rand(4) === 0) body.push(`for (let i = 0; i < 3; i++) { this.sum = (this.sum || 0) + i; }`);
    if (rand(4) === 0) body.push('this.s = 1;', 'L(this.stored);');
    if (rand(10) === 0) body.push(pick(['return {own: ' + k + '};', 'return 7;', 'return;', 'return this;', 'return null;', 'if (a > 2) return {own: a};']));
    if (rand(20) === 0) body.length = 0, body.push(pick(['', 'return {bare: 1};', 'this.x = 1;', 'return 1;', 'if (a > 1) super(a);']));
    const ctor = rand(4) === 0 ? '' : `constructor(a, b) { ${body.join(' ')} }`;
    lines.push(`class K${k} extends K${k - 1} { ${fields.join(' ')} ${ctor} ${methods.join(' ')} }`);
  }
  const top = `K${depth}`;
  const twist = rand(8);
  if (twist === 0) lines.push(`Object.setPrototypeOf(${top}, class Other { constructor(a) { L("Other", a, new.target.name); this.other = a; } })`);
  if (twist === 1) lines.push(`Object.setPrototypeOf(${top}, pickNot)`);
  const make = pick([`new ${top}(i, 2)`, `new ${top}(i, 2)`, `new ${top}(...[i, 2])`, `Reflect.construct(${top}, [i, 2])`,
    `Reflect.construct(${top}, [i, 2], class N extends K0 {})`, `Reflect.construct(${top}, [i, 2], function NT() {})`]);
  return `(function () {
  const log = [];
  // Which name the engines put into "Super constructor x of y is not a constructor" differs, whatever the tier.
  const L = (...x) => { log.push(x.join(" ").replace(/ of \\w+( class)? is not a constructor/, " is not a constructor")); return x.length; };
  const pickNot = { not: 1 };
  ${lines.join('\n  ')}
  function make(i) { return ${make}; }
  function show(o) {
    let out = Object.keys(o).map(k => k + "=" + o[k]).join(";") + "|" + Object.prototype.toString.call(o) + "|" + (o.constructor && o.constructor.name);
    for (const f of [() => o.m(1), () => o.g, () => o.call(2), () => { o.s = 3; return o.stored; }, () => o.priv1, () => o.bump && o.bump()]) {
      try { out += "|" + f(); } catch (e) { out += "|" + e.name; }
    }
    return out;
  }
  for (let i = 1; i <= 5; i++) {
    try { L(show(make(i))); } catch (e) { L("threw", e.name, e.message); }
  }
  return log.join("\\n");
})()`;
}
