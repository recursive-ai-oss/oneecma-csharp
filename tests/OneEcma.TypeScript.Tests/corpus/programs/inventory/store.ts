import type { Item, Result, Stock } from "./types.ts";

export class Store {
  private items: Item[] = [];
  private stock: Stock = new Map();

  add(item: Item, count = 1): this {
    this.items.push(item);
    this.stock.set(item.sku, (this.stock.get(item.sku) ?? 0) + count);
    return this;
  }

  take(sku: string, count: number): Result<number> {
    const have = this.stock.get(sku);
    if (have === undefined) return { ok: false, error: `unknown sku ${sku}` };
    if (have < count) return { ok: false, error: `only ${have} of ${sku}` };
    this.stock.set(sku, have - count);
    return { ok: true, value: have - count };
  }

  total(): number {
    return this.items.reduce((sum, i) => sum + i.price * (this.stock.get(i.sku) ?? 0), 0);
  }

  byTag(): Record<string, string[]> {
    const out: Record<string, string[]> = {};
    for (const { name, tags } of this.items) {
      for (const tag of tags) (out[tag] ??= []).push(name);
    }
    return out;
  }
}
