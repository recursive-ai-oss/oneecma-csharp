// A server render: a full page and a fragment. The component tree is loaded before this file.
function __run() {
  var page = renderPage();
  var fragment = ReactDOMServer.renderToStaticMarkup(React.createElement(Table, { items: makeItems(40) }));
  return page + '\n' + fragment;
}
