// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function f() { var r = function () { late++; }; r(); let late = 0; }
f();
