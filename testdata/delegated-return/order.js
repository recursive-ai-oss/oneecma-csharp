var log = [];
var inner = { [Symbol.asyncIterator]() { return this; }, next() { return { value: 1, done: false }; }, return(v) { return { value: v, done: true }; } };
async function* outer() { try { yield* inner; } finally { log.push('finally'); yield* ['again']; } }
async function main() {
  const g = outer();
  await g.next();
  Promise.resolve().then(() => log.push(1)).then(() => log.push(2)).then(() => log.push(3)).then(() => log.push(4)).then(() => log.push(5)).then(() => log.push(6)).then(() => log.push(7));
  const a = await g.return('r');
  log.push('got ' + a.value + ' ' + a.done);
  const b = await g.next();
  log.push('got ' + b.value + ' ' + b.done);
}
main();
Promise.resolve().then(() => {});
