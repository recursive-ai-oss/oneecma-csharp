// A stand-in for the browser globals that page scripts touch while they load. Enough to get through a top-level run, not a DOM.
var window = globalThis, self = globalThis, top = globalThis, parent = globalThis, frames = globalThis;
var console = { log: function () {}, info: function () {}, warn: function () {}, error: function () {}, debug: function () {}, trace: function () {}, group: function () {}, groupEnd: function () {}, time: function () {}, timeEnd: function () {}, assert: function () {} };
var __noop = function () {};
var __timers = [];
var setTimeout = function (fn) { __timers.push(fn); return __timers.length; };
var setInterval = function () { return 1; };
var clearTimeout = __noop, clearInterval = __noop;
var requestAnimationFrame = setTimeout, cancelAnimationFrame = __noop, requestIdleCallback = setTimeout;
var queueMicrotask = function (fn) { Promise.resolve().then(fn); };
var addEventListener = __noop, removeEventListener = __noop, dispatchEvent = function () { return true; };
var location = { href: 'https://example.com/', protocol: 'https:', host: 'example.com', hostname: 'example.com', port: '', pathname: '/', search: '', hash: '', origin: 'https://example.com', reload: __noop, assign: __noop, replace: __noop, toString: function () { return this.href; } };
var navigator = { userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36', language: 'en-US', languages: ['en-US'], platform: 'Linux x86_64', vendor: '', onLine: true, cookieEnabled: true, hardwareConcurrency: 4, maxTouchPoints: 0, sendBeacon: function () { return true; } };
var history = { length: 1, state: null, pushState: __noop, replaceState: __noop, back: __noop };
var screen = { width: 1280, height: 800, availWidth: 1280, availHeight: 800, colorDepth: 24 };
var innerWidth = 1280, innerHeight = 800, devicePixelRatio = 1, scrollX = 0, scrollY = 0, pageXOffset = 0, pageYOffset = 0;
function __storage() { var m = new Map(); return { getItem: function (k) { return m.has(k) ? m.get(k) : null; }, setItem: function (k, v) { m.set(k, String(v)); }, removeItem: function (k) { m.delete(k); }, clear: function () { m.clear(); }, key: function () { return null; }, get length() { return m.size; } }; }
var localStorage = __storage(), sessionStorage = __storage();
var matchMedia = function (q) { return { matches: false, media: q, addListener: __noop, removeListener: __noop, addEventListener: __noop, removeEventListener: __noop }; };
var getComputedStyle = function () { return { getPropertyValue: function () { return ''; } }; };
var performance = { now: function () { return Date.now(); }, timing: { navigationStart: 0 }, mark: __noop, measure: __noop, getEntriesByType: function () { return []; }, getEntriesByName: function () { return []; }, clearMarks: __noop, clearMeasures: __noop, timeOrigin: 0 };
function __Observer() {}
__Observer.prototype.observe = __noop; __Observer.prototype.disconnect = __noop; __Observer.prototype.unobserve = __noop; __Observer.prototype.takeRecords = function () { return []; };
var MutationObserver = __Observer, ResizeObserver = __Observer, IntersectionObserver = __Observer, PerformanceObserver = __Observer;
function Event(type, init) { this.type = type; Object.assign(this, init); }
function CustomEvent(type, init) { Event.call(this, type, init); }
function EventTarget() {}
EventTarget.prototype.addEventListener = __noop; EventTarget.prototype.removeEventListener = __noop; EventTarget.prototype.dispatchEvent = function () { return true; };
function Node() {}
Node.prototype = Object.create(EventTarget.prototype);
function Element() {}
Element.prototype = Object.create(Node.prototype);
function HTMLElement() {}
HTMLElement.prototype = Object.create(Element.prototype);
function Document() {}
function Window() {}
function SVGElement() {}
function HTMLIFrameElement() {}
function XMLHttpRequest() {}
XMLHttpRequest.prototype.open = __noop; XMLHttpRequest.prototype.send = __noop; XMLHttpRequest.prototype.setRequestHeader = __noop; XMLHttpRequest.prototype.addEventListener = __noop;
function DOMParser() {}
DOMParser.prototype.parseFromString = function () { return document; };
// Assigned, not declared: a script's `var` would make the global non-configurable, and pages redefine it.
globalThis.fetch = function () { return new Promise(__noop); };
function __element(tag) {
  var e = Object.create(HTMLElement.prototype);
  e.nodeType = 1; e.tagName = e.nodeName = String(tag).toUpperCase(); e.localName = String(tag); e.style = { setProperty: __noop, removeProperty: __noop, getPropertyValue: function () { return ''; } };
  e.childNodes = []; e.children = []; e.firstChild = null; e.lastChild = null; e.parentNode = null; e.ownerDocument = globalThis.document; e.dataset = {};
  e.classList = { add: __noop, remove: __noop, contains: function () { return false; }, toggle: __noop };
  e.setAttribute = __noop; e.getAttribute = function () { return null; }; e.removeAttribute = __noop; e.hasAttribute = function () { return false; };
  e.appendChild = function (c) { return c; }; e.insertBefore = function (c) { return c; }; e.removeChild = function (c) { return c; }; e.replaceChild = function (c) { return c; };
  e.querySelector = function () { return null; }; e.querySelectorAll = function () { return []; }; e.getElementsByTagName = function () { return []; };
  e.getBoundingClientRect = function () { return { top: 0, left: 0, width: 0, height: 0, right: 0, bottom: 0, x: 0, y: 0 }; };
  e.getContext = function () { return null; }; e.cloneNode = function () { return __element(tag); }; e.focus = __noop; e.remove = __noop; e.contains = function () { return false; };
  return e;
}
var document = Object.create(Document.prototype);
document.nodeType = 9; document.readyState = 'loading'; document.cookie = ''; document.referrer = ''; document.title = ''; document.visibilityState = 'visible'; document.hidden = false;
document.addEventListener = __noop; document.removeEventListener = __noop; document.dispatchEvent = function () { return true; };
document.createElement = __element; document.createElementNS = function (ns, t) { return __element(t); };
document.createTextNode = function (t) { return { nodeType: 3, data: String(t) }; }; document.createComment = document.createTextNode;
document.createDocumentFragment = function () { return __element('fragment'); };
document.createEvent = function () { return { initEvent: __noop, initCustomEvent: __noop }; };
document.getElementById = function () { return null; }; document.querySelector = function () { return null; }; document.querySelectorAll = function () { return []; };
document.documentElement = __element('html'); document.head = __element('head'); document.body = __element('body');
document.getElementsByTagName = function (t) { return [__element(t)]; }; document.getElementsByClassName = function () { return []; };
document.defaultView = globalThis; document.currentScript = null; document.location = location;
document.implementation = { createHTMLDocument: function () { return document; } };
// Host APIs that Node has and a bare engine does not.
var TextEncoder = globalThis.TextEncoder || function () { this.encode = function (s) { s = String(s || ''); var a = new Uint8Array(s.length); for (var i = 0; i < s.length; i++) a[i] = s.charCodeAt(i); return a; }; };
var TextDecoder = globalThis.TextDecoder || function () { this.decode = function (a) { var s = ''; a = a ? new Uint8Array(a.buffer || a) : []; for (var i = 0; i < a.length; i++) s += String.fromCharCode(a[i]); return s; }; };
var URLSearchParams = globalThis.URLSearchParams || function () { this.get = function () { return null; }; this.has = function () { return false; }; this.forEach = __noop; this.set = __noop; this.append = __noop; this.toString = function () { return ''; }; };
var URL = globalThis.URL || function (u) { this.href = String(u); this.protocol = 'https:'; this.host = this.hostname = 'example.com'; this.pathname = '/'; this.search = this.hash = ''; this.origin = 'https://example.com'; this.searchParams = new URLSearchParams(); this.toString = function () { return this.href; }; };
if (!URL.createObjectURL) URL.createObjectURL = function () { return 'blob:x'; };
var AbortController = globalThis.AbortController || function () { this.signal = { aborted: false, addEventListener: __noop, removeEventListener: __noop }; this.abort = __noop; };
var Blob = globalThis.Blob || function () {};
var atob = globalThis.atob || function (s) { return ''; };
var btoa = globalThis.btoa || function (s) { return ''; };
var structuredClone = globalThis.structuredClone || function (v) { return v; };
var crypto = globalThis.crypto || { getRandomValues: function (a) { return a; }, randomUUID: function () { return '00000000-0000-4000-8000-000000000000'; } };
