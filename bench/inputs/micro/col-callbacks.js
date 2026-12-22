// Array methods with script callbacks.
function run() {
  const items = Array.from({ length: 1000 }, (_, i) => ({ id: i, price: (i * 37) % 101, tag: i % 3 }));
  let n = 0;
  for (let r = 0; r < 20; r++) {
    n += items.filter(x => x.tag === 1).map(x => x.price * 2).reduce((a, b) => a + b, 0);
    items.forEach(x => { n += x.tag; });
    n += items.findIndex(x => x.id === 900) + (items.some(x => x.price > 99) ? 1 : 0) + (items.every(x => x.id >= 0) ? 1 : 0);
    n += items.map(x => x.price).sort((a, b) => a - b)[500] + items.map(x => x.price).includes(100);
  }
  return String(n);
}
run();
