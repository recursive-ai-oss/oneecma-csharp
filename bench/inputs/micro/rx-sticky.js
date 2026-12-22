// A sticky-flag tokenizer over one string, as expression and template parsers write it.
function run() {
  const re = /\s*(?:(\d+)|([A-Za-z_]\w*)|(==|<=|>=|[-+*\/=<>(),;]))/y;
  const src = 'x1 = (y + 42) * foo(bar, 7) >= baz == 3; '.repeat(300);
  let n = 0;
  for (let r = 0; r < 5; r++) {
    re.lastIndex = 0;
    let m;
    while ((m = re.exec(src))) n += m[1] ? 1 : m[2] ? 2 : 3;
  }
  return String(n);
}
run();
