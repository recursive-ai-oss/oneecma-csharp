namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Buffers, the typed arrays (one template for all of them), DataView and Atomics.</summary>
internal static partial class LibSource
{
    /// <summary>A part of the library that is parsed when a program first names something in it, so that others do not pay for it.</summary>
    public sealed record Part(string[] Names, string Source);

    public static IReadOnlyList<Part> LazyParts { get; } =
    [
        new(["ArrayBuffer", "ArrayBufferConstructor", "SharedArrayBuffer", "SharedArrayBufferConstructor", "ArrayBufferLike", "ArrayBufferView",
            "DataView", "DataViewConstructor", "IntegerTypedArray", "BigIntTypedArray", "Atomics"], Buffers),
        .. ((string[])["Int8", "Uint8", "Uint8Clamped", "Int16", "Uint16", "Int32", "Uint32", "Float16", "Float32", "Float64", "BigInt64", "BigUint64"]).Select(TypedArrayPart),
    ];

    private static Part TypedArrayPart(string kind)
    {
        string name = kind + "Array";
        string element = kind.StartsWith("Big", StringComparison.Ordinal) ? "bigint" : "number";
        string text = TypedArray.Replace("$N", name, StringComparison.Ordinal).Replace("$E", element, StringComparison.Ordinal);
        return new([name, name + "Constructor"], name == "Uint8Array" ? text + Base64 : text);
    }

