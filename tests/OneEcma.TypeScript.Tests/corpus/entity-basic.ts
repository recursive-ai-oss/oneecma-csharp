import { Entity, EntityMap, transient, topic } from "./model";
import type { Library } from "./library";
import Default, * as ns from "./other";

/** Manages a set of libraries. */
export class OpenSource extends Entity implements Reviewable<string> {
  /** Maximum simultaneous library build streams. */
  maxConcurrentStreams = 3;

  policy = new OssPolicy();
  libraries = new EntityMap<Library>();

  @transient
  private buildTimers = new Map<string, number>();

  static #count = 0;
  readonly tag!: string;

  constructor(private readonly name: string, public size: number = 2, protected extra?: boolean) {
    super();
  }

  get freeStreams(): number {
    return this.maxConcurrentStreams - this.activeBuilds.length;
  }

  set freeStreams(v: number) { this.maxConcurrentStreams = v; }

  get activeBuilds(): Library[] {
    return this.libraries.values().filter(lib => lib.building);
  }

  /** Starts a build. */
  @topic(StreamPolicyDoc)
  startBuild(lib: Library): void {
    if (this.freeStreams <= 0) throw new Error("No free build streams");
    lib.beginBuild();
  }

  async *gen<T extends object = {}>(x: T): AsyncGenerator<T> { yield x; }
  static { OpenSource.#count++; }
  [key: string]: any;
}

export interface Reviewable<T> extends Base, Other<T> {
  readonly id: string;
  review?(x: T): Promise<void>;
  (a: number): string;
  new (a: number): Reviewable<T>;
  [k: string]: unknown;
  get foo(): number;
}

/** A status. */
export type Status = "on" | "off" | 1 | -1 | true | null;
export type Fn<A extends any[], R = void> = (...args: A) => R;
type Pair<T> = [first: T, second?: T, ...rest: T[]];
type Cond<T> = T extends string ? "s" : T extends number ? "n" : never;
type Mapped<T> = { readonly [K in keyof T]?: T[K] };
type Mapped2<T> = { -readonly [K in keyof T]-?: T[K] };
export enum Color { Red, Green = 5, Blue = Green + 1, S = "s" }
const enum E2 { A = 1 }
declare const VERSION: string;
declare function foo(x: number): void;

export function id<T>(x: T): T { return x; }
export default async function main(): Promise<void> {
  const a = (b as any as string)!.length;
  const c = <number>(<any>a);
  const d = { x: 1, y: [1, 2, 3] } satisfies Record<string, unknown>;
  let { p, q: [r, ...s], ...rest } = d as any;
  const f = async <T,>(x: T): Promise<T> => x;
  const g = (x?: number): x is number => x !== undefined;
  const h = a?.b?.[0]?.(1) ?? 5;
  const t = tag`hello ${a} and ${b + 1}`;
  for (const k of [1, 2]) { console.log(k); }
  for (let i = 0, j = 1; i < 10; i++, j--) {}
  for (const k in { a: 1 }) {}
  label: while (true) { break label; }
  switch (a) { case 1: break; default: break; }
  try { throw new Error("x"); } catch (e) { } finally { }
  const re = /ab+c/gi.test("x") ? a / 2 / 3 : 1;
  x ||= 1; y &&= 2; z ??= 3; w **= 2; v >>>= 1;
  const big = 10n ** 2n + 0xFFn;
  class Local<T> { value!: T; }
  new Foo<string>(1);
  new Foo;
  f<string>("a");
  if (a < b && c > (d)) {}
  return;
}
export { id as ident, type Status as S2 };
export * from "./x";
export * as y from "./y";
export type { Fn };
const v = import.meta.url;
const m = await import("./z.js");
