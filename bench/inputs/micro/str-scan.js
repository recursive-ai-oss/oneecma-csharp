// Character-level scanning as parsers do it, with slices and one-character strings.
function run() {
  const src = 'alpha=1&beta=two&gamma=33&delta={x:[1,2,3]}&'.repeat(150);
  let n = 0;
  for (let r = 0; r < 6; r++) {
    let start = 0, depth = 0;
    for (let i = 0; i < src.length; i++) {
      const c = src[i];
      if (c === '{' || c === '[') depth++;
      else if (c === '}' || c === ']') depth--;
      else if (c === '&' && depth === 0) { const part = src.slice(start, i); n += part.indexOf('=') + part.length; start = i + 1; }
      else if (src.charCodeAt(i) >= 48 && src.charCodeAt(i) <= 57) n += +c;
    }
  }
  return String(n);
}
run();
