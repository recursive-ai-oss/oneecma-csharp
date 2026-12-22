// Grouping, scales, path generation, number formats and a treemap layout.
function __run() {
  var data = d3.range(2000).map(function (i) { return { i: i, group: 'g' + (i % 23), sub: 's' + (i % 7), value: (i * 7919) % 1000 }; });
  var x = d3.scaleLinear().domain([0, 1999]).range([0, 960]);
  var y = d3.scaleLinear().domain(d3.extent(data, function (d) { return d.value; })).nice().range([500, 0]);
  var line = d3.line().x(function (d) { return x(d.i); }).y(function (d) { return y(d.value); }).curve(d3.curveMonotoneX);
  var path = line(data.slice(0, 600));
  var rolled = d3.rollup(data, function (v) { return d3.sum(v, function (d) { return d.value; }); }, function (d) { return d.group; }, function (d) { return d.sub; });
  var root = d3.hierarchy([null, rolled], function (p) { return p[1] instanceof Map ? Array.from(p[1]) : null; })
    .sum(function (p) { return typeof p[1] === 'number' ? p[1] : 0; })
    .sort(function (a, b) { return b.value - a.value; });
  d3.treemap().size([960, 500]).padding(1)(root);
  var fmt = d3.format(',.2f');
  var cells = root.leaves().map(function (l) { return l.data[0] + ':' + fmt(l.x0) + ',' + fmt(l.y0) + ',' + fmt(l.value); });
  var bins = d3.bin().value(function (d) { return d.value; }).thresholds(20)(data).map(function (b) { return b.length; });
  return path.length + path.slice(0, 200) + cells.join(';') + bins.join(',') + d3.median(data, function (d) { return d.value; });
}
