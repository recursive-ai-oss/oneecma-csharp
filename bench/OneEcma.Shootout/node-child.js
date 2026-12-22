// The Node side of one measurement: same protocol as the .NET child. Node is run as a black box.
// Usage: node [--jitless] node-child.js <script> <warmMs> <measureMs> [cold]
'use strict';
const fs = require('fs');
const vm = require('vm');
const crypto = require('crypto');
const [file, warmMs, measureMs, coldOnly] = process.argv.slice(2);
const source = fs.readFileSync(file, 'utf8');
// Captured before the workload can install its own timer stubs.
const later = setImmediate;
const write = process.stdout.write.bind(process.stdout);
const now = () => Number(process.hrtime.bigint()) / 1e6;
const emit = (o) => { o.peakRssKb = process.resourceUsage().maxRSS; write('R ' + JSON.stringify(o) + '\n'); };
// The script runs in the main context: a vm context would make every global access go through an interceptor.
const run = (code) => vm.runInThisContext(code);

function runSite(files) {
  const sources = files.map((f) => fs.readFileSync(f, 'utf8'));
  run(sources[0]);
  let ran = 0, ranChars = 0, allChars = 0;
  const errors = [];
  const unhandled = [];
  process.on('unhandledRejection', (e) => unhandled.push(('unhandled: ' + String(e)).replace(/\n/g, ' ').slice(0, 160)));
  const t0 = now();
  for (let i = 1; i < sources.length; i++) {
    allChars += sources[i].length;
    try {
      run(sources[i]);
      ran++;
      ranChars += sources[i].length;
    } catch (e) {
      errors.push(('#' + i + ': ' + String(e)).replace(/\n/g, ' ').slice(0, 160));
    }
  }
  const share = Math.floor((100 * ranChars) / Math.max(1, allChars));
  const loadMs = now() - t0;
  // Rejections are reported once the microtasks have run.
  // Turning the event loop also delivers what the page posted, whose failures are not about loading it.
  process.on('uncaughtException', () => {});
  later(() => {
    const listed = errors.slice(0, 4).concat(unhandled.slice(0, 2));
    emit({ loadMs, done: true, result: ran + ' of ' + (sources.length - 1) + ' scripts, ' + share + '% of characters | ' + listed.join(' | ') });
    process.exit(0);
  });
}

async function once() {
  let result = run('__run()');
  if (result === 'async') {
    await new Promise((done) => later(done));
    result = run('String(__out)');
  }
  return String(result);
}

(async () => {
  if (file.endsWith('.site')) return runSite(source.split('\n').filter(Boolean));
  const t0 = now();
  run(source);
  const t1 = now();
  const first = await once();
  const t2 = now();
  const hash = (s) => crypto.createHash('sha256').update(s).digest('hex').slice(0, 16) + ':' + s.slice(0, 120);
  const out = { loadMs: t1 - t0, firstMs: t2 - t1, result: hash(first) };
  emit(out);
  if (coldOnly) return;
  let last = first;
  const warmStart = now();
  for (let i = 0; i < 2 || (now() - warmStart < +warmMs && i < 2000); i++) last = await once();
  const times = [];
  const start = now();
  while (times.length < 3 || (now() - start < +measureMs && times.length < 2000)) {
    const a = now();
    last = await once();
    const d = now() - a;
    times.push(d);
    if (d > 1000 || times.length === 3) emit(Object.assign(out, summary(times)));
  }
  run("typeof __check === 'function' && __check()");
  emit(Object.assign(out, summary(times), { steadyResult: hash(last), done: true }));
})().catch((e) => { emit({ error: (String(e) + ' | ' + String((e && e.stack) || '').split('\n').filter((l) => l.startsWith('    at ')).slice(0, 4).join(' | ')).slice(0, 600) }); process.exitCode = 1; });

function summary(times) {
  const s = times.slice().sort((a, b) => a - b);
  return { steadyMs: s[s.length >> 1], iterations: s.length };
}
