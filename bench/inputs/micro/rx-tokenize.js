// A small lexer in the style of markdown and highlighter tokenizers: anchored patterns tried in turn on the rest of the input.
function run() {
  const rules = [
    ['space', /^(?:[ \t]+|\n+)/], ['comment', /^(?:\/\/[^\n]*|\/\*[\s\S]*?\*\/)/],
    ['string', /^(?:"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*')/], ['number', /^\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/],
    ['keyword', /^(?:const|let|var|function|return|if|else|for|while)\b/], ['name', /^[A-Za-z_$][\w$]*/],
    ['punct', /^(?:===|!==|=>|==|!=|<=|>=|&&|\|\||\+\+|--|[{}()\[\];,.<>+\-*\/%=!?:&|])/],
  ];
  const unit = 'const total = items.reduce((a, b) => a + b.price * 1.5e1, 0); // sum\nif (total >= 10) { label = "big \\"one\\""; } /* done */\n';
  const src = unit.repeat(40);
  const counts = {};
  for (let round = 0; round < 3; round++) {
    let rest = src;
    while (rest.length) {
      let hit = false;
      for (const [kind, re] of rules) {
        const m = re.exec(rest);
        if (m) { counts[kind] = (counts[kind] || 0) + 1; rest = rest.substring(m[0].length); hit = true; break; }
      }
      if (!hit) throw new Error('stuck at ' + rest.slice(0, 20));
    }
  }
  return JSON.stringify(counts);
}
run();
