function res(name, fail) {
  return { [Symbol.dispose]() { if (fail) throw new Error(name + " failed to close"); } };
}
function work() {
  using a = res("a", true);
  using b = res("b", true);
  using c = res("c", false);
  return 1;
}
work();
