// Mounts a 500-row table with Vue's runtime, then mutates the reactive state and lets the scheduler patch the DOM.
var __out = null;
async function __update() {
  var h = Vue.h, items = [];
  for (var i = 0; i < 500; i++) items.push({ id: i, name: 'Item ' + i, value: i * 1.25 });
  var state = Vue.reactive({ items: items, selected: -1 });
  var total = Vue.computed(function () { return state.items.reduce(function (s, x) { return s + x.value; }, 0); });
  var Row = { props: ['item', 'selected'], render: function () {
    var item = this.item;
    return h('tr', { class: ['row', { sel: item.id === this.selected }], onClick: function () {} },
      [h('td', item.id), h('td', item.name), h('td', { style: { textAlign: 'right' } }, item.value.toFixed(2))]);
  } };
  var app = Vue.createApp({ render: function () {
    return h('div', [h('p', total.value.toFixed(2)), h('table', [h('tbody', state.items.map(function (x) { return h(Row, { key: x.id, item: x, selected: state.selected }); }))])]);
  } });
  var root = document.createElement('div');
  app.mount(root);
  var out = '';
  for (var step = 0; step < 5; step++) {
    var list = state.items;
    var t = list[1]; list[1] = list[list.length - 2]; list[list.length - 2] = t;
    list.splice(step * 10, 3);
    list.push({ id: 1000 + step, name: 'New ' + step, value: step });
    for (var j = 0; j < list.length; j += 10) list[j].value += 1;
    state.selected = step * 7;
    await Vue.nextTick();
    out += total.value + ',';
  }
  out += __html(root);
  app.unmount();
  return out.length + out;
}
function __run() {
  __out = null;
  __update().then(function (v) { __out = v; }, function (e) { __out = 'failed: ' + e; });
  return 'async';
}
function __check() { if (String(__out).indexOf('failed') === 0) throw new Error(__out); }
