// Mounts a 500-row table with react-dom's client renderer, then updates it through state, committing synchronously.
var React = require('react'), ReactDOM = require('react-dom'), ReactDOMClient = require('react-dom/client');
var __api = {};
function __Row(props) {
  var h = React.createElement, item = props.item;
  return h('tr', { className: item.id === props.selected ? 'sel' : 'row', onClick: function () {} },
    h('td', null, item.id), h('td', null, item.name), h('td', { style: { textAlign: 'right' } }, item.value.toFixed(2)));
}
var __MemoRow = React.memo(__Row);
function __App(props) {
  var h = React.createElement;
  var state = React.useState({ items: props.items, selected: -1 });
  __api.set = state[1];
  var s = state[0];
  var total = React.useMemo(function () { return s.items.reduce(function (a, x) { return a + x.value; }, 0); }, [s.items]);
  return h('div', null, h('p', null, total.toFixed(2)),
    h('table', null, h('tbody', null, s.items.map(function (x) { return h(__MemoRow, { key: x.id, item: x, selected: s.selected }); }))));
}
function __run() {
  var items = [];
  for (var i = 0; i < 500; i++) items.push({ id: i, name: 'Item ' + i, value: i * 1.25 });
  var container = document.createElement('div');
  var root = ReactDOMClient.createRoot(container);
  ReactDOM.flushSync(function () { root.render(React.createElement(__App, { items: items })); });
  var out = '';
  for (var step = 0; step < 5; step++) {
    items = items.slice();
    var t = items[1]; items[1] = items[items.length - 2]; items[items.length - 2] = t;
    items.splice(step * 10, 3);
    items.push({ id: 1000 + step, name: 'New ' + step, value: step });
    for (var j = 0; j < items.length; j += 10) items[j] = { id: items[j].id, name: items[j].name + '!', value: items[j].value + 1 };
    ReactDOM.flushSync(function () { __api.set({ items: items, selected: step * 7 }); });
    out += container.firstChild.firstChild.textContent + ',';
  }
  out += __html(container);
  ReactDOM.flushSync(function () { root.unmount(); });
  __drain();
  return out.length + out;
}
