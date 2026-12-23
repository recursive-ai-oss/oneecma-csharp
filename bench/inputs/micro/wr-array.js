// Array writes: element stores and push.
function run() {
  let n = 0;
  for (let r = 0; r < 60; r++) {
    const a = [], b = new Array(2000);
    for (let i = 0; i < 2000; i++) a.push(i);
    for (let i = 0; i < 2000; i++) a[i] = a[i] + 1;
    for (let i = 0; i < 2000; i++) b[i] = i & 7;
    n += a[1999] + b[1999] + a.length;
  }
  return String(n);
}
run();
