// Property writes: overwrite, compound assignment, adds from constructors.
function run() {
  class P { constructor(i) { this.a = i; this.b = 0; this.c = null; } }
  let n = 0;
  const o = { x: 0, y: 0, z: 0 };
  for (let i = 0; i < 600000; i++) { o.x = i; o.y += 1; o.z++; }
  for (let i = 0; i < 100000; i++) { const p = new P(i); p.b = p.a + 1; p.c = p; n += p.b & 3; }
  return String(n + o.x + o.y + o.z);
}
run();