    private const string Buffers = """
        interface ArrayBuffer {
          readonly byteLength: number; readonly maxByteLength: number; readonly resizable: boolean; readonly detached: boolean;
          slice(begin?: number, end?: number): ArrayBuffer;
          resize(newLength?: number): void;
          transfer(newByteLength?: number): ArrayBuffer;
          transferToFixedLength(newByteLength?: number): ArrayBuffer;
          readonly [Symbol.toStringTag]: string;
        }
        interface ArrayBufferConstructor {
          new (byteLength: number, options?: { maxByteLength?: number }): ArrayBuffer;
          readonly prototype: ArrayBuffer;
          readonly [Symbol.species]: ArrayBufferConstructor;
          isView(arg: any): arg is ArrayBufferView;
        }
        declare var ArrayBuffer: ArrayBufferConstructor;
        interface SharedArrayBuffer {
          readonly byteLength: number; readonly growable: boolean; readonly maxByteLength: number;
          slice(begin?: number, end?: number): SharedArrayBuffer;
          grow(newLength?: number): void;
          readonly [Symbol.toStringTag]: string;
        }
        interface SharedArrayBufferConstructor {
          new (byteLength?: number, options?: { maxByteLength?: number }): SharedArrayBuffer;
          readonly prototype: SharedArrayBuffer;
          readonly [Symbol.species]: SharedArrayBufferConstructor;
        }
        declare var SharedArrayBuffer: SharedArrayBufferConstructor;
        type ArrayBufferLike = ArrayBuffer | SharedArrayBuffer;
        interface ArrayBufferView { readonly buffer: ArrayBufferLike; readonly byteLength: number; readonly byteOffset: number; }

        interface DataView extends ArrayBufferView {
          getInt8(byteOffset: number): number; getUint8(byteOffset: number): number;
          getInt16(byteOffset: number, littleEndian?: boolean): number; getUint16(byteOffset: number, littleEndian?: boolean): number;
          getInt32(byteOffset: number, littleEndian?: boolean): number; getUint32(byteOffset: number, littleEndian?: boolean): number;
          getFloat16(byteOffset: number, littleEndian?: boolean): number; getFloat32(byteOffset: number, littleEndian?: boolean): number;
          getFloat64(byteOffset: number, littleEndian?: boolean): number;
          getBigInt64(byteOffset: number, littleEndian?: boolean): bigint; getBigUint64(byteOffset: number, littleEndian?: boolean): bigint;
          setInt8(byteOffset: number, value: number): void; setUint8(byteOffset: number, value: number): void;
          setInt16(byteOffset: number, value: number, littleEndian?: boolean): void; setUint16(byteOffset: number, value: number, littleEndian?: boolean): void;
          setInt32(byteOffset: number, value: number, littleEndian?: boolean): void; setUint32(byteOffset: number, value: number, littleEndian?: boolean): void;
          setFloat16(byteOffset: number, value: number, littleEndian?: boolean): void; setFloat32(byteOffset: number, value: number, littleEndian?: boolean): void;
          setFloat64(byteOffset: number, value: number, littleEndian?: boolean): void;
          setBigInt64(byteOffset: number, value: bigint, littleEndian?: boolean): void; setBigUint64(byteOffset: number, value: bigint, littleEndian?: boolean): void;
          readonly [Symbol.toStringTag]: string;
        }
        interface DataViewConstructor { new (buffer: ArrayBufferLike, byteOffset?: number, byteLength?: number): DataView; readonly prototype: DataView; }
        declare var DataView: DataViewConstructor;

        type IntegerTypedArray = Int8Array | Uint8Array | Int16Array | Uint16Array | Int32Array | Uint32Array;
        type BigIntTypedArray = BigInt64Array | BigUint64Array;
        interface Atomics {
          add(typedArray: IntegerTypedArray, index: number, value: number): number;
          add(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          sub(typedArray: IntegerTypedArray, index: number, value: number): number;
          sub(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          and(typedArray: IntegerTypedArray, index: number, value: number): number;
          and(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          or(typedArray: IntegerTypedArray, index: number, value: number): number;
          or(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          xor(typedArray: IntegerTypedArray, index: number, value: number): number;
          xor(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          exchange(typedArray: IntegerTypedArray, index: number, value: number): number;
          exchange(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          compareExchange(typedArray: IntegerTypedArray, index: number, expectedValue: number, replacementValue: number): number;
          compareExchange(typedArray: BigIntTypedArray, index: number, expectedValue: bigint, replacementValue: bigint): bigint;
          load(typedArray: IntegerTypedArray, index: number): number;
          load(typedArray: BigIntTypedArray, index: number): bigint;
          store(typedArray: IntegerTypedArray, index: number, value: number): number;
          store(typedArray: BigIntTypedArray, index: number, value: bigint): bigint;
          isLockFree(size: number): boolean;
          pause(iterationNumber?: number): void;
          wait(typedArray: Int32Array, index: number, value: number, timeout?: number): "ok" | "not-equal" | "timed-out";
          wait(typedArray: BigInt64Array, index: number, value: bigint, timeout?: number): "ok" | "not-equal" | "timed-out";
          waitAsync(typedArray: Int32Array, index: number, value: number, timeout?: number): { async: false; value: "not-equal" | "timed-out" } | { async: true; value: Promise<"ok" | "timed-out"> };
          waitAsync(typedArray: BigInt64Array, index: number, value: bigint, timeout?: number): { async: false; value: "not-equal" | "timed-out" } | { async: true; value: Promise<"ok" | "timed-out"> };
          notify(typedArray: Int32Array | BigInt64Array, index: number, count?: number): number;
          readonly [Symbol.toStringTag]: string;
        }
        declare var Atomics: Atomics;

        """;

