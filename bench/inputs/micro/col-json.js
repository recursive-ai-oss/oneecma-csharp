// JSON round trips of a nested document.
function run() {
  const doc = { items: Array.from({ length: 300 }, (_, i) => ({ id: i, name: 'item "' + i + '"\n', price: i * 1.25, ok: i % 2 === 0, tags: ['a', 'b'], meta: null })) };
  let n = 0;
  for (let r = 0; r < 12; r++) {
    const s = JSON.stringify(doc);
    const back = JSON.parse(s);
    n += s.length + back.items.length + back.items[7].name.length;
  }
  return String(n);
}
run();
