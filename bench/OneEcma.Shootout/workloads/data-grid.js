// A data grid without a framework: 1000 rows by 8 columns, sorted, filtered and updated in place every tick.
class Cell {
  constructor(row, key) { this.el = document.createElement('td'); this.row = row; this.key = key; this.shown = undefined; }
  update(record) {
    var v = record[this.key];
    if (v === this.shown) return false;
    this.shown = v;
    this.el.textContent = typeof v === 'number' ? v.toFixed(2) : v;
    return true;
  }
}
class Grid {
  constructor(columns) {
    this.columns = columns;
    this.el = document.createElement('tbody');
    this.rows = new Map();
  }
  render(records) {
    var changed = 0, seen = new Set(), cursor = this.el.firstChild;
    for (const record of records) {
      let row = this.rows.get(record.id);
      if (!row) {
        const tr = document.createElement('tr');
        row = { tr, cells: this.columns.map((key) => new Cell(tr, key)) };
        for (const cell of row.cells) tr.appendChild(cell.el);
        this.rows.set(record.id, row);
      }
      for (const cell of row.cells) if (cell.update(record)) changed++;
      seen.add(record.id);
      if (row.tr !== cursor) this.el.insertBefore(row.tr, cursor); else cursor = cursor.nextSibling;
    }
    for (const [id, row] of this.rows) if (!seen.has(id)) { row.tr.remove(); this.rows.delete(id); }
    return changed;
  }
}
function __run() {
  const columns = ['id', 'symbol', 'price', 'change', 'volume', 'bid', 'ask', 'status'];
  const records = [];
  for (let i = 0; i < 1000; i++) records.push({ id: i, symbol: `S${i}`, price: 100 + (i % 37), change: 0, volume: i * 10, bid: 99, ask: 101, status: 'open' });
  const grid = new Grid(columns);
  let changed = grid.render(records), seed = 7, summary = '';
  for (let tick = 0; tick < 10; tick++) {
    for (let k = 0; k < 200; k++) {
      seed = (seed * 1103515245 + 12345) % 2147483648;
      const r = records[seed % records.length];
      const delta = ((seed >> 8) % 200 - 100) / 50;
      Object.assign(r, { price: r.price + delta, change: delta, bid: r.price - 1, ask: r.price + 1, status: delta > 0 ? 'up' : 'down' });
    }
    const view = records.filter(({ id }) => (id + tick) % 9 !== 0).sort((a, b) => b.price - a.price || a.id - b.id).slice(0, 400);
    changed += grid.render(view);
    summary += view[0].symbol + ':' + view.reduce((s, r) => s + r.price, 0).toFixed(2) + ';';
  }
  return changed + ' ' + summary + grid.el.firstChild.textContent;
}
