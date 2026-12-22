// Searching a large text for sparse matches: literals, classes and alternations.
function run() {
  let text = 'the quick brown fox jumps over the lazy dog and keeps running through the forest '.repeat(1200);
  text += 'ERROR 42: something at http://example.com/x and WARNING 7 #ff00aa ';
  let n = 0;
  for (let i = 0; i < 6; i++) {
    for (const re of [/ERROR (\d+)/g, /https?:\/\/[^\s]+/g, /#[0-9a-f]{6}\b/g, /\d+/g, /WARNING|FATAL|PANIC/g, /[A-Z]{4,}/g, /\bforest\b/g, /(\w+)@(\w+)/g])
      for (const m of text.matchAll(re)) n += m.index % 1000 + m[0].length;
  }
  return String(n);
}
run();
