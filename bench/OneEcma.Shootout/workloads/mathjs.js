// Expression parsing and evaluation, matrices and units from a large bundled library.
function __run() {
  var out = [], scope = { a: 3, b: 4 };
  for (var i = 0; i < 60; i++) {
    scope.x = i;
    out.push(math.format(math.evaluate('sqrt(a^2 + b^2) * x + sin(x) - log(x + 1, 2)', scope), { precision: 10 }));
  }
  var m = math.matrix([[2, 1, 0], [1, 3, 1], [0, 1, 4]]);
  var p = m;
  for (var j = 0; j < 20; j++) p = math.divide(math.multiply(p, m), 5);
  out.push(math.format(math.det(p), { precision: 10 }), math.format(math.inv(m), { precision: 6 }));
  out.push(math.format(math.derivative('x^3 * sin(x) + exp(2x)', 'x')), math.format(math.unit('12.7 cm').toNumber('inch'), { precision: 6 }));
  return out.join(';');
}
