// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function f(a, b) { if (a < b) { return 1; } return 0; }
f(1, { valueOf() { throw new TypeError("no number"); } });
