// One iteration of a JetStream program, synchronous or not.
var __out = null, __bench;
function __run() {
  __out = null;
  if (!__bench) __bench = new Benchmark();
  Promise.resolve()
    .then(function () { return __bench.prepareForNextIteration && __bench.prepareForNextIteration(); })
    .then(function () { return __bench.runIteration(); })
    .then(function () { __out = 'ok'; }, function (e) { __out = 'failed: ' + e; });
  return 'async';
}
function __check() { if (String(__out).indexOf('failed') === 0) throw new Error(__out); }
