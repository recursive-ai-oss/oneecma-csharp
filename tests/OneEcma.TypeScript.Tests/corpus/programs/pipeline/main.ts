import { readings, type Reading } from "./source.ts";

function isPresent(r: Reading): r is Reading & { value: number } {
  return r.value !== null;
}

const seen: number[] = [];
for await (const r of readings(8)) {
  if (isPresent(r)) seen.push(r.value satisfies number);
}
console.log(seen.join(" "));

const { Counter } = await import("./counter.ts");
const c = new Counter<string>();
for (const word of "a b a c a b".split(" ")) c.add(word);
console.log([...c.entries()].map(([k, v]) => `${k}=${v}`).join(","));

try {
  c.add("");
} catch (e) {
  console.log((e as Error).message);
}
