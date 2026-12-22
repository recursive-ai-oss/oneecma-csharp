// Template expansion and HTML escaping: global replace with a function.
function run() {
  const tpl = '<li class="{{ cls }}"><a href="/u/{{id}}">{{ name }}</a> <span>{{ bio }}</span></li>\n'.repeat(20);
  const escapes = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };
  const escape = s => s.replace(/[&<>"']/g, c => escapes[c]);
  let n = 0;
  for (let i = 0; i < 150; i++) {
    const data = { cls: 'row', id: i, name: 'Ann <' + i + '>', bio: 'likes "tea" & cake, and some longer plain text that needs no escaping at all' };
    n += tpl.replace(/\{\{\s*(\w+)\s*\}\}/g, (all, key) => escape(String(data[key]))).length;
  }
  return String(n);
}
run();
