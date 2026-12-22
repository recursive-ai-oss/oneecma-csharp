namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>The built-in declarations (ES2022 core, no DOM) parsed by the compiler's own parser at universe creation.</summary>
internal static class LibSource
{
    public const string Text = """
        type PropertyKey = string | number | symbol;
        interface PropertyDescriptor { configurable?: boolean; enumerable?: boolean; value?: any; writable?: boolean; get?(): any; set?(v: any): void; }
        interface ThisType<T> {}
        interface TemplateStringsArray extends ReadonlyArray<string> { readonly raw: readonly string[]; }

        interface Symbol { readonly description: string | undefined; toString(): string; valueOf(): symbol; }
        interface SymbolConstructor { (description?: string | number): symbol; readonly iterator: symbol; readonly asyncIterator: symbol; for(key: string): symbol; }
        declare var Symbol: SymbolConstructor;

        interface Object {
          constructor: Function;
          toString(): string;
          toLocaleString(): string;
          valueOf(): Object;
          hasOwnProperty(v: PropertyKey): boolean;
          isPrototypeOf(v: Object): boolean;
          propertyIsEnumerable(v: PropertyKey): boolean;
        }
        interface ObjectConstructor {
          new (value?: any): Object;
          (value?: any): any;
          keys(o: object): string[];
          values<T>(o: { [s: string]: T } | ArrayLike<T>): T[];
          values(o: {}): any[];
          entries<T>(o: { [s: string]: T } | ArrayLike<T>): [string, T][];
          entries(o: {}): [string, any][];
          assign<T extends {}, U>(target: T, source: U): T & U;
          assign<T extends {}, U, V>(target: T, source1: U, source2: V): T & U & V;
          assign(target: object, ...sources: any[]): any;
          freeze<T>(o: T): Readonly<T>;
          fromEntries<T = any>(entries: Iterable<readonly [PropertyKey, T]>): { [k: string]: T };
          getPrototypeOf(o: any): any;
          setPrototypeOf(o: any, proto: object | null): any;
          create(o: object | null): any;
          defineProperty<T>(o: T, p: PropertyKey, attributes: PropertyDescriptor): T;
          getOwnPropertyNames(o: any): string[];
          getOwnPropertyDescriptor(o: any, p: PropertyKey): PropertyDescriptor | undefined;
          is(value1: any, value2: any): boolean;
        }
        declare var Object: ObjectConstructor;

        interface Function {
          apply(this: Function, thisArg: any, argArray?: any): any;
          call(this: Function, thisArg: any, ...argArray: any[]): any;
          bind(this: Function, thisArg: any, ...argArray: any[]): any;
          toString(): string;
          readonly length: number;
          readonly name: string;
          prototype: any;
        }

        interface Boolean { valueOf(): boolean; toString(): string; }
        interface BooleanConstructor { (value?: any): boolean; }
        declare var Boolean: BooleanConstructor;

        interface Number { toString(radix?: number): string; toFixed(fractionDigits?: number): string; toPrecision(precision?: number): string; toExponential(fractionDigits?: number): string; toLocaleString(locales?: string | string[], options?: object): string; valueOf(): number; }
        interface NumberConstructor {
          (value?: any): number;
          readonly MAX_SAFE_INTEGER: number; readonly MIN_SAFE_INTEGER: number; readonly EPSILON: number; readonly MAX_VALUE: number; readonly MIN_VALUE: number;
          readonly NaN: number; readonly POSITIVE_INFINITY: number; readonly NEGATIVE_INFINITY: number;
          isFinite(number: unknown): boolean; isInteger(number: unknown): boolean; isNaN(number: unknown): boolean; isSafeInteger(number: unknown): boolean;
          parseFloat(string: string): number; parseInt(string: string, radix?: number): number;
        }
        declare var Number: NumberConstructor;

        interface BigInt { toString(radix?: number): string; valueOf(): bigint; }
        interface BigIntConstructor { (value: bigint | boolean | number | string): bigint; }
        declare var BigInt: BigIntConstructor;

        interface String {
          readonly length: number;
          charAt(pos: number): string; charCodeAt(index: number): number; codePointAt(pos: number): number | undefined;
          concat(...strings: string[]): string;
          includes(searchString: string, position?: number): boolean;
          endsWith(searchString: string, endPosition?: number): boolean;
          startsWith(searchString: string, position?: number): boolean;
          indexOf(searchString: string, position?: number): number;
          lastIndexOf(searchString: string, position?: number): number;
          localeCompare(that: string): number;
          match(regexp: string | RegExp): RegExpMatchArray | null;
          matchAll(regexp: RegExp): IterableIterator<RegExpMatchArray>;
          normalize(form?: string): string;
          padEnd(maxLength: number, fillString?: string): string;
          padStart(maxLength: number, fillString?: string): string;
          repeat(count: number): string;
          replace(searchValue: string | RegExp, replaceValue: string): string;
          replace(searchValue: string | RegExp, replacer: (substring: string, ...args: any[]) => string): string;
          replaceAll(searchValue: string | RegExp, replaceValue: string): string;
          replaceAll(searchValue: string | RegExp, replacer: (substring: string, ...args: any[]) => string): string;
          search(regexp: string | RegExp): number;
          slice(start?: number, end?: number): string;
          split(separator: string | RegExp, limit?: number): string[];
          substring(start: number, end?: number): string;
          substr(from: number, length?: number): string;
          toLowerCase(): string; toUpperCase(): string; toLocaleLowerCase(): string; toLocaleUpperCase(): string;
          trim(): string; trimStart(): string; trimEnd(): string;
          at(index: number): string | undefined;
          toString(): string; valueOf(): string;
          [Symbol.iterator](): IterableIterator<string>;
          readonly [index: number]: string;
        }
        interface StringConstructor { (value?: any): string; fromCharCode(...codes: number[]): string; fromCodePoint(...codePoints: number[]): string; raw(template: TemplateStringsArray, ...substitutions: any[]): string; }
        declare var String: StringConstructor;

        interface RegExpMatchArray extends Array<string> { index?: number; input?: string; groups?: { [key: string]: string }; }
        interface RegExpExecArray extends Array<string> { index: number; input: string; groups?: { [key: string]: string }; }
        interface RegExp {
          exec(string: string): RegExpExecArray | null; test(string: string): boolean;
          readonly source: string; readonly flags: string; readonly global: boolean; readonly ignoreCase: boolean; readonly multiline: boolean; lastIndex: number;
        }
        interface RegExpConstructor { new (pattern: RegExp | string, flags?: string): RegExp; (pattern: RegExp | string, flags?: string): RegExp; }
        declare var RegExp: RegExpConstructor;

        interface Error { name: string; message: string; stack?: string; cause?: unknown; }
        interface ErrorConstructor { new (message?: string, options?: { cause?: unknown }): Error; (message?: string, options?: { cause?: unknown }): Error; readonly prototype: Error; }
        declare var Error: ErrorConstructor;
        interface TypeError extends Error {}
        interface TypeErrorConstructor { new (message?: string): TypeError; (message?: string): TypeError; }
        declare var TypeError: TypeErrorConstructor;
        interface RangeError extends Error {}
        interface RangeErrorConstructor { new (message?: string): RangeError; (message?: string): RangeError; }
        declare var RangeError: RangeErrorConstructor;
        interface SyntaxError extends Error {}
        interface SyntaxErrorConstructor { new (message?: string): SyntaxError; (message?: string): SyntaxError; }
        declare var SyntaxError: SyntaxErrorConstructor;
        interface ReferenceError extends Error {}
        interface ReferenceErrorConstructor { new (message?: string): ReferenceError; (message?: string): ReferenceError; }
        declare var ReferenceError: ReferenceErrorConstructor;

        interface Math {
          readonly E: number; readonly LN10: number; readonly LN2: number; readonly LOG10E: number; readonly LOG2E: number; readonly PI: number; readonly SQRT1_2: number; readonly SQRT2: number;
          abs(x: number): number; acos(x: number): number; asin(x: number): number; atan(x: number): number; atan2(y: number, x: number): number; ceil(x: number): number; cos(x: number): number;
          exp(x: number): number; floor(x: number): number; imul(x: number, y: number): number; log(x: number): number; log10(x: number): number; log2(x: number): number; max(...values: number[]): number; min(...values: number[]): number;
          pow(x: number, y: number): number; random(): number; round(x: number): number; sign(x: number): number; sin(x: number): number; sqrt(x: number): number; tan(x: number): number; trunc(x: number): number; cbrt(x: number): number; hypot(...values: number[]): number;
        }
        declare var Math: Math;

        interface JSON {
          parse(text: string, reviver?: (this: any, key: string, value: any) => any): any;
          stringify(value: any, replacer?: ((this: any, key: string, value: any) => any) | (number | string)[] | null, space?: string | number): string;
        }
        declare var JSON: JSON;

        interface Date {
          getTime(): number; getFullYear(): number; getMonth(): number; getDate(): number; getDay(): number; getHours(): number; getMinutes(): number; getSeconds(): number; getMilliseconds(): number;
          getUTCFullYear(): number; getUTCMonth(): number; getUTCDate(): number; getUTCDay(): number; getUTCHours(): number; getUTCMinutes(): number; getUTCSeconds(): number;
          setTime(time: number): number; toISOString(): string; toJSON(key?: any): string; toString(): string; toDateString(): string; toLocaleDateString(locales?: string, options?: object): string; toLocaleTimeString(locales?: string, options?: object): string; toLocaleString(locales?: string, options?: object): string; valueOf(): number;
        }
        interface DateConstructor { new (): Date; new (value: number | string | Date): Date; new (year: number, monthIndex: number, date?: number, hours?: number, minutes?: number, seconds?: number, ms?: number): Date; (): string; now(): number; parse(s: string): number; UTC(year: number, monthIndex?: number, date?: number, hours?: number, minutes?: number, seconds?: number, ms?: number): number; }
        declare var Date: DateConstructor;

        interface ConcatArray<T> { readonly length: number; readonly [n: number]: T; join(separator?: string): string; slice(start?: number, end?: number): T[]; }
        interface ArrayLike<T> { readonly length: number; readonly [n: number]: T; }
        interface Array<T> {
          length: number;
          toString(): string;
          pop(): T | undefined;
          push(...items: T[]): number;
          concat(...items: (T | ConcatArray<T>)[]): T[];
          join(separator?: string): string;
          reverse(): T[];
          shift(): T | undefined;
          slice(start?: number, end?: number): T[];
          sort(compareFn?: (a: T, b: T) => number): this;
          splice(start: number, deleteCount?: number): T[];
          splice(start: number, deleteCount: number, ...items: T[]): T[];
          unshift(...items: T[]): number;
          indexOf(searchElement: T, fromIndex?: number): number;
          lastIndexOf(searchElement: T, fromIndex?: number): number;
          every(predicate: (value: T, index: number, array: T[]) => unknown): boolean;
          some(predicate: (value: T, index: number, array: T[]) => unknown): boolean;
          forEach(callbackfn: (value: T, index: number, array: T[]) => void): void;
          map<U>(callbackfn: (value: T, index: number, array: T[]) => U): U[];
          filter<S extends T>(predicate: (value: T, index: number, array: T[]) => value is S): S[];
          filter(predicate: (value: T, index: number, array: T[]) => unknown): T[];
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: T[]) => T): T;
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: T[]) => T, initialValue: T): T;
          reduce<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: T[]) => U, initialValue: U): U;
          reduceRight(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: T[]) => T): T;
          reduceRight<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: T[]) => U, initialValue: U): U;
          find<S extends T>(predicate: (value: T, index: number, obj: T[]) => value is S): S | undefined;
          find(predicate: (value: T, index: number, obj: T[]) => unknown): T | undefined;
          findIndex(predicate: (value: T, index: number, obj: T[]) => unknown): number;
          findLast(predicate: (value: T, index: number, obj: T[]) => unknown): T | undefined;
          findLastIndex(predicate: (value: T, index: number, obj: T[]) => unknown): number;
          fill(value: T, start?: number, end?: number): this;
          includes(searchElement: T, fromIndex?: number): boolean;
          flat(depth?: number): unknown[];
          flatMap<U>(callback: (value: T, index: number, array: T[]) => U | ReadonlyArray<U>): U[];
          at(index: number): T | undefined;
          entries(): IterableIterator<[number, T]>;
          keys(): IterableIterator<number>;
          values(): IterableIterator<T>;
          [Symbol.iterator](): IterableIterator<T>;
          [n: number]: T;
        }
        interface ReadonlyArray<T> {
          readonly length: number;
          toString(): string;
          concat(...items: (T | ConcatArray<T>)[]): T[];
          join(separator?: string): string;
          slice(start?: number, end?: number): T[];
          indexOf(searchElement: T, fromIndex?: number): number;
          lastIndexOf(searchElement: T, fromIndex?: number): number;
          every(predicate: (value: T, index: number, array: readonly T[]) => unknown): boolean;
          some(predicate: (value: T, index: number, array: readonly T[]) => unknown): boolean;
          forEach(callbackfn: (value: T, index: number, array: readonly T[]) => void): void;
          map<U>(callbackfn: (value: T, index: number, array: readonly T[]) => U): U[];
          filter<S extends T>(predicate: (value: T, index: number, array: readonly T[]) => value is S): S[];
          filter(predicate: (value: T, index: number, array: readonly T[]) => unknown): T[];
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T): T;
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T, initialValue: T): T;
          reduce<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: readonly T[]) => U, initialValue: U): U;
          find<S extends T>(predicate: (value: T, index: number, obj: readonly T[]) => value is S): S | undefined;
          find(predicate: (value: T, index: number, obj: readonly T[]) => unknown): T | undefined;
          findIndex(predicate: (value: T, index: number, obj: readonly T[]) => unknown): number;
          includes(searchElement: T, fromIndex?: number): boolean;
          flatMap<U>(callback: (value: T, index: number, array: readonly T[]) => U | ReadonlyArray<U>): U[];
          at(index: number): T | undefined;
          entries(): IterableIterator<[number, T]>;
          keys(): IterableIterator<number>;
          values(): IterableIterator<T>;
          [Symbol.iterator](): IterableIterator<T>;
          readonly [n: number]: T;
        }
        interface ArrayConstructor {
          new (arrayLength?: number): any[];
          new <T>(...items: T[]): T[];
          (arrayLength?: number): any[];
          <T>(...items: T[]): T[];
          isArray(arg: any): arg is any[];
          from<T>(arrayLike: ArrayLike<T> | Iterable<T>): T[];
          from<T, U>(arrayLike: ArrayLike<T> | Iterable<T>, mapfn: (v: T, k: number) => U): U[];
          of<T>(...items: T[]): T[];
        }
        declare var Array: ArrayConstructor;

        interface IteratorYieldResult<TYield> { done?: false; value: TYield; }
        interface IteratorReturnResult<TReturn> { done: true; value: TReturn; }
        type IteratorResult<T, TReturn = any> = IteratorYieldResult<T> | IteratorReturnResult<TReturn>;
        interface Iterator<T, TReturn = any, TNext = undefined> { next(value?: TNext): IteratorResult<T, TReturn>; return?(value?: TReturn): IteratorResult<T, TReturn>; throw?(e?: any): IteratorResult<T, TReturn>; }
        interface Iterable<T> { [Symbol.iterator](): Iterator<T>; }
        interface IterableIterator<T> extends Iterator<T> { [Symbol.iterator](): IterableIterator<T>; }
        interface Generator<T = unknown, TReturn = any, TNext = unknown> extends Iterator<T, TReturn, TNext> { next(value?: TNext): IteratorResult<T, TReturn>; return(value: TReturn): IteratorResult<T, TReturn>; throw(e: any): IteratorResult<T, TReturn>; [Symbol.iterator](): Generator<T, TReturn, TNext>; }
        interface AsyncIterator<T, TReturn = any, TNext = undefined> { next(value?: TNext): Promise<IteratorResult<T, TReturn>>; return?(value?: TReturn): Promise<IteratorResult<T, TReturn>>; }
        interface AsyncIterable<T> { [Symbol.asyncIterator](): AsyncIterator<T>; }
        interface AsyncIterableIterator<T> extends AsyncIterator<T> { [Symbol.asyncIterator](): AsyncIterableIterator<T>; }
        interface AsyncGenerator<T = unknown, TReturn = any, TNext = unknown> extends AsyncIterator<T, TReturn, TNext> { next(value?: TNext): Promise<IteratorResult<T, TReturn>>; return(value: TReturn): Promise<IteratorResult<T, TReturn>>; [Symbol.asyncIterator](): AsyncGenerator<T, TReturn, TNext>; }

        interface PromiseLike<T> {
          then<TResult1 = T, TResult2 = never>(onfulfilled?: ((value: T) => TResult1 | PromiseLike<TResult1>) | null, onrejected?: ((reason: any) => TResult2 | PromiseLike<TResult2>) | null): PromiseLike<TResult1 | TResult2>;
        }
        interface Promise<T> {
          then<TResult1 = T, TResult2 = never>(onfulfilled?: ((value: T) => TResult1 | PromiseLike<TResult1>) | null, onrejected?: ((reason: any) => TResult2 | PromiseLike<TResult2>) | null): Promise<TResult1 | TResult2>;
          catch<TResult = never>(onrejected?: ((reason: any) => TResult | PromiseLike<TResult>) | null): Promise<T | TResult>;
          finally(onfinally?: (() => void) | null): Promise<T>;
        }
        interface PromiseSettledResult<T> { status: "fulfilled" | "rejected"; value?: T; reason?: any; }
        interface PromiseConstructor {
          new <T>(executor: (resolve: (value: T | PromiseLike<T>) => void, reject: (reason?: any) => void) => void): Promise<T>;
          all<T extends readonly unknown[] | []>(values: T): Promise<{ -readonly [P in keyof T]: Awaited<T[P]> }>;
          race<T extends readonly unknown[] | []>(values: T): Promise<Awaited<T[number]>>;
          allSettled<T extends readonly unknown[] | []>(values: T): Promise<{ -readonly [P in keyof T]: PromiseSettledResult<Awaited<T[P]>> }>;
          any<T extends readonly unknown[] | []>(values: T): Promise<Awaited<T[number]>>;
          resolve(): Promise<void>;
          resolve<T>(value: T | PromiseLike<T>): Promise<Awaited<T>>;
          reject<T = never>(reason?: any): Promise<T>;
        }
        declare var Promise: PromiseConstructor;

        interface ArrayBuffer { readonly byteLength: number; slice(begin?: number, end?: number): ArrayBuffer; }
        interface ArrayBufferConstructor { new (byteLength: number): ArrayBuffer; }
        declare var ArrayBuffer: ArrayBufferConstructor;
        /** Bytes. C# modules pass a C# byte[] as a Uint8Array. */
        interface Uint8Array {
          readonly length: number; readonly byteLength: number; readonly byteOffset: number; readonly buffer: ArrayBuffer;
          [index: number]: number;
          fill(value: number, start?: number, end?: number): this;
          set(array: ArrayLike<number>, offset?: number): void;
          slice(start?: number, end?: number): Uint8Array;
          subarray(begin?: number, end?: number): Uint8Array;
          indexOf(searchElement: number, fromIndex?: number): number;
          forEach(callbackfn: (value: number, index: number, array: Uint8Array) => void): void;
          map(callbackfn: (value: number, index: number, array: Uint8Array) => number): Uint8Array;
          join(separator?: string): string;
          [Symbol.iterator](): IterableIterator<number>;
        }
        interface Uint8ArrayConstructor {
          new (length: number): Uint8Array;
          new (array: ArrayLike<number> | Iterable<number>): Uint8Array;
          new (buffer: ArrayBuffer, byteOffset?: number, length?: number): Uint8Array;
          from(arrayLike: ArrayLike<number> | Iterable<number>): Uint8Array;
          of(...items: number[]): Uint8Array;
        }
        declare var Uint8Array: Uint8ArrayConstructor;
        interface Map<K, V> {
          clear(): void; delete(key: K): boolean; forEach(callbackfn: (value: V, key: K, map: Map<K, V>) => void): void; get(key: K): V | undefined; has(key: K): boolean; set(key: K, value: V): this; readonly size: number;
          entries(): IterableIterator<[K, V]>; keys(): IterableIterator<K>; values(): IterableIterator<V>; [Symbol.iterator](): IterableIterator<[K, V]>;
        }
        interface ReadonlyMap<K, V> {
          forEach(callbackfn: (value: V, key: K, map: ReadonlyMap<K, V>) => void): void; get(key: K): V | undefined; has(key: K): boolean; readonly size: number;
          entries(): IterableIterator<[K, V]>; keys(): IterableIterator<K>; values(): IterableIterator<V>; [Symbol.iterator](): IterableIterator<[K, V]>;
        }
        interface MapConstructor { new (): Map<any, any>; new <K, V>(entries?: readonly (readonly [K, V])[] | Iterable<readonly [K, V]> | null): Map<K, V>; }
        declare var Map: MapConstructor;
        interface Set<T> {
          add(value: T): this; clear(): void; delete(value: T): boolean; forEach(callbackfn: (value: T, value2: T, set: Set<T>) => void): void; has(value: T): boolean; readonly size: number;
          entries(): IterableIterator<[T, T]>; keys(): IterableIterator<T>; values(): IterableIterator<T>; [Symbol.iterator](): IterableIterator<T>;
        }
        interface ReadonlySet<T> {
          forEach(callbackfn: (value: T, value2: T, set: ReadonlySet<T>) => void): void; has(value: T): boolean; readonly size: number;
          entries(): IterableIterator<[T, T]>; keys(): IterableIterator<T>; values(): IterableIterator<T>; [Symbol.iterator](): IterableIterator<T>;
        }
        interface SetConstructor { new <T = any>(values?: readonly T[] | Iterable<T> | null): Set<T>; }
        declare var Set: SetConstructor;
        interface WeakMap<K extends object, V> { delete(key: K): boolean; get(key: K): V | undefined; has(key: K): boolean; set(key: K, value: V): this; }
        interface WeakMapConstructor { new <K extends object = object, V = any>(entries?: readonly (readonly [K, V])[] | null): WeakMap<K, V>; }
        declare var WeakMap: WeakMapConstructor;
        interface WeakSet<T extends object> { add(value: T): this; delete(value: T): boolean; has(value: T): boolean; }
        interface WeakSetConstructor { new <T extends object = object>(values?: readonly T[] | null): WeakSet<T>; }
        declare var WeakSet: WeakSetConstructor;


        interface Console { log(...data: any[]): void; error(...data: any[]): void; warn(...data: any[]): void; info(...data: any[]): void; debug(...data: any[]): void; table(data: any): void; dir(item: any): void; assert(condition?: boolean, ...data: any[]): void; }
        declare var console: Console;
        declare var undefined: undefined;
        declare var NaN: number;
        declare var Infinity: number;
        declare function parseInt(string: string, radix?: number): number;
        declare function parseFloat(string: string): number;
        declare function isNaN(number: number): boolean;
        declare function isFinite(number: number): boolean;
        declare function encodeURIComponent(uriComponent: string | number | boolean): string;
        declare function decodeURIComponent(encodedURIComponent: string): string;
        declare function setTimeout(handler: (...args: any[]) => void, timeout?: number, ...args: any[]): number;
        declare function clearTimeout(id: number | undefined): void;
        declare function setInterval(handler: (...args: any[]) => void, timeout?: number, ...args: any[]): number;
        declare function clearInterval(id: number | undefined): void;
        declare function queueMicrotask(callback: () => void): void;
        declare function structuredClone<T>(value: T): T;

        interface DecoratorContext { readonly kind: string; readonly name: string | symbol | undefined; readonly static?: boolean; readonly private?: boolean; metadata?: object; addInitializer?(initializer: () => void): void; }
        type Partial<T> = { [P in keyof T]?: T[P] };
        type Required<T> = { [P in keyof T]-?: T[P] };
        type Readonly<T> = { readonly [P in keyof T]: T[P] };
        type Pick<T, K extends keyof T> = { [P in K]: T[P] };
        type Record<K extends keyof any, T> = { [P in K]: T };
        type Exclude<T, U> = T extends U ? never : T;
        type Extract<T, U> = T extends U ? T : never;
        type Omit<T, K extends keyof any> = Pick<T, Exclude<keyof T, K>>;
        type NonNullable<T> = T extends null | undefined ? never : T;
        type ReturnType<T extends (...args: any) => any> = intrinsic;
        type Parameters<T extends (...args: any) => any> = intrinsic;
        type InstanceType<T extends abstract new (...args: any) => any> = intrinsic;
        type ConstructorParameters<T extends abstract new (...args: any) => any> = intrinsic;
        type Awaited<T> = intrinsic;
        type Uppercase<S extends string> = intrinsic;
        type Lowercase<S extends string> = intrinsic;
        type Capitalize<S extends string> = intrinsic;
        type Uncapitalize<S extends string> = intrinsic;
        """;
}
