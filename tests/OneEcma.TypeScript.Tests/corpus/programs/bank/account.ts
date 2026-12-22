export class Insufficient extends Error {
  readonly missing: number;
  constructor(missing: number) {
    super(`insufficient funds: ${missing} short`);
    this.name = "Insufficient";
    this.missing = missing;
  }
}

export class Account {
  protected balance = 0;
  history: { kind: "in" | "out"; amount: number }[] = [];
  note?: string;

  get funds(): number {
    return this.balance;
  }

  deposit(amount: number): void {
    this.balance += amount;
    this.history.push({ kind: "in", amount });
  }

  withdraw(amount: number): void {
    if (amount > this.balance) throw new Insufficient(amount - this.balance);
    this.balance -= amount;
    this.history.push({ kind: "out", amount });
  }
}
