// Splitting and trimming text.
function run() {
  const text = 'alpha, beta;gamma  delta\tepsilon,zeta eta theta\r\niota kappa;lambda mu\n'.repeat(60);
  let n = 0;
  for (let i = 0; i < 20; i++) {
    n += text.split(/[\s,;]+/).length;
    for (const line of text.split(/\r?\n/)) n += line.replace(/^\s+|\s+$/g, '').length;
    n += text.match(/[a-z]+a\b/g).length;
    n += text.search(/lambda mu$/m);
  }
  return String(n);
}
run();
