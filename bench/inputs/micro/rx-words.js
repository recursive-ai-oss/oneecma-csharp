// Word splitting the way utility libraries do it for camelCase, kebab-case and friends.
function run() {
  const ascii = /[^\x00-\x2f\x3a-\x40\x5b-\x60\x7b-\x7f]+/g;
  const hasUnicode = /[a-z][A-Z]|[A-Z]{2}[a-z]|[0-9][a-zA-Z]|[a-zA-Z][0-9]|[^a-zA-Z0-9 ]/;
  const unicode = RegExp("[A-Z\\xc0-\\xd6]?[a-z\\xdf-\\xf6]+(?=[^a-zA-Z0-9]|[A-Z]|$)|[A-Z]+(?=[^a-zA-Z0-9]|[A-Z][a-z]|$)|[A-Z]?[a-z]+|[A-Z]+|\\d+", 'g');
  const camel = s => (hasUnicode.test(s) ? s.match(unicode) : s.match(ascii) || []).reduce((r, w, i) => (w = w.toLowerCase(), r + (i ? w.charAt(0).toUpperCase() + w.slice(1) : w)), '');
  let out = '';
  for (let i = 0; i < 700; i++) {
    out = camel('  Foo-barBaz_qux XMLHttpRequest v' + i + ' ') + camel('plain words only here ' + i);
  }
  return out;
}
run();
