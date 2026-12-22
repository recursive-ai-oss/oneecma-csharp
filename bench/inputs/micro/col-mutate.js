// push/pop/shift/splice, Map and Set, typed arrays, object spread and assign.
function run() {
  let n = 0;
  for (let r = 0; r < 10; r++) {
    const q = [];
    for (let i = 0; i < 500; i++) q.push(i);
    while (q.length > 100) n += q.shift() + q.pop();
    q.splice(10, 5, 1, 2, 3);
    n += q.slice(5, 20).concat(q.slice(-3)).indexOf(3) + [...q].reverse()[0];
    const m = new Map(), s = new Set();
    for (let i = 0; i < 1000; i++) { m.set('k' + (i % 300), (m.get('k' + (i % 300)) || 0) + 1); s.add(i % 77); }
    for (const [k, v] of m) n += k.length + v;
    n += s.size + (s.has(5) ? 1 : 0);
    const u = new Uint8Array(4096), f = new Float64Array(512);
    for (let i = 0; i < u.length; i++) u[i] = i * 7;
    for (let i = 0; i < u.length; i++) n += u[i] & 3;
    for (let i = 0; i < f.length; i++) f[i] = u[i] / 3;
    let o = { a: 1, b: 2 };
    for (let i = 0; i < 200; i++) { o = { ...o, ['p' + (i % 20)]: i }; n += Object.keys(o).length + Object.assign({}, o).a + Object.entries({ x: i, y: i }).length; }
  }
  return String(n);
}
run();
