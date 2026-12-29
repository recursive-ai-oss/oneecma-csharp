// A method found on a prototype is replaced, shadowed by a getter, and the receiver becomes a proxy.
function P() { this.v = 1; }
P.prototype.m = function (k) { return this.v + k; };
function call(o, k) { return o.m(k); }
var o = new P(), out = [];
for (var i = 0; i < 40; i++) {
  if (i === 10) P.prototype.m = function (k) { return 'new' + k; };
  if (i === 20) Object.defineProperty(o, 'm', { get() { out.push('get'); return Math.abs; }, configurable: true });
  if (i === 30) o = new Proxy(new P(), { get(t, p) { out.push(String(p)); return t[p]; } });
  out.push(call(o, i));
}
Object.setPrototypeOf(o, null);
try { call(null, 0); } catch (e) { out.push(e.stack); }
out.join();
