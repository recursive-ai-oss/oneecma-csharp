// Collecting results one element at a time through call and apply, as DOM libraries do.
function run() {
  const push = Array.prototype.push, slice = [].slice;
  const nodes = Array.from({ length: 40 }, (_, i) => ({ id: i, kids: [i, i + 1] }));
  let n = 0;
  for (let r = 0; r < 600; r++) {
    const matched = [], queue = [], all = [];
    for (let i = 0; i < nodes.length; i++) {
      push.call(matched, nodes[i]);
      push.apply(queue, [i]);
      push.apply(all, nodes[i].kids);
      if (i % 7 === 0) { const one = []; one.push.call(one, i); n += one.length; }
    }
    n += matched.length + queue.length + all.length + slice.call(matched, 1, 4).length;
  }
  return String(n);
}
run();
