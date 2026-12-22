// Date formatting and arithmetic over a few hundred instants; the process time zone is UTC.
function __run() {
  var f = dateFns, out = [];
  var base = new Date(Date.UTC(2024, 0, 1));
  for (var i = 0; i < 300; i++) {
    var d = f.addMinutes(f.addHours(base, i * 7), i);
    out.push(f.format(d, 'EEE, MMM do yyyy, h:mm a') + '|' + f.differenceInCalendarDays(d, base) + '|' + f.format(f.startOfWeek(d), 'P') + '|' + f.formatDistance(d, base));
  }
  return out.join('\n');
}
