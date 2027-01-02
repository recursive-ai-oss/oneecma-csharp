// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function f(o) { var v = 2; o.total.value = v; }
f({ totals: 1 });
