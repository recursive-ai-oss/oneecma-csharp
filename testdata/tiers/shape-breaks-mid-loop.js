// The receiver changes while the loop that reads it is running.
function P(x) { this.x = x; this.y = 2; }
function read(o) { return o.x + o.y; }
function run(o, n) {
  var t = '';
  for (var i = 0; i < n; i++) {
    if (i === 20) { delete o.x; o.x = 'moved'; }
    if (i === 30) Object.defineProperty(o, 'y', { get() { return new Error('here').stack; }, configurable: true });
    t = read(o);
  }
  return t;
}
run(new P(1), 40) + run(new P(2), 10);
