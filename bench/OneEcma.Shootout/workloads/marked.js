// A long document with every common construct, rendered to HTML.
var __doc = (function () {
  var s = [];
  for (var i = 0; i < 150; i++) {
    s.push('## Section ' + i + '\n\nSome *emphasis*, **strong text**, `code ' + i + '` and a [link](https://example.com/' + i + ' "title").\n');
    s.push('- item one\n- item two with <span>html</span>\n  1. nested\n  2. list\n\n> quoted line\n> and another\n');
    s.push('| a | b |\n|---|--:|\n| ' + i + ' | ' + (i * 3) + ' |\n\n```js\nconst x = ' + i + ';\n```\n');
  }
  return s.join('\n');
})();
function __run() {
  var html = marked.parse(__doc);
  return html.length + html;
}
