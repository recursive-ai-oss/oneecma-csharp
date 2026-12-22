// URL, date and e-mail parsing with captures.
function run() {
  const url = /^(?:([a-z][a-z0-9+.-]*):)?(?:\/\/(?:([^\/?#@]*)@)?([^\/?#:]*)(?::(\d+))?)?([^?#]*)(?:\?([^#]*))?(?:#(.*))?$/i;
  const date = /(\d{4})-(\d{2})-(\d{2})(?:T(\d{2}):(\d{2})(?::(\d{2})(?:\.(\d+))?)?(Z|[+-]\d{2}:?\d{2})?)?/;
  const email = /^[a-zA-Z0-9.!#$%&'*+\/=?^_`{|}~-]+@[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*$/;
  let acc = 0;
  for (let i = 0; i < 2500; i++) {
    const u = url.exec('https://user:pw@www.example' + (i % 10) + '.com:8080/path/to/page' + i + '.html?q=a&n=' + i + '#top');
    acc += u[3].length + u[5].length + +u[4];
    const d = date.exec('updated on 2026-03-' + (10 + i % 20) + 'T12:34:56.789Z by someone');
    acc += +d[3] + d.index;
    acc += email.test('first.last+tag' + i + '@mail.example.co.uk') ? 1 : 0;
    acc += email.test('not an address ' + i) ? 1000 : 0;
  }
  return String(acc);
}
run();
