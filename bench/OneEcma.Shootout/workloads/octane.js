// One run of every benchmark in the loaded Octane suite. Setup happens once; the suite's own checks run in __check.
var __suite = BenchmarkSuite.suites[BenchmarkSuite.suites.length - 1];
var __ready = false;
// The shell that zlib expects.
var print = function () {};
var read = function () { return ''; };
function __run() {
  var list = __suite.benchmarks;
  for (var i = 0; i < list.length; i++) {
    // Reseeded each time, so every run does the same work.
    BenchmarkSuite.ResetRNG();
    if (!__ready) list[i].Setup();
    list[i].run();
  }
  __ready = true;
  return __suite.name === 'zlib' ? 'ok ' + __written() : 'ok';
}
// zlib prints nothing and checks nothing, so an engine that gives up halfway looks finished. How much of the start of its memory (J, in the
// published program) it has written tells: the count is the same after every complete run.
function __written() {
  var n = 0;
  for (var i = 0; i < 65536; i++) if (J[i]) n++;
  return n;
}
function __check() {
  var list = __suite.benchmarks;
  for (var i = 0; i < list.length; i++) list[i].TearDown();
}
