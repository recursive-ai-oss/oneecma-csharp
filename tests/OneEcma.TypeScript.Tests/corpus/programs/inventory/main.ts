import { Store } from "./store.ts";
import type { Item } from "./types.ts";

const pen: Item = { sku: "P1", name: "pen", price: 1.5, tags: ["office"] };
const mug: Item = { sku: "MUG", name: "mug", price: 8, tags: ["office", "kitchen"] };

const store = new Store().add(pen, 10).add(mug, 3);
const orders: [string, number][] = [["P1", 4], ["MUG", 5], ["X9", 1]];
for (const [sku, n] of orders) {
  const r = store.take(sku, n);
  console.log(r.ok ? `left ${r.value}` : r.error);
}
console.log(store.total().toFixed(2));
console.log(JSON.stringify(store.byTag()));
