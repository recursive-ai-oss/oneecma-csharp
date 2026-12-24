namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Arrays, iteration, promises and the keyed collections.</summary>
internal static partial class LibSource
{
    private const string Collections = """
        interface ConcatArray<T> { readonly length: number; readonly [n: number]: T; join(separator?: string): string; slice(start?: number, end?: number): T[]; }
        interface ArrayLike<T> { readonly length: number; readonly [n: number]: T; }
        // the second alias distributes on its own, for a T that only became a union once it was filled in
        type ElementOfArray<T> = T extends ReadonlyArray<any> ? T[number] : never;
        type FlattenOnce<T> = T extends ReadonlyArray<any> ? ElementOfArray<T> : T;
        interface Array<T> {
          length: number;
          toString(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: object): string;
          pop(): T | undefined;
          push(...items: T[]): number;
          concat(...items: ConcatArray<T>[]): T[];
          concat(...items: (T | ConcatArray<T>)[]): T[];
          copyWithin(target: number, start: number, end?: number): this;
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
          every<S extends T>(predicate: (value: T, index: number, array: T[]) => value is S): this is S[];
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
          reduceRight(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: T[]) => T, initialValue: T): T;
          reduceRight<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: T[]) => U, initialValue: U): U;
          find<S extends T>(predicate: (value: T, index: number, obj: T[]) => value is S): S | undefined;
          find(predicate: (value: T, index: number, obj: T[]) => unknown): T | undefined;
          findIndex(predicate: (value: T, index: number, obj: T[]) => unknown): number;
          findLast<S extends T>(predicate: (value: T, index: number, obj: T[]) => value is S): S | undefined;
          findLast(predicate: (value: T, index: number, obj: T[]) => unknown): T | undefined;
          findLastIndex(predicate: (value: T, index: number, obj: T[]) => unknown): number;
          fill(value: T, start?: number, end?: number): this;
          includes(searchElement: T, fromIndex?: number): boolean;
          flat(depth?: 1): FlattenOnce<T>[];
          flat(depth: 2): FlattenOnce<FlattenOnce<T>>[];
          flat(depth: number): any[];
          flatMap<U>(callback: (value: T, index: number, array: T[]) => U | ReadonlyArray<U>): U[];
          at(index: number): T | undefined;
          toReversed(): T[];
          toSorted(compareFn?: (a: T, b: T) => number): T[];
          toSpliced(start: number, deleteCount?: number): T[];
          toSpliced(start: number, deleteCount: number, ...items: T[]): T[];
          with(index: number, value: T): T[];
          entries(): ArrayIterator<[number, T]>;
          keys(): ArrayIterator<number>;
          values(): ArrayIterator<T>;
          [Symbol.iterator](): ArrayIterator<T>;
          readonly [Symbol.unscopables]: { [key: string]: boolean | undefined };
          [n: number]: T;
        }
        interface ReadonlyArray<T> {
          readonly length: number;
          toString(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: object): string;
          concat(...items: ConcatArray<T>[]): T[];
          concat(...items: (T | ConcatArray<T>)[]): T[];
          join(separator?: string): string;
          slice(start?: number, end?: number): T[];
          indexOf(searchElement: T, fromIndex?: number): number;
          lastIndexOf(searchElement: T, fromIndex?: number): number;
          every<S extends T>(predicate: (value: T, index: number, array: readonly T[]) => value is S): this is readonly S[];
          every(predicate: (value: T, index: number, array: readonly T[]) => unknown): boolean;
          some(predicate: (value: T, index: number, array: readonly T[]) => unknown): boolean;
          forEach(callbackfn: (value: T, index: number, array: readonly T[]) => void): void;
          map<U>(callbackfn: (value: T, index: number, array: readonly T[]) => U): U[];
          filter<S extends T>(predicate: (value: T, index: number, array: readonly T[]) => value is S): S[];
          filter(predicate: (value: T, index: number, array: readonly T[]) => unknown): T[];
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T): T;
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T, initialValue: T): T;
          reduce<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: readonly T[]) => U, initialValue: U): U;
          reduceRight(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T): T;
          reduceRight(callbackfn: (previousValue: T, currentValue: T, currentIndex: number, array: readonly T[]) => T, initialValue: T): T;
          reduceRight<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number, array: readonly T[]) => U, initialValue: U): U;
          find<S extends T>(predicate: (value: T, index: number, obj: readonly T[]) => value is S): S | undefined;
          find(predicate: (value: T, index: number, obj: readonly T[]) => unknown): T | undefined;
          findIndex(predicate: (value: T, index: number, obj: readonly T[]) => unknown): number;
          findLast<S extends T>(predicate: (value: T, index: number, obj: readonly T[]) => value is S): S | undefined;
          findLast(predicate: (value: T, index: number, obj: readonly T[]) => unknown): T | undefined;
          findLastIndex(predicate: (value: T, index: number, obj: readonly T[]) => unknown): number;
          includes(searchElement: T, fromIndex?: number): boolean;
          flat(depth?: 1): FlattenOnce<T>[];
          flat(depth: 2): FlattenOnce<FlattenOnce<T>>[];
          flat(depth: number): any[];
          flatMap<U>(callback: (value: T, index: number, array: readonly T[]) => U | ReadonlyArray<U>): U[];
          at(index: number): T | undefined;
          toReversed(): T[];
          toSorted(compareFn?: (a: T, b: T) => number): T[];
          toSpliced(start: number, deleteCount?: number): T[];
          toSpliced(start: number, deleteCount: number, ...items: T[]): T[];
          with(index: number, value: T): T[];
          entries(): ArrayIterator<[number, T]>;
          keys(): ArrayIterator<number>;
          values(): ArrayIterator<T>;
          [Symbol.iterator](): ArrayIterator<T>;
          readonly [n: number]: T;
        }
        interface ArrayConstructor {
          new (arrayLength?: number): any[];
          new <T>(arrayLength: number): T[];
          new <T>(...items: T[]): T[];
          (arrayLength?: number): any[];
          <T>(arrayLength: number): T[];
          <T>(...items: T[]): T[];
          readonly prototype: any[];
          readonly [Symbol.species]: ArrayConstructor;
          isArray(arg: any): arg is any[];
          from<T>(arrayLike: ArrayLike<T> | Iterable<T>): T[];
          from<T, U>(arrayLike: ArrayLike<T> | Iterable<T>, mapfn: (v: T, k: number) => U, thisArg?: any): U[];
          fromAsync<T>(items: AsyncIterable<T> | Iterable<T | PromiseLike<T>> | ArrayLike<T | PromiseLike<T>>): Promise<T[]>;
          fromAsync<T, U>(items: AsyncIterable<T> | Iterable<T> | ArrayLike<T>, mapfn: (value: Awaited<T>, index: number) => U, thisArg?: any): Promise<Awaited<U>[]>;
          of<T>(...items: T[]): T[];
        }
        declare var Array: ArrayConstructor;

        interface IteratorYieldResult<TYield> { done?: false; value: TYield; }
        interface IteratorReturnResult<TReturn> { done: true; value: TReturn; }
        type IteratorResult<T, TReturn = any> = IteratorYieldResult<T> | IteratorReturnResult<TReturn>;
        interface Iterator<T, TReturn = any, TNext = undefined> { next(value?: TNext): IteratorResult<T, TReturn>; return?(value?: TReturn): IteratorResult<T, TReturn>; throw?(e?: any): IteratorResult<T, TReturn>; }
        interface Iterable<T, TReturn = any, TNext = any> { [Symbol.iterator](): Iterator<T, TReturn, TNext>; }
        interface IterableIterator<T, TReturn = any, TNext = any> extends Iterator<T, TReturn, TNext> { [Symbol.iterator](): IterableIterator<T, TReturn, TNext>; }
        interface IteratorObject<T, TReturn = unknown, TNext = unknown> extends Iterator<T, TReturn, TNext> {
          [Symbol.iterator](): IteratorObject<T, TReturn, TNext>;
          [Symbol.dispose](): void;
          readonly [Symbol.toStringTag]: string;
          map<U>(callbackfn: (value: T, index: number) => U): IteratorObject<U, undefined, unknown>;
          filter<S extends T>(predicate: (value: T, index: number) => value is S): IteratorObject<S, undefined, unknown>;
          filter(predicate: (value: T, index: number) => unknown): IteratorObject<T, undefined, unknown>;
          take(limit: number): IteratorObject<T, undefined, unknown>;
          drop(count: number): IteratorObject<T, undefined, unknown>;
          flatMap<U>(callback: (value: T, index: number) => Iterator<U, unknown, undefined> | Iterable<U, unknown, undefined>): IteratorObject<U, undefined, unknown>;
          chunks(size: number): IteratorObject<T[], undefined, unknown>;
          windows(size: number, undersized?: "only-full" | "allow-partial"): IteratorObject<T[], undefined, unknown>;
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number) => T): T;
          reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number) => T, initialValue: T): T;
          reduce<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number) => U, initialValue: U): U;
          toArray(): T[];
          forEach(callbackfn: (value: T, index: number) => void): void;
          some(predicate: (value: T, index: number) => unknown): boolean;
          every(predicate: (value: T, index: number) => unknown): boolean;
          find<S extends T>(predicate: (value: T, index: number) => value is S): S | undefined;
          find(predicate: (value: T, index: number) => unknown): T | undefined;
          includes(searchElement: T, skippedElements?: number): boolean;
          join(separator?: string): string;
        }
        interface IteratorConstructor {
          new <T, TReturn = undefined, TNext = unknown>(): IteratorObject<T, TReturn, TNext>;
          readonly prototype: IteratorObject<any, any, any>;
          from<T>(value: Iterator<T, unknown, undefined> | Iterable<T, unknown, undefined>): IteratorObject<T, undefined, unknown>;
          concat<T>(...items: Iterable<T>[]): IteratorObject<T, undefined, unknown>;
          zip<T>(iterables: Iterable<Iterable<T>>, options?: { mode?: "shortest" | "longest" | "strict"; padding?: Iterable<any> }): IteratorObject<T[], undefined, unknown>;
          zipKeyed<T>(iterables: T, options?: { mode?: "shortest" | "longest" | "strict"; padding?: object }): IteratorObject<any, undefined, unknown>;
        }
        declare var Iterator: IteratorConstructor;
        interface ArrayIterator<T> extends IteratorObject<T, undefined, unknown> { [Symbol.iterator](): ArrayIterator<T>; }
        interface MapIterator<T> extends IteratorObject<T, undefined, unknown> { [Symbol.iterator](): MapIterator<T>; }
        interface SetIterator<T> extends IteratorObject<T, undefined, unknown> { [Symbol.iterator](): SetIterator<T>; }
        interface StringIterator<T> extends IteratorObject<T, undefined, unknown> { [Symbol.iterator](): StringIterator<T>; }
        interface RegExpStringIterator<T> extends IteratorObject<T, undefined, unknown> { [Symbol.iterator](): RegExpStringIterator<T>; }
        interface Generator<T = unknown, TReturn = any, TNext = unknown> extends IteratorObject<T, TReturn, TNext> {
          next(value?: TNext): IteratorResult<T, TReturn>; return(value: TReturn): IteratorResult<T, TReturn>; throw(e: any): IteratorResult<T, TReturn>;
          [Symbol.iterator](): Generator<T, TReturn, TNext>;
        }
        interface AsyncIterator<T, TReturn = any, TNext = undefined> { next(value?: TNext): Promise<IteratorResult<T, TReturn>>; return?(value?: TReturn): Promise<IteratorResult<T, TReturn>>; throw?(e?: any): Promise<IteratorResult<T, TReturn>>; }
        interface AsyncIterable<T, TReturn = any, TNext = any> { [Symbol.asyncIterator](): AsyncIterator<T, TReturn, TNext>; }
        interface AsyncIterableIterator<T, TReturn = any, TNext = any> extends AsyncIterator<T, TReturn, TNext> { [Symbol.asyncIterator](): AsyncIterableIterator<T, TReturn, TNext>; }
        interface AsyncIteratorObject<T, TReturn = unknown, TNext = unknown> extends AsyncIterator<T, TReturn, TNext> {
          [Symbol.asyncIterator](): AsyncIteratorObject<T, TReturn, TNext>;
          [Symbol.asyncDispose](): PromiseLike<void>;
        }
        interface AsyncGenerator<T = unknown, TReturn = any, TNext = unknown> extends AsyncIteratorObject<T, TReturn, TNext> {
          next(value?: TNext): Promise<IteratorResult<T, TReturn>>; return(value: TReturn): Promise<IteratorResult<T, TReturn>>; throw(e: any): Promise<IteratorResult<T, TReturn>>;
          [Symbol.asyncIterator](): AsyncGenerator<T, TReturn, TNext>;
          readonly [Symbol.toStringTag]: string;
        }

        interface PromiseLike<T> {
          then<TResult1 = T, TResult2 = never>(onfulfilled?: ((value: T) => TResult1 | PromiseLike<TResult1>) | null, onrejected?: ((reason: any) => TResult2 | PromiseLike<TResult2>) | null): PromiseLike<TResult1 | TResult2>;
        }
        interface Promise<T> {
          then<TResult1 = T, TResult2 = never>(onfulfilled?: ((value: T) => TResult1 | PromiseLike<TResult1>) | null, onrejected?: ((reason: any) => TResult2 | PromiseLike<TResult2>) | null): Promise<TResult1 | TResult2>;
          catch<TResult = never>(onrejected?: ((reason: any) => TResult | PromiseLike<TResult>) | null): Promise<T | TResult>;
          finally(onfinally?: (() => void) | null): Promise<T>;
          readonly [Symbol.toStringTag]: string;
        }
        interface PromiseFulfilledResult<T> { status: "fulfilled"; value: T; }
        interface PromiseRejectedResult { status: "rejected"; reason: any; }
        type PromiseSettledResult<T> = PromiseFulfilledResult<T> | PromiseRejectedResult;
        interface PromiseWithResolvers<T> { promise: Promise<T>; resolve: (value: T | PromiseLike<T>) => void; reject: (reason?: any) => void; }
        interface PromiseConstructor {
          new <T>(executor: (resolve: (value: T | PromiseLike<T>) => void, reject: (reason?: any) => void) => void): Promise<T>;
          readonly prototype: Promise<any>;
          readonly [Symbol.species]: PromiseConstructor;
          all<T extends readonly unknown[] | []>(values: T): Promise<{ -readonly [P in keyof T]: Awaited<T[P]> }>;
          all<T>(values: Iterable<T | PromiseLike<T>>): Promise<Awaited<T>[]>;
          race<T extends readonly unknown[] | []>(values: T): Promise<Awaited<T[number]>>;
          race<T>(values: Iterable<T | PromiseLike<T>>): Promise<Awaited<T>>;
          allSettled<T extends readonly unknown[] | []>(values: T): Promise<{ -readonly [P in keyof T]: PromiseSettledResult<Awaited<T[P]>> }>;
          allSettled<T>(values: Iterable<T | PromiseLike<T>>): Promise<PromiseSettledResult<Awaited<T>>[]>;
          any<T extends readonly unknown[] | []>(values: T): Promise<Awaited<T[number]>>;
          any<T>(values: Iterable<T | PromiseLike<T>>): Promise<Awaited<T>>;
          resolve(): Promise<void>;
          resolve<T>(value: T | PromiseLike<T>): Promise<Awaited<T>>;
          reject<T = never>(reason?: any): Promise<T>;
          try<T, U extends unknown[]>(callbackFn: (...args: U) => T | PromiseLike<T>, ...args: U): Promise<Awaited<T>>;
          withResolvers<T>(): PromiseWithResolvers<T>;
        }
        declare var Promise: PromiseConstructor;
        type PromiseConstructorLike = new <T>(
          executor: (resolve: (value: T | PromiseLike<T>) => void, reject: (reason?: any) => void) => void) => PromiseLike<T>;

        interface ReadonlySetLike<T> { keys(): Iterator<T>; has(value: T): boolean; readonly size: number; }
        interface Map<K, V> {
          clear(): void; delete(key: K): boolean; forEach(callbackfn: (value: V, key: K, map: Map<K, V>) => void, thisArg?: any): void; get(key: K): V | undefined; has(key: K): boolean; set(key: K, value: V): this; readonly size: number;
          getOrInsert(key: K, defaultValue: V): V;
          getOrInsertComputed(key: K, callback: (key: K) => V): V;
          entries(): MapIterator<[K, V]>; keys(): MapIterator<K>; values(): MapIterator<V>; [Symbol.iterator](): MapIterator<[K, V]>;
          readonly [Symbol.toStringTag]: string;
        }
        interface ReadonlyMap<K, V> {
          forEach(callbackfn: (value: V, key: K, map: ReadonlyMap<K, V>) => void, thisArg?: any): void; get(key: K): V | undefined; has(key: K): boolean; readonly size: number;
          entries(): MapIterator<[K, V]>; keys(): MapIterator<K>; values(): MapIterator<V>; [Symbol.iterator](): MapIterator<[K, V]>;
        }
        interface MapConstructor {
          new (): Map<any, any>;
          new <K, V>(entries?: readonly (readonly [K, V])[] | Iterable<readonly [K, V]> | null): Map<K, V>;
          readonly prototype: Map<any, any>;
          readonly [Symbol.species]: MapConstructor;
          groupBy<K, T>(items: Iterable<T>, keySelector: (item: T, index: number) => K): Map<K, T[]>;
        }
        declare var Map: MapConstructor;
        interface Set<T> {
          add(value: T): this; clear(): void; delete(value: T): boolean; forEach(callbackfn: (value: T, value2: T, set: Set<T>) => void, thisArg?: any): void; has(value: T): boolean; readonly size: number;
          union<U>(other: ReadonlySetLike<U>): Set<T | U>;
          intersection<U>(other: ReadonlySetLike<U>): Set<T & U>;
          difference<U>(other: ReadonlySetLike<U>): Set<T>;
          symmetricDifference<U>(other: ReadonlySetLike<U>): Set<T | U>;
          isSubsetOf(other: ReadonlySetLike<unknown>): boolean;
          isSupersetOf(other: ReadonlySetLike<unknown>): boolean;
          isDisjointFrom(other: ReadonlySetLike<unknown>): boolean;
          entries(): SetIterator<[T, T]>; keys(): SetIterator<T>; values(): SetIterator<T>; [Symbol.iterator](): SetIterator<T>;
          readonly [Symbol.toStringTag]: string;
        }
        interface ReadonlySet<T> {
          forEach(callbackfn: (value: T, value2: T, set: ReadonlySet<T>) => void, thisArg?: any): void; has(value: T): boolean; readonly size: number;
          union<U>(other: ReadonlySetLike<U>): Set<T | U>;
          intersection<U>(other: ReadonlySetLike<U>): Set<T & U>;
          difference<U>(other: ReadonlySetLike<U>): Set<T>;
          symmetricDifference<U>(other: ReadonlySetLike<U>): Set<T | U>;
          isSubsetOf(other: ReadonlySetLike<unknown>): boolean;
          isSupersetOf(other: ReadonlySetLike<unknown>): boolean;
          isDisjointFrom(other: ReadonlySetLike<unknown>): boolean;
          entries(): SetIterator<[T, T]>; keys(): SetIterator<T>; values(): SetIterator<T>; [Symbol.iterator](): SetIterator<T>;
        }
        interface SetConstructor {
          new <T = any>(values?: readonly T[] | Iterable<T> | null): Set<T>;
          readonly prototype: Set<any>;
          readonly [Symbol.species]: SetConstructor;
        }
        declare var Set: SetConstructor;
        type WeakKey = object | symbol;
        interface WeakMap<K extends WeakKey, V> {
          delete(key: K): boolean; get(key: K): V | undefined; has(key: K): boolean; set(key: K, value: V): this;
          getOrInsert(key: K, defaultValue: V): V;
          getOrInsertComputed(key: K, callback: (key: K) => V): V;
          readonly [Symbol.toStringTag]: string;
        }
        interface WeakMapConstructor { new <K extends WeakKey = WeakKey, V = any>(entries?: readonly (readonly [K, V])[] | Iterable<readonly [K, V]> | null): WeakMap<K, V>; readonly prototype: WeakMap<WeakKey, any>; }
        declare var WeakMap: WeakMapConstructor;
        interface WeakSet<T extends WeakKey> { add(value: T): this; delete(value: T): boolean; has(value: T): boolean; readonly [Symbol.toStringTag]: string; }
        interface WeakSetConstructor { new <T extends WeakKey = WeakKey>(values?: readonly T[] | Iterable<T> | null): WeakSet<T>; readonly prototype: WeakSet<WeakKey>; }
        declare var WeakSet: WeakSetConstructor;
        interface WeakRef<T extends WeakKey> { deref(): T | undefined; readonly [Symbol.toStringTag]: string; }
        interface WeakRefConstructor { new <T extends WeakKey>(target: T): WeakRef<T>; readonly prototype: WeakRef<WeakKey>; }
        declare var WeakRef: WeakRefConstructor;
        interface FinalizationRegistry<T> {
          register(target: WeakKey, heldValue: T, unregisterToken?: WeakKey): void;
          unregister(unregisterToken: WeakKey): boolean;
          readonly [Symbol.toStringTag]: string;
        }
        interface FinalizationRegistryConstructor { new <T>(cleanupCallback: (heldValue: T) => void): FinalizationRegistry<T>; readonly prototype: FinalizationRegistry<any>; }
        declare var FinalizationRegistry: FinalizationRegistryConstructor;

        interface Disposable { [Symbol.dispose](): void; }
        interface AsyncDisposable { [Symbol.asyncDispose](): PromiseLike<void>; }
        interface DisposableStack {
          readonly disposed: boolean;
          dispose(): void;
          use<T extends Disposable | null | undefined>(value: T): T;
          adopt<T>(value: T, onDispose: (value: T) => void): T;
          defer(onDispose: () => void): void;
          move(): DisposableStack;
          [Symbol.dispose](): void;
          readonly [Symbol.toStringTag]: string;
        }
        interface DisposableStackConstructor { new (): DisposableStack; readonly prototype: DisposableStack; }
        declare var DisposableStack: DisposableStackConstructor;
        interface AsyncDisposableStack {
          readonly disposed: boolean;
          disposeAsync(): Promise<void>;
          use<T extends AsyncDisposable | Disposable | null | undefined>(value: T): T;
          adopt<T>(value: T, onDisposeAsync: (value: T) => PromiseLike<void> | void): T;
          defer(onDisposeAsync: () => PromiseLike<void> | void): void;
          move(): AsyncDisposableStack;
          [Symbol.asyncDispose](): Promise<void>;
          readonly [Symbol.toStringTag]: string;
        }
        interface AsyncDisposableStackConstructor { new (): AsyncDisposableStack; readonly prototype: AsyncDisposableStack; }
        declare var AsyncDisposableStack: AsyncDisposableStackConstructor;

        """;
}
