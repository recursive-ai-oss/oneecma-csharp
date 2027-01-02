// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function f(a) { var s = 0; for (var i = 0; i < a.length; i++) { s += a[i].price; } return s; }
f([{ price: 1 }, null]);
