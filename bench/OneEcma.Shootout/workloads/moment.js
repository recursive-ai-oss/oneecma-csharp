// Date formatting, parsing and arithmetic over a few hundred instants, all in UTC.
function __run() {
  var out = [];
  var base = moment.utc('2024-01-01T00:00:00Z');
  for (var i = 0; i < 300; i++) {
    var d = base.clone().add(i * 7, 'hours').add(i, 'minutes');
    var parsed = moment.utc(d.format('YYYY-MM-DD HH:mm'), 'YYYY-MM-DD HH:mm');
    out.push(d.format('ddd, MMM Do YYYY, h:mm a') + '|' + parsed.diff(base, 'days') + '|' + d.startOf('week').format('L') + '|' + parsed.from(base));
  }
  return out.join('\n');
}
