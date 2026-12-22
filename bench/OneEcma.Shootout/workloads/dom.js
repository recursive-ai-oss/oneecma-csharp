// A small DOM stand-in: enough of the node tree for UI libraries to render into and patch, plus a queue for timers.
var window = globalThis, self = globalThis;
var navigator = { userAgent: 'bench' };
var __timers = [];
var setTimeout = function (fn) { __timers.push(fn); return __timers.length; };
var clearTimeout = function () {};
function __drain() { while (__timers.length) __timers.shift()(); }

function Node() {}
Node.prototype.parentNode = null;
Node.prototype.firstChild = null;
Node.prototype.lastChild = null;
Node.prototype.nextSibling = null;
Node.prototype.previousSibling = null;
Node.prototype.removeChild = function (child) {
  if (child.parentNode !== this) throw new Error('removeChild: not a child');
  var p = child.previousSibling, n = child.nextSibling;
  if (p) p.nextSibling = n; else this.firstChild = n;
  if (n) n.previousSibling = p; else this.lastChild = p;
  child.parentNode = child.previousSibling = child.nextSibling = null;
  return child;
};
Node.prototype.insertBefore = function (child, ref) {
  if (child.parentNode) child.parentNode.removeChild(child);
  var p = ref ? ref.previousSibling : this.lastChild;
  child.parentNode = this;
  child.previousSibling = p;
  child.nextSibling = ref || null;
  if (p) p.nextSibling = child; else this.firstChild = child;
  if (ref) ref.previousSibling = child; else this.lastChild = child;
  return child;
};
Node.prototype.appendChild = function (child) { return this.insertBefore(child, null); };
Node.prototype.replaceChild = function (child, old) { this.insertBefore(child, old); return this.removeChild(old); };
Node.prototype.remove = function () { if (this.parentNode) this.parentNode.removeChild(this); };
Node.prototype.contains = function (n) { while (n) { if (n === this) return true; n = n.parentNode; } return false; };
Node.prototype.addEventListener = function (type, fn) { (this.__on || (this.__on = {}))[type] = fn; };
Node.prototype.removeEventListener = function (type) { if (this.__on) delete this.__on[type]; };
Object.defineProperty(Node.prototype, 'childNodes', { get: function () { var a = []; for (var c = this.firstChild; c; c = c.nextSibling) a.push(c); return a; } });
Object.defineProperty(Node.prototype, 'textContent', {
  get: function () { if (this.nodeType === 3 || this.nodeType === 8) return this.data; var s = ''; for (var c = this.firstChild; c; c = c.nextSibling) if (c.nodeType !== 8) s += c.textContent; return s; },
  set: function (v) { if (this.nodeType === 3 || this.nodeType === 8) { this.data = String(v); return; } while (this.firstChild) this.removeChild(this.firstChild); if (v !== '' && v != null) this.appendChild(new Text(String(v))); }
});
Object.defineProperty(Node.prototype, 'nodeValue', {
  get: function () { return this.nodeType === 3 || this.nodeType === 8 ? this.data : null; },
  set: function (v) { this.data = String(v); }
});

function Text(data) { this.data = data; this.ownerDocument = document; }
Text.prototype = Object.create(Node.prototype);
Text.prototype.nodeType = 3;
Text.prototype.nodeName = '#text';
function Comment(data) { this.data = data; this.ownerDocument = document; }
Comment.prototype = Object.create(Node.prototype);
Comment.prototype.nodeType = 8;
Comment.prototype.nodeName = '#comment';

function Style() {}
Style.prototype.setProperty = function (k, v) { this[k] = v; };
Style.prototype.removeProperty = function (k) { delete this[k]; };

function Element(tag, ns) {
  this.localName = tag;
  this.nodeName = this.tagName = tag.toUpperCase();
  this.namespaceURI = ns || 'http://www.w3.org/1999/xhtml';
  this.ownerDocument = document;
  this.__attrs = new Map();
  this.style = new Style();
}
Element.prototype = Object.create(Node.prototype);
Element.prototype.constructor = Element;
Element.prototype.nodeType = 1;
Element.prototype.setAttribute = function (k, v) { this.__attrs.set(k, String(v)); };
Element.prototype.setAttributeNS = function (ns, k, v) { this.__attrs.set(k, String(v)); };
Element.prototype.getAttribute = function (k) { return this.__attrs.has(k) ? this.__attrs.get(k) : null; };
Element.prototype.hasAttribute = function (k) { return this.__attrs.has(k); };
Element.prototype.removeAttribute = function (k) { this.__attrs.delete(k); };
Element.prototype.removeAttributeNS = function (ns, k) { this.__attrs.delete(k); };
Element.prototype.focus = function () {};
Object.defineProperty(Element.prototype, 'attributes', { get: function () { var a = []; this.__attrs.forEach(function (value, name) { a.push({ name: name, value: value }); }); return a; } });
Object.defineProperty(Element.prototype, 'className', { get: function () { return this.getAttribute('class') || ''; }, set: function (v) { this.setAttribute('class', v); } });
function HTMLElement() {}
function SVGElement() {}
function HTMLIFrameElement() {}

var document = new Node();
document.nodeType = 9;
document.nodeName = '#document';
document.createElement = function (t) { return new Element(t); };
document.createElementNS = function (ns, t) { return new Element(t, ns); };
document.createTextNode = function (d) { return new Text(String(d)); };
document.createComment = function (d) { return new Comment(String(d)); };
document.querySelector = function () { return null; };
document.documentElement = new Element('html');
document.body = new Element('body');
document.head = new Element('head');
document.documentElement.appendChild(document.head);
document.documentElement.appendChild(document.body);
document.appendChild(document.documentElement);
document.activeElement = document.body;
document.defaultView = window;

function __html(n) {
  if (n.nodeType === 3) return n.data;
  if (n.nodeType === 8) return '';
  var a = '';
  n.__attrs.forEach(function (v, k) { a += ' ' + k + '="' + v + '"'; });
  var st = '';
  for (var k in n.style) if (Object.prototype.hasOwnProperty.call(n.style, k)) st += k + ':' + n.style[k] + ';';
  if (st) a += ' style="' + st + '"';
  var s = '<' + n.localName + a + '>';
  for (var c = n.firstChild; c; c = c.nextSibling) s += __html(c);
  return s + '</' + n.localName + '>';
}
