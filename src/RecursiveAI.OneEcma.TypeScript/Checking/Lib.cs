namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// The built-in declarations of the language, written from ECMA-262 and parsed by the front-end's own parser when a universe is
/// created. What the engine provides is declared here and nothing else: a test compares the two. <c>Intl</c> and <c>Temporal</c>,
/// the buffers and each typed array are parsed on first use, and the things only a host can provide are separate sets (see <see cref="HostApiSet"/>).
/// </summary>
internal static partial class LibSource
{
    /// <summary>Everything every module sees.</summary>
    public static string Text => Language + Collections + Utilities;

    private const string Language = """
        type PropertyKey = string | number | symbol;
        interface PropertyDescriptor { configurable?: boolean; enumerable?: boolean; value?: any; writable?: boolean; get?(): any; set?(v: any): void; }
        interface PropertyDescriptorMap { [key: PropertyKey]: PropertyDescriptor; }
        interface TypedPropertyDescriptor<T> { enumerable?: boolean; configurable?: boolean; writable?: boolean; value?: T; get?: () => T; set?: (value: T) => void; }
        interface ThisType<T> {}
        interface TemplateStringsArray extends ReadonlyArray<string> { readonly raw: readonly string[]; }

        interface Symbol {
          readonly description: string | undefined;
          toString(): string; valueOf(): symbol;
          [Symbol.toPrimitive](hint: string): symbol;
          readonly [Symbol.toStringTag]: string;
        }
        interface SymbolConstructor {
          (description?: string | number): symbol;
          readonly prototype: Symbol;
          readonly asyncDispose: symbol; readonly asyncIterator: symbol; readonly dispose: symbol; readonly hasInstance: symbol;
          readonly isConcatSpreadable: symbol; readonly iterator: symbol; readonly match: symbol; readonly matchAll: symbol;
          readonly replace: symbol; readonly search: symbol; readonly species: symbol; readonly split: symbol;
          readonly toPrimitive: symbol; readonly toStringTag: symbol; readonly unscopables: symbol;
          for(key: string): symbol;
          keyFor(sym: symbol): string | undefined;
        }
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
          readonly prototype: Object;
          keys(o: object): string[];
          values<T>(o: { [s: string]: T } | ArrayLike<T>): T[];
          values(o: {}): any[];
          entries<T>(o: { [s: string]: T } | ArrayLike<T>): [string, T][];
          entries(o: {}): [string, any][];
          assign<T extends {}, U>(target: T, source: U): T & U;
          assign<T extends {}, U, V>(target: T, source1: U, source2: V): T & U & V;
          assign<T extends {}, U, V, W>(target: T, source1: U, source2: V, source3: W): T & U & V & W;
          assign(target: object, ...sources: any[]): any;
          freeze<T extends Function>(f: T): T;
          freeze<T>(o: T): Readonly<T>;
          seal<T>(o: T): T;
          preventExtensions<T>(o: T): T;
          isFrozen(o: any): boolean;
          isSealed(o: any): boolean;
          isExtensible(o: any): boolean;
          fromEntries<T = any>(entries: Iterable<readonly [PropertyKey, T]>): { [k: string]: T };
          groupBy<K extends PropertyKey, T>(items: Iterable<T>, keySelector: (item: T, index: number) => K): Partial<Record<K, T[]>>;
          hasOwn(o: object, v: PropertyKey): boolean;
          getPrototypeOf(o: any): any;
          setPrototypeOf(o: any, proto: object | null): any;
          create(o: object | null): any;
          create(o: object | null, properties: PropertyDescriptorMap & ThisType<any>): any;
          defineProperty<T>(o: T, p: PropertyKey, attributes: PropertyDescriptor & ThisType<any>): T;
          defineProperties<T>(o: T, properties: PropertyDescriptorMap & ThisType<any>): T;
          getOwnPropertyNames(o: any): string[];
          getOwnPropertySymbols(o: any): symbol[];
          getOwnPropertyDescriptor(o: any, p: PropertyKey): PropertyDescriptor | undefined;
          getOwnPropertyDescriptors<T>(o: T): { [P in keyof T]: TypedPropertyDescriptor<T[P]> } & { [x: string]: PropertyDescriptor };
          is(value1: any, value2: any): boolean;
        }
        declare var Object: ObjectConstructor;

        interface Function {
          apply(this: Function, thisArg: any, argArray?: any): any;
          call(this: Function, thisArg: any, ...argArray: any[]): any;
          bind(this: Function, thisArg: any, ...argArray: any[]): any;
          toString(): string;
          [Symbol.hasInstance](value: any): boolean;
          readonly length: number;
          readonly name: string;
          prototype: any;
        }
        interface FunctionConstructor { new (...args: string[]): Function; (...args: string[]): Function; readonly prototype: Function; }
        declare var Function: FunctionConstructor;
        interface CallableFunction extends Function {}
        interface NewableFunction extends Function {}
        interface IArguments { [index: number]: any; length: number; callee: Function; [Symbol.iterator](): ArrayIterator<any>; }

        interface Boolean { valueOf(): boolean; toString(): string; }
        interface BooleanConstructor { new (value?: any): Boolean; (value?: any): boolean; readonly prototype: Boolean; }
        declare var Boolean: BooleanConstructor;

        interface Number {
          toString(radix?: number): string; toFixed(fractionDigits?: number): string; toPrecision(precision?: number): string;
          toExponential(fractionDigits?: number): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.NumberFormatOptions): string;
          valueOf(): number;
        }
        interface NumberConstructor {
          new (value?: any): Number;
          (value?: any): number;
          readonly prototype: Number;
          readonly MAX_SAFE_INTEGER: number; readonly MIN_SAFE_INTEGER: number; readonly EPSILON: number; readonly MAX_VALUE: number; readonly MIN_VALUE: number;
          readonly NaN: number; readonly POSITIVE_INFINITY: number; readonly NEGATIVE_INFINITY: number;
          isFinite(number: unknown): boolean; isInteger(number: unknown): boolean; isNaN(number: unknown): boolean; isSafeInteger(number: unknown): boolean;
          parseFloat(string: string): number; parseInt(string: string, radix?: number): number;
        }
        declare var Number: NumberConstructor;

        interface BigInt {
          toString(radix?: number): string; valueOf(): bigint;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.NumberFormatOptions): string;
          readonly [Symbol.toStringTag]: string;
        }
        interface BigIntConstructor {
          (value: bigint | boolean | number | string): bigint;
          readonly prototype: BigInt;
          asIntN(bits: number, bigint: bigint): bigint;
          asUintN(bits: number, bigint: bigint): bigint;
        }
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
          localeCompare(that: string, locales?: Intl.LocalesArgument, options?: Intl.CollatorOptions): number;
          match(regexp: string | RegExp): RegExpMatchArray | null;
          matchAll(regexp: string | RegExp): RegExpStringIterator<RegExpExecArray>;
          normalize(form?: string): string;
          isWellFormed(): boolean;
          toWellFormed(): string;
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
          toLowerCase(): string; toUpperCase(): string;
          toLocaleLowerCase(locales?: Intl.LocalesArgument): string; toLocaleUpperCase(locales?: Intl.LocalesArgument): string;
          trim(): string; trimStart(): string; trimEnd(): string; trimLeft(): string; trimRight(): string;
          at(index: number): string | undefined;
          anchor(name: string): string; big(): string; blink(): string; bold(): string; fixed(): string; fontcolor(color: string): string;
          fontsize(size: number | string): string; italics(): string; link(url: string): string; small(): string; strike(): string;
          sub(): string; sup(): string;
          toString(): string; valueOf(): string;
          [Symbol.iterator](): StringIterator<string>;
          readonly [index: number]: string;
        }
        interface StringConstructor {
          new (value?: any): String;
          (value?: any): string;
          readonly prototype: String;
          fromCharCode(...codes: number[]): string;
          fromCodePoint(...codePoints: number[]): string;
          raw(template: TemplateStringsArray | { readonly raw: readonly string[] | ArrayLike<string> }, ...substitutions: any[]): string;
        }
        declare var String: StringConstructor;

        interface RegExpMatchArray extends Array<string> { index?: number; input?: string; groups?: { [key: string]: string }; indices?: RegExpIndicesArray; 0: string; }
        interface RegExpExecArray extends Array<string> { index: number; input: string; groups?: { [key: string]: string }; indices?: RegExpIndicesArray; 0: string; }
        interface RegExpIndicesArray extends Array<[number, number]> { groups?: { [key: string]: [number, number] }; }
        interface RegExp {
          exec(string: string): RegExpExecArray | null; test(string: string): boolean;
          compile(pattern: string, flags?: string): this;
          readonly source: string; readonly flags: string; readonly global: boolean; readonly ignoreCase: boolean; readonly multiline: boolean;
          readonly dotAll: boolean; readonly hasIndices: boolean; readonly sticky: boolean; readonly unicode: boolean; readonly unicodeSets: boolean;
          lastIndex: number;
          [Symbol.match](string: string): RegExpMatchArray | null;
          [Symbol.matchAll](string: string): RegExpStringIterator<RegExpMatchArray>;
          [Symbol.replace](string: string, replaceValue: string | ((substring: string, ...args: any[]) => string)): string;
          [Symbol.search](string: string): number;
          [Symbol.split](string: string, limit?: number): string[];
        }
        interface RegExpConstructor {
          new (pattern: RegExp | string, flags?: string): RegExp;
          (pattern: RegExp | string, flags?: string): RegExp;
          readonly prototype: RegExp;
          readonly [Symbol.species]: RegExpConstructor;
          escape(string: string): string;
          $1: string; $2: string; $3: string; $4: string; $5: string; $6: string; $7: string; $8: string; $9: string;
          input: string; $_: string; lastMatch: string; "$&": string; lastParen: string; "$+": string;
          leftContext: string; "$`": string; rightContext: string; "$'": string;
        }
        declare var RegExp: RegExpConstructor;

        interface ErrorOptions { cause?: unknown; }
        interface Error { name: string; message: string; stack?: string; cause?: unknown; }
        // what each error constructor has, its own or inherited from Error
        interface ErrorStatics { isError(error: unknown): error is Error; stackTraceLimit: number; }
        interface ErrorConstructor extends ErrorStatics {
          new (message?: string, options?: ErrorOptions): Error;
          (message?: string, options?: ErrorOptions): Error;
          readonly prototype: Error;
        }
        declare var Error: ErrorConstructor;
        interface TypeError extends Error {}
        interface TypeErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): TypeError; (message?: string, options?: ErrorOptions): TypeError; readonly prototype: TypeError; }
        declare var TypeError: TypeErrorConstructor;
        interface RangeError extends Error {}
        interface RangeErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): RangeError; (message?: string, options?: ErrorOptions): RangeError; readonly prototype: RangeError; }
        declare var RangeError: RangeErrorConstructor;
        interface SyntaxError extends Error {}
        interface SyntaxErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): SyntaxError; (message?: string, options?: ErrorOptions): SyntaxError; readonly prototype: SyntaxError; }
        declare var SyntaxError: SyntaxErrorConstructor;
        interface ReferenceError extends Error {}
        interface ReferenceErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): ReferenceError; (message?: string, options?: ErrorOptions): ReferenceError; readonly prototype: ReferenceError; }
        declare var ReferenceError: ReferenceErrorConstructor;
        interface EvalError extends Error {}
        interface EvalErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): EvalError; (message?: string, options?: ErrorOptions): EvalError; readonly prototype: EvalError; }
        declare var EvalError: EvalErrorConstructor;
        interface URIError extends Error {}
        interface URIErrorConstructor extends ErrorStatics { new (message?: string, options?: ErrorOptions): URIError; (message?: string, options?: ErrorOptions): URIError; readonly prototype: URIError; }
        declare var URIError: URIErrorConstructor;
        interface AggregateError extends Error { errors: any[]; }
        interface AggregateErrorConstructor extends ErrorStatics {
          new (errors: Iterable<any>, message?: string, options?: ErrorOptions): AggregateError;
          (errors: Iterable<any>, message?: string, options?: ErrorOptions): AggregateError;
          readonly prototype: AggregateError;
        }
        declare var AggregateError: AggregateErrorConstructor;
        interface SuppressedError extends Error { error: any; suppressed: any; }
        interface SuppressedErrorConstructor extends ErrorStatics {
          new (error: any, suppressed: any, message?: string): SuppressedError;
          (error: any, suppressed: any, message?: string): SuppressedError;
          readonly prototype: SuppressedError;
        }
        declare var SuppressedError: SuppressedErrorConstructor;

        interface Math {
          readonly E: number; readonly LN10: number; readonly LN2: number; readonly LOG10E: number; readonly LOG2E: number; readonly PI: number; readonly SQRT1_2: number; readonly SQRT2: number;
          abs(x: number): number; acos(x: number): number; acosh(x: number): number; asin(x: number): number; asinh(x: number): number;
          atan(x: number): number; atan2(y: number, x: number): number; atanh(x: number): number; cbrt(x: number): number; ceil(x: number): number;
          clz32(x: number): number; cos(x: number): number; cosh(x: number): number; exp(x: number): number; expm1(x: number): number;
          floor(x: number): number; fround(x: number): number; f16round(x: number): number; hypot(...values: number[]): number;
          imul(x: number, y: number): number; log(x: number): number; log10(x: number): number; log1p(x: number): number; log2(x: number): number;
          max(...values: number[]): number; min(...values: number[]): number; pow(x: number, y: number): number; random(): number;
          round(x: number): number; sign(x: number): number; sin(x: number): number; sinh(x: number): number; sqrt(x: number): number;
          sumPrecise(numbers: Iterable<number>): number; tan(x: number): number; tanh(x: number): number; trunc(x: number): number;
          readonly [Symbol.toStringTag]: string;
        }
        declare var Math: Math;

        interface JSON {
          parse(text: string, reviver?: (this: any, key: string, value: any, context: { source?: string }) => any): any;
          stringify(value: any, replacer?: ((this: any, key: string, value: any) => any) | (number | string)[] | null, space?: string | number): string;
          rawJSON(text: string): { readonly rawJSON: string };
          isRawJSON(value: any): value is { readonly rawJSON: string };
          readonly [Symbol.toStringTag]: string;
        }
        declare var JSON: JSON;

        interface Reflect {
          apply(target: Function, thisArgument: any, argumentsList: ArrayLike<any>): any;
          construct(target: Function, argumentsList: ArrayLike<any>, newTarget?: Function): any;
          defineProperty(target: object, propertyKey: PropertyKey, attributes: PropertyDescriptor): boolean;
          deleteProperty(target: object, propertyKey: PropertyKey): boolean;
          get(target: object, propertyKey: PropertyKey, receiver?: any): any;
          getOwnPropertyDescriptor(target: object, propertyKey: PropertyKey): PropertyDescriptor | undefined;
          getPrototypeOf(target: object): object | null;
          has(target: object, propertyKey: PropertyKey): boolean;
          isExtensible(target: object): boolean;
          ownKeys(target: object): (string | symbol)[];
          preventExtensions(target: object): boolean;
          set(target: object, propertyKey: PropertyKey, value: any, receiver?: any): boolean;
          setPrototypeOf(target: object, proto: object | null): boolean;
          readonly [Symbol.toStringTag]: string;
        }
        declare var Reflect: Reflect;

        interface ProxyHandler<T extends object> {
          apply?(target: T, thisArg: any, argArray: any[]): any;
          construct?(target: T, argArray: any[], newTarget: Function): object;
          defineProperty?(target: T, property: string | symbol, attributes: PropertyDescriptor): boolean;
          deleteProperty?(target: T, p: string | symbol): boolean;
          get?(target: T, p: string | symbol, receiver: any): any;
          getOwnPropertyDescriptor?(target: T, p: string | symbol): PropertyDescriptor | undefined;
          getPrototypeOf?(target: T): object | null;
          has?(target: T, p: string | symbol): boolean;
          isExtensible?(target: T): boolean;
          ownKeys?(target: T): ArrayLike<string | symbol>;
          preventExtensions?(target: T): boolean;
          set?(target: T, p: string | symbol, newValue: any, receiver: any): boolean;
          setPrototypeOf?(target: T, v: object | null): boolean;
        }
        interface ProxyConstructor {
          revocable<T extends object>(target: T, handler: ProxyHandler<T>): { proxy: T; revoke: () => void };
          new <T extends object>(target: T, handler: ProxyHandler<T>): T;
        }
        declare var Proxy: ProxyConstructor;

        interface Date {
          getDate(): number; getDay(): number; getFullYear(): number; getHours(): number; getMilliseconds(): number; getMinutes(): number;
          getMonth(): number; getSeconds(): number; getTime(): number; getTimezoneOffset(): number; getYear(): number;
          getUTCDate(): number; getUTCDay(): number; getUTCFullYear(): number; getUTCHours(): number; getUTCMilliseconds(): number;
          getUTCMinutes(): number; getUTCMonth(): number; getUTCSeconds(): number;
          setTime(time: number): number; setYear(year: number): number;
          setMilliseconds(ms: number): number; setUTCMilliseconds(ms: number): number;
          setSeconds(sec: number, ms?: number): number; setUTCSeconds(sec: number, ms?: number): number;
          setMinutes(min: number, sec?: number, ms?: number): number; setUTCMinutes(min: number, sec?: number, ms?: number): number;
          setHours(hours: number, min?: number, sec?: number, ms?: number): number; setUTCHours(hours: number, min?: number, sec?: number, ms?: number): number;
          setDate(date: number): number; setUTCDate(date: number): number;
          setMonth(month: number, date?: number): number; setUTCMonth(month: number, date?: number): number;
          setFullYear(year: number, month?: number, date?: number): number; setUTCFullYear(year: number, month?: number, date?: number): number;
          toString(): string; toDateString(): string; toTimeString(): string; toUTCString(): string; toGMTString(): string;
          toISOString(): string; toJSON(key?: any): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toLocaleDateString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toLocaleTimeString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toTemporalInstant(): Temporal.Instant;
          valueOf(): number;
          [Symbol.toPrimitive](hint: "default" | "string"): string;
          [Symbol.toPrimitive](hint: "number"): number;
          [Symbol.toPrimitive](hint: string): string | number;
        }
        interface DateConstructor {
          new (): Date;
          new (value: number | string | Date): Date;
          new (year: number, monthIndex: number, date?: number, hours?: number, minutes?: number, seconds?: number, ms?: number): Date;
          (): string;
          readonly prototype: Date;
          now(): number;
          parse(s: string): number;
          UTC(year: number, monthIndex?: number, date?: number, hours?: number, minutes?: number, seconds?: number, ms?: number): number;
        }
        declare var Date: DateConstructor;

        declare var globalThis: any;
        declare var undefined: undefined;
        declare var NaN: number;
        declare var Infinity: number;
        declare function eval(x: string): any;
        declare function parseInt(string: string, radix?: number): number;
        declare function parseFloat(string: string): number;
        declare function isNaN(number: number): boolean;
        declare function isFinite(number: number): boolean;
        declare function encodeURI(uri: string): string;
        declare function decodeURI(encodedURI: string): string;
        declare function encodeURIComponent(uriComponent: string | number | boolean): string;
        declare function decodeURIComponent(encodedURIComponent: string): string;
        declare function escape(string: string): string;
        declare function unescape(string: string): string;

        """;
}
