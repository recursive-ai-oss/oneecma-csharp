// Map and Set writes: set, add and delete.
function run() {
  let n = 0;
  for (let r = 0; r < 60; r++) {
    const m = new Map(), s = new Set();
    for (let i = 0; i < 2000; i++) { m.set(i & 511, i); s.add(i & 255); }
    for (let i = 0; i < 256; i++) { m.delete(i); s.delete(i); }
    n += m.size + s.size + m.get(511);
  }
  return String(n);
}
run();
