// Orders that run through the built-ins' own handlers: the combinators, adopting a returned promise and for await over a sync
// iterable. Each case logs beside a chain of ticks, so a job too many or too few moves the entries.
// Node does not close a sync iterator whose value rejects under for await (ECMA-262 27.1.6.4 does), so no case logs that close.
const cases = {
  async combinators(log) {
    const settle = kind => (v, i) => i % 3 === 2 ? Promise.reject('no' + i) : Promise.resolve(v);
    const mixed = () => [1, 2, Promise.resolve(3), { then(r) { log('thenable'); r(4); } }, new Promise(r => Promise.resolve().then(() => r(5)))];
    Promise.all(mixed()).then(v => log('all', v.join()));
    Promise.allSettled(mixed().concat(Promise.reject(6))).then(v => log('settled', JSON.stringify(v)));
    Promise.any([Promise.reject(1), { then(_, j) { j(2); } }]).catch(e => log('any', e.constructor.name, e.errors.join()));
    Promise.any([Promise.reject(1), 2, 3]).then(v => log('any', v));
    Promise.all([1, 2, 3].map(settle())).then(v => log('?', v), e => log('all rejected', e));
    Promise.all([]).then(v => log('empty', v.length));
    Promise.race([new Promise(r => r(1)), 2]).then(v => log('race', v));
  },
  async changedPromises(log) {
    const own = Promise.resolve('own');
    own.then = function (f, r) { log('own then', typeof f, typeof r, f.length, JSON.stringify(f.name)); return Promise.prototype.then.call(this, f, r); };
    const watched = Promise.resolve('watched');
    Object.defineProperty(watched, 'constructor', { get() { log('constructor read'); return Promise; } });
    class Sub extends Promise {}
    const species = Promise.resolve('species');
    species.constructor = { [Symbol.species]: Sub };
    const broken = Promise.resolve('broken');
    Object.defineProperty(broken, 'constructor', { get() { throw 'no constructor'; }, configurable: true });
    Promise.all([own, watched, species, Sub.resolve('sub')]).then(v => log('all', v.join()));
    Promise.allSettled([watched, species]).then(v => log('settled', v.map(x => x.value).join()));
    Promise.all([broken]).catch(e => log('all', e));
    Sub.all([1, Promise.resolve(2)]).then(v => log('sub all', v.join()));
  },
  async adopted(log) {
    const p = Promise.resolve('p');
    const no = Promise.reject('no'); no.catch(() => {});
    let release;
    const late = new Promise(r => release = r);
    (async () => p)().then(v => log('returned', v));
    (async () => no)().catch(v => log('returned rejected', v));
    (async () => late)().then(v => log('returned late', v));
    new Promise(r => r(p)).then(v => log('resolved with', v));
    Promise.resolve().then(() => p).then(v => log('from then', v));
    Promise.resolve().then(() => no).catch(v => log('from then rejected', v));
    class Sub extends Promise {}
    const species = Promise.resolve('species');
    species.constructor = { [Symbol.species]: Sub };
    (async () => species)().then(v => log('species', v));
    const broken = Promise.resolve('broken');
    Object.defineProperty(broken, 'constructor', { get() { log('constructor read'); throw 'no constructor'; } });
    new Promise(r => r(broken)).catch(v => log('broken', v));
    Promise.resolve().then(() => release('late'));
  },
  async resolveAndReject(log) {
    const thenable = { get then() { log('then read'); return r => { log('then called'); r('t'); }; } };
    Promise.resolve(thenable).then(v => log(v));
    log('after resolve');
    Promise.resolve({ get then() { throw 'bad then'; } }).catch(v => log(v));
    Promise.resolve(1).finally(() => 2).then(v => log('finally', v));
    Promise.reject(3).finally(() => Promise.resolve(4)).catch(v => log('finally', v));
  },
  async forAwaitSync(log) {
    for await (const v of [1, Promise.resolve(2), { then(r) { log('thenable'); r(3); } }]) log('item', v);
    const closing = { i: 0, next() { return { done: this.i > 1, value: this.i++ ? Promise.reject('bad') : 'ok' }; }, return() { return {}; }, [Symbol.iterator]() { return this; } };
    try { for await (const v of closing) log('item', v); } catch (e) { log('caught', e); }
    const last = { next() { return { done: true, value: Promise.reject('unused') }; }, [Symbol.iterator]() { return this; } };
    try { for await (const v of last) log('item', v); log('ended'); } catch (e) { log('caught', e); }
    function* g() { try { yield 1; yield Promise.resolve(2); yield Promise.reject('g'); } finally { } }
    async function* d() { yield* g(); }
    try { for await (const v of d()) log('item', v); } catch (e) { log('caught', e); }
  },
};
function run(name, done) {
  const out = [];
  let tick = 0;
  const log = (...a) => out.push(a.join(' '));
  const step = () => { if (++tick <= 60) { log('.' + tick); Promise.resolve().then(step); } else done(out.join('|')); };
  cases[name](log);
  Promise.resolve().then(step);
}
var names = Object.keys(cases);
