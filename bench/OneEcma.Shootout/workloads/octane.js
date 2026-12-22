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
  return 'ok';
}
function __check() {
  var list = __suite.benchmarks;
  for (var i = 0; i < list.length; i++) list[i].TearDown();
}
