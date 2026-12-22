export async function load<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await fetch(url, init);
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return (await res.json()) as T;
}

export class Queue<T> {
  private items: T[] = [];
  private waiters: Array<(v: T) => void> = [];
  push(v: T): void { const w = this.waiters.shift(); if (w) w(v); else this.items.push(v); }
  async pop(): Promise<T> { return this.items.length ? this.items.shift()! : new Promise<T>(r => this.waiters.push(r)); }
  async *drain(): AsyncGenerator<T, void, undefined> { while (this.items.length) yield this.items.shift() as T; }
}

const sleep = (ms: number) => new Promise<void>(r => setTimeout(r, ms));
await sleep(1);
for await (const x of new Queue<number>().drain()) { console.log(x); }
const results = await Promise.all([1, 2, 3].map(async (n): Promise<number> => n * 2));
