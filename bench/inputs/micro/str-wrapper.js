// Generic methods applied to string primitives: type checks and array methods borrowed for strings.
function run() {
  const toString = Object.prototype.toString, has = Object.prototype.hasOwnProperty;
  const words = 'alpha beta gamma delta epsilon zeta eta theta'.split(' ');
  let n = 0;
  for (let r = 0; r < 3000; r++) {
    const w = words[r % words.length];
    if (toString.call(w) === '[object String]') n++;
    if (has.call(w, 'length')) n++;
    n += [].indexOf.call(w, 'a') + [].slice.call(w, 0, 2).length + Object(w).length;
  }
  return String(n);
}
run();
