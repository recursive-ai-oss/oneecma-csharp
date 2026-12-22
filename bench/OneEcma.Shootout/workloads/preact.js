// Mounts a 500-row table with preact's DOM renderer, then patches it: reorder, filter, restyle.
function __run() {
  var h = preact.h;
  class Badge extends preact.Component { render(props) { return h('span', { className: 'tag' }, props.label); } }
  function Row(props) {
    var item = props.item;
    return h('tr', { className: item.id === props.selected ? 'sel' : 'row', onClick: function () {} },
      h('td', null, item.id), h('td', null, item.name),
      h('td', { style: { textAlign: 'right' } }, item.value.toFixed(2)),
      h('td', null, item.tags.map(function (t) { return h(Badge, { key: t, label: t }); })));
  }
  function table(items, selected) {
    return h('table', { id: 'grid' }, h('tbody', null, items.map(function (item) { return h(Row, { key: item.id, item: item, selected: selected }); })));
  }
  var items = [];
  for (var i = 0; i < 500; i++) items.push({ id: i, name: 'Item ' + i, value: i * 1.25, tags: ['a' + (i % 3), 'b' + (i % 5)] });
  var root = document.createElement('div');
  preact.render(table(items, -1), root);
  var out = '';
  for (var step = 0; step < 5; step++) {
    items = items.slice();
    var t = items[1]; items[1] = items[items.length - 2]; items[items.length - 2] = t;
    items.splice(step * 10, 3);
    items.push({ id: 1000 + step, name: 'New ' + step, value: step, tags: ['n'] });
    for (var j = 0; j < items.length; j += 10) items[j] = { id: items[j].id, name: items[j].name + '!', value: items[j].value + 1, tags: items[j].tags };
    preact.render(table(items, step * 7), root);
    out += root.firstChild.firstChild.childNodes.length + ',';
  }
  out += __html(root);
  preact.render(null, root);
  __drain();
  return out.length + out;
}
