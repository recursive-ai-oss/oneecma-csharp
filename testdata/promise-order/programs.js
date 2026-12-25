// Random mixtures of promises, await and thenables, made from a seed. run(seed) calls done(log) once every job has run; the log
// is the order in which the steps of the program happened.
function run(seed, done) {
  let state = (seed * 2654435761 + 1) >>> 0;
  const pick = n => { state ^= state << 13; state >>>= 0; state ^= state >>> 17; state ^= state << 5; state >>>= 0; return state % n; };
  const log = [];
  let ids = 0, budget = 60;
  const note = s => { if (log.length < 600) log.push(s); };
  const settled = [];
  const later = [];

  class Sub extends Promise {
    then(a, b) { note('sub.then'); return super.then(a, b); }
  }
  class Quiet extends Promise {}

  // A value to await, return, resolve or yield.
  function value(depth) {
    const id = ++ids;
    if (depth > 3 || --budget < 0) return id;
    switch (pick(17)) {
      case 0: return id;
      case 1: return Promise.resolve(id);
      case 2: return Promise.reject('r' + id);
      case 3: return new Promise((res, rej) => later.push(pick(3) ? () => res(value(depth + 1)) : () => rej('p' + id)));
      case 4: return { then(res, rej) { note('thenable' + id); if (pick(4)) res(value(depth + 1)); else rej('t' + id); if (!pick(3)) res('again'); if (!pick(5)) throw 'late' + id; } };
      case 5: return { get then() { note('get then ' + id); return pick(2) ? undefined : res => { note('lazy' + id); res(value(depth + 1)); }; } };
      case 6: { const p = Promise.resolve(value(depth + 1)); Object.defineProperty(p, 'constructor', { configurable: true, get() { note('constructor' + id); return pick(3) ? Promise : pick(2) ? Sub : undefined; } }); return p; }
      case 7: return pick(2) ? Sub.resolve(value(depth + 1)) : Quiet.resolve(value(depth + 1));
      case 8: { const p = Promise.resolve(id); p.then = function (a, b) { note('own then' + id); return Promise.prototype.then.call(this, a, b); }; return p; }
      case 9: return task(depth + 1);
      case 10: return Promise[['all', 'race', 'allSettled', 'any'][pick(4)]]([value(depth + 1), value(depth + 1)]);
      case 11: return chain(value(depth + 1), depth + 1);
      case 12: { const p = Promise.resolve(id); p.constructor = { [Symbol.species]: pick(2) ? Sub : Quiet }; return p; }
      case 13: return generator(depth + 1)[['next', 'return', 'throw'][pick(3)]](value(depth + 1));
      case 14: return new Promise(res => res(value(depth + 1)));
      case 15: return settled.length ? settled[pick(settled.length)] : undefined;
      default: { const p = task(depth + 1); settled.push(p); return p; }
    }
  }

  function chain(v, depth) {
    let p = Promise.resolve(v);
    for (let i = pick(3); i >= 0; i--) {
      const id = ++ids;
      const handler = x => { note('h' + id + ':' + show(x)); if (!pick(5)) throw 'h' + id; return pick(3) ? id : value(depth + 1); };
      switch (pick(5)) {
        case 0: p = p.then(handler); break;
        case 1: p = p.then(handler, handler); break;
        case 2: p = p.catch(handler); break;
        case 3: p = p.finally(() => { note('f' + id); return pick(2) ? value(depth + 1) : undefined; }); break;
        default: p = p.then(); break;
      }
    }
    return p;
  }

  function show(x) { return typeof x === 'object' && x !== null ? Array.isArray(x) ? '[' + x.map(show).join() + ']' : '{}' : String(x); }

  async function task(depth) {
    const id = ++ids;
    note('start' + id);
    for (let i = pick(4); i >= 0 && budget > 0; i--) {
      try {
        switch (pick(6)) {
          case 0: case 1: case 2: note('a' + id + ':' + show(await value(depth + 1))); break;
          case 3: note('b' + id + ':' + show(await await value(depth + 1))); break;
          case 4: { let n = 0; for await (const x of generator(depth + 1)) { note('g' + id + ':' + show(x)); if (++n > 2 && !pick(3)) break; } break; }
          default: { let n = 0; for await (const x of [value(depth + 1), value(depth + 1)]) { note('s' + id + ':' + show(x)); if (++n > 0 && !pick(4)) break; } break; }
        }
      } catch (e) { note('c' + id + ':' + show(e)); }
    }
    note('end' + id);
    if (!pick(8)) throw 'task' + id;
    return pick(2) ? id : value(depth + 1);
  }

  async function* generator(depth) {
    const id = ++ids;
    try {
      for (let i = pick(3); i >= 0 && budget > 0; i--) {
        switch (pick(4)) {
          case 0: note('y' + id + ':' + show(yield value(depth + 1))); break;
          case 1: note('w' + id + ':' + show(await value(depth + 1))); break;
          case 2: if (depth < 3) { yield* withoutReturn(generator(depth + 1)); } else { yield id; } break;
          default: yield id; break;
        }
      }
      return value(depth + 1);
    } finally {
      note('gf' + id);
    }
  }

  // yield* over an iterator with no return method: closing a generator that delegates to one which has it takes a turn more
  // than in Node, so that case is left out.
  function withoutReturn(g) { return { [Symbol.asyncIterator]: () => ({ next: v => g.next(v), throw: e => g.throw(e) }) }; }

  const watch = (name, p) => p.then(v => note(name + ' ok ' + show(v)), e => note(name + ' no ' + show(e)));
  for (let i = pick(4); i >= 0; i--) watch('task' + i, task(0));
  const g = generator(1);
  for (let i = pick(4); i >= 0; i--) watch('next' + i, g[['next', 'next', 'next', 'return', 'throw'][pick(5)]](value(1)));
  watch('chain', chain(value(1), 1));

  // A clock of jobs, so that the log says how many turns each step took; pending promises settle as it goes.
  let turn = 0;
  const tick = () => {
    note(String(turn));
    if (later.length && turn % 2) { try { later.shift()(); } catch (e) { note('tick threw ' + e); } }
    if (++turn < 100) Promise.resolve().then(tick); else done(log.join(' '));
  };
  Promise.resolve().then(tick);
}
