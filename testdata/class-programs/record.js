// Writes expected.txt: a hash of what Node gives for each seed. Usage: node record.js > expected.txt
// node record.js <seed> prints that program's output.
const vm = require('vm');
const crypto = require('crypto');
const source = require('fs').readFileSync(__dirname + '/programs.js', 'utf8');
const run = seed => {
  const context = vm.createContext({});
  vm.runInContext(source, context);
  return String(vm.runInContext(`eval(program(${seed}))`, context));
};
if (process.argv[2]) console.log(run(Number(process.argv[2])));
else for (let seed = 0; seed < 600; seed++) console.log(crypto.createHash('sha256').update(run(seed)).digest('hex').slice(0, 16));
