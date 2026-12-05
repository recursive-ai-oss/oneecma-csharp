function f() {
  using conn = { [Symbol.dispose]() { throw new Error("close failed"); } };
  conn.x.y;
}
f();
