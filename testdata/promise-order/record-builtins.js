// Writes builtins.txt: what Node prints for each case of builtins.js. Usage: node record-builtins.js > builtins.txt
const vm = require('vm');
const source = require('fs').readFileSync(__dirname + '/builtins.js', 'utf8');
process.on('unhandledRejection', () => {});
(async () => {
  const names = vm.runInNewContext(source + ';names');
  for (const name of names) {
    const context = vm.createContext({});
    vm.runInContext(source, context);
    console.log(await new Promise(resolve => context.run(name, resolve)));
  }
})();
