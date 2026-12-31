// An arrow that reads `this` before its derived constructor has one throws inside its own handlers.
var out = [], cleaned = 0;
class A {}
class B extends A {
  constructor(early) {
    var caught = () => { try { return typeof this } catch (e) { return 'caught ' + e.name } };
    var last = () => { try { return typeof this } finally { cleaned++ } };
    var pick = k => { try { switch (k) { case this: return 'same'; default: return 'other'; } } catch (e) { return 'switch ' + e.name } };
    if (early) {
      out.push(caught(), pick(1));
      try { last() } catch (e) { out.push('outer ' + e.name) }
    }
    super();
    out.push(caught(), last(), pick(this));
  }
}
for (var i = 0; i < 60; i++) new B(false);
out.length = 0;
cleaned = 0;
for (var i = 0; i < 40; i++) new B(true);
out.slice(-8).join(' ') + ' cleaned=' + cleaned;
