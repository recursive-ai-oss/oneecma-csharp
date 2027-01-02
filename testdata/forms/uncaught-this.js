// Ends uncaught: the report, its spans and the stack must not depend on the forms.
var o = { f() { "use strict"; return this.a.b; } };
o.f();
