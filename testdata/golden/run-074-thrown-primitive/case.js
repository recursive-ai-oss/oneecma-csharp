function parse(line) {
  if (!line.includes('=')) {
    throw 'bad line: ' + line;
  }
  return line.split('=');
}
['a=1', 'b'].map(parse);
