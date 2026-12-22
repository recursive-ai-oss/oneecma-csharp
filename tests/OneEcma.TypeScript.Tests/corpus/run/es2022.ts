// expect: 0,1,4,9,10,11,20,21|6|18446744073709551616|1020|8|true|false|fboom|512|4
function* gen(n: number): Generator<number, void, unknown> { for (let i = 0; i < n; i++) yield i * i; }
let acc: number[] = [...gen(4)];
let x: number | undefined;
x ??= 5; x ||= 7; x &&= x + 1;
const big = 2n ** 64n;
outer: for (const i of [1, 2, 3]) { for (let j = 0; j < 3; j++) { if (j === 2) continue outer; if (i === 3) break outer; acc.push(i * 10 + j); } }
const re = /(\d+)-(\d+)/.exec("10-20")!;
const objAcc = { _v: 1, get v() { return this._v; }, set v(n: number) { this._v = n * 2; } };
objAcc.v = 4;
class P { #p = 1; static has(o: object) { return #p in o; } }
let r2 = "";
try { try { throw new RangeError("boom"); } finally { r2 += "f"; } } catch (e) { r2 += (e as Error).message; }
[acc.join(), x, String(big), re[1] + re[2], objAcc.v, P.has(new P()), P.has({}), r2, 2 ** 3 ** 2, (-2) ** 2].join("|")
