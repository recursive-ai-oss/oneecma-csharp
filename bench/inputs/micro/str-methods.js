// split, join, replace, indexOf, comparisons, case mapping and string property keys.
function run() {
  const csv = 'id,name,price,qty,tags\n' + '17,Widget Deluxe,19.99,3,a|b|c\n'.repeat(200);
  let n = 0;
  for (let r = 0; r < 12; r++) {
    const map = {};
    for (const line of csv.split('\n')) {
      const f = line.split(',');
      map[f[0] + ':' + (n % 50)] = f;
      n += f.length + f.join(';').replace('|', '/').toUpperCase().indexOf('A') + (f[1] < 'Z' ? 1 : 0);
      if (line.startsWith('17') && line.endsWith('c') && line.includes('Widget')) n += line.trim().toLowerCase().length;
    }
    n += Object.keys(map).length + csv.replaceAll(',', ';').length + csv.lastIndexOf('Widget') + 'abc'.padStart(9, '-').repeat(3).localeCompare('x');
  }
  return String(n);
}
run();
