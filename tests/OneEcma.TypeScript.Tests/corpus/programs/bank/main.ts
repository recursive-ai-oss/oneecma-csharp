import { Account, Insufficient } from "./account.ts";

class Savings extends Account {
  accrue(rate: number): void {
    this.deposit(Math.round(this.balance * rate));
  }
}

const s = new Savings();
s.deposit(200);
s.accrue(0.05);
try {
  s.withdraw(500);
} catch (e) {
  if (e instanceof Insufficient) console.log(e.name, e.message, e.missing);
  else throw e;
}
s.withdraw(10!);
console.log(s.funds, s.history.length, Object.keys(s).join());
const queue = [3, 1, 2].map((n) => new Promise<number>((done) => done(n)));
console.log((await Promise.all(queue)).reduce((a, b) => a * 10 + b));
