// Writes expected.txt: what Node prints for each seed. Usage: node record.js > expected.txt
const vm = require('vm');
const fs = require('fs');
const source = fs.readFileSync(__dirname + '/programs.js', 'utf8');
process.on('unhandledRejection', () => {});
(async () => {
  const seeds = Number(process.argv[2] || 500);
  for (let seed = 0; seed < seeds; seed++) {
    const context = vm.createContext({});
    vm.runInContext(source, context);
    
    const log = await new Promise(resolve => context.run(seed, resolve));
    console.log(log);
  }
})();
