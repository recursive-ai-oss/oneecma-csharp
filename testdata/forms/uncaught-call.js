// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function g(api) { var id = 1; return api(id); }
g({ x: 1 });