    // $N is the array's name, $E its element type.
    private const string TypedArray = """
        interface $N<TArrayBuffer extends ArrayBufferLike = ArrayBufferLike> extends ArrayBufferView {
          // first, so that comparing two different typed arrays fails at once
          readonly [Symbol.toStringTag]: "$N";
          readonly BYTES_PER_ELEMENT: number;
          readonly buffer: TArrayBuffer;
          readonly length: number;
          [index: number]: $E;
          at(index: number): $E | undefined;
          copyWithin(target: number, start: number, end?: number): this;
          entries(): ArrayIterator<[number, $E]>;
          every(predicate: (value: $E, index: number, array: this) => unknown, thisArg?: any): boolean;
          fill(value: $E, start?: number, end?: number): this;
          filter(predicate: (value: $E, index: number, array: this) => any, thisArg?: any): $N<ArrayBuffer>;
          find(predicate: (value: $E, index: number, obj: this) => unknown, thisArg?: any): $E | undefined;
          findIndex(predicate: (value: $E, index: number, obj: this) => unknown, thisArg?: any): number;
          findLast(predicate: (value: $E, index: number, obj: this) => unknown, thisArg?: any): $E | undefined;
          findLastIndex(predicate: (value: $E, index: number, obj: this) => unknown, thisArg?: any): number;
          forEach(callbackfn: (value: $E, index: number, array: this) => void, thisArg?: any): void;
          includes(searchElement: $E, fromIndex?: number): boolean;
          indexOf(searchElement: $E, fromIndex?: number): number;
          join(separator?: string): string;
          keys(): ArrayIterator<number>;
          lastIndexOf(searchElement: $E, fromIndex?: number): number;
          map(callbackfn: (value: $E, index: number, array: this) => $E, thisArg?: any): $N<ArrayBuffer>;
          reduce(callbackfn: (previousValue: $E, currentValue: $E, currentIndex: number, array: this) => $E): $E;
          reduce<U>(callbackfn: (previousValue: U, currentValue: $E, currentIndex: number, array: this) => U, initialValue: U): U;
          reduceRight(callbackfn: (previousValue: $E, currentValue: $E, currentIndex: number, array: this) => $E): $E;
          reduceRight<U>(callbackfn: (previousValue: U, currentValue: $E, currentIndex: number, array: this) => U, initialValue: U): U;
          reverse(): this;
          set(array: ArrayLike<$E>, offset?: number): void;
          slice(start?: number, end?: number): $N<ArrayBuffer>;
          some(predicate: (value: $E, index: number, array: this) => unknown, thisArg?: any): boolean;
          sort(compareFn?: (a: $E, b: $E) => number): this;
          subarray(begin?: number, end?: number): $N<TArrayBuffer>;
          toLocaleString(locales?: Intl.LocalesArgument, options?: object): string;
          toReversed(): $N<ArrayBuffer>;
          toSorted(compareFn?: (a: $E, b: $E) => number): $N<ArrayBuffer>;
          toString(): string;
          values(): ArrayIterator<$E>;
          with(index: number, value: $E): $N<ArrayBuffer>;
          [Symbol.iterator](): ArrayIterator<$E>;
        }
        interface $NConstructor {
          new (): $N<ArrayBuffer>;
          new (length: number): $N<ArrayBuffer>;
          new (array: ArrayLike<$E> | Iterable<$E>): $N<ArrayBuffer>;
          new <TArrayBuffer extends ArrayBufferLike = ArrayBufferLike>(buffer: TArrayBuffer, byteOffset?: number, length?: number): $N<TArrayBuffer>;
          readonly prototype: $N;
          readonly BYTES_PER_ELEMENT: number;
          readonly [Symbol.species]: $NConstructor;
          from(arrayLike: ArrayLike<$E> | Iterable<$E>): $N<ArrayBuffer>;
          from<T>(arrayLike: ArrayLike<T> | Iterable<T>, mapfn: (v: T, k: number) => $E, thisArg?: any): $N<ArrayBuffer>;
          of(...items: $E[]): $N<ArrayBuffer>;
        }
        declare var $N: $NConstructor;

        """;

    private const string Base64 = """
        interface Uint8Array<TArrayBuffer> {
          toBase64(options?: { alphabet?: "base64" | "base64url"; omitPadding?: boolean }): string;
          toHex(): string;
          setFromBase64(string: string, options?: { alphabet?: "base64" | "base64url"; lastChunkHandling?: "loose" | "strict" | "stop-before-partial" }): { read: number; written: number };
          setFromHex(string: string): { read: number; written: number };
        }
        interface Uint8ArrayConstructor {
          fromBase64(string: string, options?: { alphabet?: "base64" | "base64url"; lastChunkHandling?: "loose" | "strict" | "stop-before-partial" }): Uint8Array<ArrayBuffer>;
          fromHex(string: string): Uint8Array<ArrayBuffer>;
        }

        """;
}
