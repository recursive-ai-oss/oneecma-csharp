// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function g(o) { return o.nmae(); }
g({ name() { return 1; } });
