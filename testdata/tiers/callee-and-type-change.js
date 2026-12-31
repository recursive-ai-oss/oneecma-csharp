// A call site meets another function, then a value of another type, then none at all.
var step = function (a, b) { return a + b; };
function run(seed, n) { var t = seed; for (var i = 0; i < n; i++) t = step(t, 1); return t; }
var out = [run(0, 30), run(2147483640, 30), run('s', 5)];
step = function (a, b) { return a - b; };
out.push(run(0, 30));
step = Math.max;
out.push(run(-1, 3));
try { out.push(run(1n, 3)); } catch (e) { out.push(e.stack); }
step = null;
try { run(0, 3); } catch (e) { out.push(e.stack); }
out.join();
