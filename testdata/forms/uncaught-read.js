// Ends uncaught: the report, its spans and the stack must not depend on the forms.
function f(order) { var n = 0; n = order.items.length; return n; }
f({ lineItems: [1] });
