// Utility-library work over 1000 records.
function __run() {
  var rows = [];
  for (var i = 0; i < 1000; i++) {
    rows.push({ id: i, name: 'user_name_' + (i * 7 % 101), dept: ['eng', 'ops', 'sales', 'hr'][i % 4], score: (i * 37) % 100, tags: ['t' + (i % 5), 'u' + (i % 3)], nested: { a: { b: i % 10 } } });
  }
  var byDept = _.mapValues(_.groupBy(rows, 'dept'), function (g) {
    return { n: g.length, avg: _.round(_.meanBy(g, 'score'), 2), top: _.map(_.take(_.orderBy(g, ['score', 'id'], ['desc', 'asc']), 3), 'id') };
  });
  var uniqTags = _.sortBy(_.uniq(_.flatMap(rows, 'tags')));
  var chunks = _.map(_.chunk(_.range(50), 7), _.sum);
  var cased = _.map(_.take(_.uniq(_.map(rows, 'name')), 8), function (s) { return [_.camelCase(s), _.kebabCase(s), _.startCase(s)]; });
  var clone = _.cloneDeep(rows.slice(0, 100));
  clone[0].nested.a.b = 99;
  var merged = _.merge({}, { a: { b: 1, c: [1, 2] } }, { a: { c: [3], d: 4 } });
  var tpl = _.template('<% _.forEach(items, function (it) { %><li><%- it.name %>:<%= it.score %></li><% }); %>');
  var html = tpl({ items: rows.slice(0, 50) });
  var eq = _.isEqual(rows, _.cloneDeep(rows));
  var squares = _.sum(_.map(_.filter(_.range(1, 2000), function (n) { return n % 3 === 0; }), function (n) { return n * n; }));
  return JSON.stringify({ byDept: byDept, uniqTags: uniqTags, chunks: chunks, cased: cased, orig: rows[0].nested.a.b, cl: clone[0].nested.a.b,
    merged: merged, html: html, eq: eq, squares: squares, pick: _.pick(rows[5], ['id', 'dept']), dif: _.difference(_.range(30), _.range(0, 30, 3)).length });
}
