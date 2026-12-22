// Building strings: concatenation, templates, number conversion, join.
function run() {
  let n = 0;
  for (let r = 0; r < 20; r++) {
    let s = '';
    const parts = [];
    for (let i = 0; i < 500; i++) {
      s += `<${i}:${i * 1.5}>`;
      parts.push('k' + i + '=' + (i / 7).toFixed(2));
    }
    const j = parts.join('&');
    n += s.length + j.length + +('' + (r * 1234567.125)).length + Number('  42.5 ') + parseInt('1234px', 10) + parseFloat('3.25e2x');
  }
  return String(n);
}
run();
