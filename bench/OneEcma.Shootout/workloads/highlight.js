// Syntax highlighting of a few hundred lines of source: regular expressions over long strings.
var __code = (function () {
  var s = [];
  for (var i = 0; i < 60; i++) {
    s.push('/** Adds ' + i + '. */\nexport async function add' + i + '(a, b = ' + i + ') {\n  const re = /ab+c/gi; // note\n  if (a > b) return `sum: ${a + b}`;\n  for (let k = 0; k < 10; k++) await fetch("/x/" + k);\n  return class extends Object { #p = null; };\n}\n');
  }
  return s.join('');
})();
function __run() {
  var html = hljs.highlight(__code, { language: 'javascript' }).value;
  return html.length + html;
}
