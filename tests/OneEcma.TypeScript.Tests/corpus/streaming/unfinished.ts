#!/usr/bin/env node
// Literal text of every kind, and a slash in every position that matters: print("</cell>")
import { readFile } from "./fs";

/** Doc comment with ` and ' and " and /re/ inside. */
export class Counter<T extends { id: number } = { id: number }> {
  #total = 0;
  private items: Map<string, Array<T>> = new Map();

  get total(): number { return this.#total / 1; }

  add(item: T, weight = 2): void {
    const half = item.id / weight / 2;
    const half2 = (item.id + 1) / 2; const ratio = [1, 2][0]! / 3;
    if (/^\d+$/.test(String(half))) /x/.exec("a");
    while (half > 100) /[/]/g.test('b'), this.#total++ / 2;
    this.#total += half2 /* inline / comment */ / ratio;
    this.#total /= 1;
    for (const part of /,/[Symbol.split]("a,b")) console.log(part);
  }
}

const quote = 'it\'s </cell> \
still', re = /["'`]\/{2,}/gi, not = !/re/.source, div = 10 / quote.length / 1;
const text = `head ${ quote } middle ${ `inner ${ { a: "}" }.a } tail` } </cell> $ { $$ \` \${ end`;
const arrow = (x: number) => /y/.test(`${x}`) ? x-- / 2 : -x / 2;
function f(a?: string) {
  return /z/.test(a ?? "") || typeof /w/ === "object";
}
{ /block/.test(""); }
/start-of-statement/.test("");
let n = 1.5e+3 / .5 / 1. / 0x1f;
label: { break label; }
switch (n) { case 1: { break; } default: /d/; }
const o = { if: 1, return: 2 }; o.if / o.return; o?.return! / 2;
async function g() { await /a/.exec(""); for await (const x of []) /q/; }
const last = n
/ 2;
