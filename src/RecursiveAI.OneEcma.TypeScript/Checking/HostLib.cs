namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// What only a host can provide, one text per <see cref="HostApiSet"/> flag, written from the WHATWG, W3C and public API
/// documentation. The engine itself has none of these.
/// </summary>
internal static class HostLibSource
{
    public static string For(HostApiSet apis) =>
        ((apis & HostApiSet.Console) != 0 ? Console : "") +
        ((apis & HostApiSet.Timers) != 0 ? Timers : "") +
        ((apis & HostApiSet.StructuredClone) != 0 ? StructuredClone : "") +
        ((apis & HostApiSet.Web) != 0 ? Web : "");

    private const string Console = """
        interface Console {
          assert(condition?: boolean, ...data: any[]): void; clear(): void; count(label?: string): void; countReset(label?: string): void;
          debug(...data: any[]): void; dir(item?: any, options?: any): void; dirxml(...data: any[]): void; error(...data: any[]): void;
          group(...data: any[]): void; groupCollapsed(...data: any[]): void; groupEnd(): void; info(...data: any[]): void; log(...data: any[]): void;
          table(tabularData?: any, properties?: string[]): void; time(label?: string): void; timeEnd(label?: string): void;
          timeLog(label?: string, ...data: any[]): void; timeStamp(label?: string): void; trace(...data: any[]): void; warn(...data: any[]): void;
        }
        declare var console: Console;

        """;

    private const string Timers = """
        declare function setTimeout(handler: (...args: any[]) => void, timeout?: number, ...args: any[]): number;
        declare function clearTimeout(id: number | undefined): void;
        declare function setInterval(handler: (...args: any[]) => void, timeout?: number, ...args: any[]): number;
        declare function clearInterval(id: number | undefined): void;
        declare function queueMicrotask(callback: () => void): void;

        """;

    private const string StructuredClone = """
        declare function structuredClone<T>(value: T, options?: { transfer?: any[] }): T;

        """;

    private const string Web = """
        interface EventInit { bubbles?: boolean; cancelable?: boolean; composed?: boolean; }
        interface CustomEventInit<T = any> extends EventInit { detail?: T; }
        interface Event {
          readonly type: string; readonly target: any; readonly currentTarget: any; readonly bubbles: boolean; readonly cancelable: boolean; readonly composed: boolean;
          readonly defaultPrevented: boolean; readonly eventPhase: number; readonly isTrusted: boolean; readonly timeStamp: number;
          preventDefault(): void; stopPropagation(): void; stopImmediatePropagation(): void; composedPath(): any[];
        }
        declare var Event: { readonly prototype: Event; new (type: string, init?: EventInit): Event; };
        interface CustomEvent<T = any> extends Event { readonly detail: T; }
        declare var CustomEvent: { readonly prototype: CustomEvent; new <T = any>(type: string, init?: CustomEventInit<T>): CustomEvent<T>; };
        interface MessageEvent<T = any> extends Event { readonly data: T; readonly origin: string; readonly lastEventId: string; }
        declare var MessageEvent: { readonly prototype: MessageEvent; new <T = any>(type: string, init?: EventInit & { data?: T; origin?: string; lastEventId?: string }): MessageEvent<T>; };
        interface EventListenerOptions { capture?: boolean; passive?: boolean; once?: boolean; signal?: AbortSignal; }
        interface EventTarget {
          addEventListener(type: string, listener: ((ev: any) => any) | { handleEvent(ev: any): any } | null, options?: boolean | EventListenerOptions): void;
          removeEventListener(type: string, listener: ((ev: any) => any) | { handleEvent(ev: any): any } | null, options?: boolean | EventListenerOptions): void;
          dispatchEvent(event: Event): boolean;
        }
        declare var EventTarget: { readonly prototype: EventTarget; new (): EventTarget; };
        interface DOMException extends Error { readonly code: number; }
        declare var DOMException: { readonly prototype: DOMException; new (message?: string, name?: string | { name?: string; cause?: unknown }): DOMException; };

        interface AbortSignal extends EventTarget {
          readonly aborted: boolean; readonly reason: any; onabort: ((ev: Event) => any) | null;
          throwIfAborted(): void;
        }
        declare var AbortSignal: { readonly prototype: AbortSignal; abort(reason?: any): AbortSignal; any(signals: AbortSignal[]): AbortSignal; timeout(milliseconds: number): AbortSignal; };
        interface AbortController { readonly signal: AbortSignal; abort(reason?: any): void; }
        declare var AbortController: { readonly prototype: AbortController; new (): AbortController; };

        type BufferSource = ArrayBufferView | ArrayBuffer;
        interface TextEncoder { readonly encoding: string; encode(input?: string): Uint8Array<ArrayBuffer>; encodeInto(source: string, destination: Uint8Array): { read: number; written: number }; }
        declare var TextEncoder: { readonly prototype: TextEncoder; new (): TextEncoder; };
        interface TextDecoder { readonly encoding: string; readonly fatal: boolean; readonly ignoreBOM: boolean; decode(input?: BufferSource, options?: { stream?: boolean }): string; }
        declare var TextDecoder: { readonly prototype: TextDecoder; new (label?: string, options?: { fatal?: boolean; ignoreBOM?: boolean }): TextDecoder; };
        interface TextEncoderStream { readonly encoding: string; readonly readable: ReadableStream<Uint8Array>; readonly writable: WritableStream<string>; }
        declare var TextEncoderStream: { readonly prototype: TextEncoderStream; new (): TextEncoderStream; };
        interface TextDecoderStream { readonly encoding: string; readonly readable: ReadableStream<string>; readonly writable: WritableStream<BufferSource>; }
        declare var TextDecoderStream: { readonly prototype: TextDecoderStream; new (label?: string, options?: { fatal?: boolean; ignoreBOM?: boolean }): TextDecoderStream; };
        declare function atob(data: string): string;
        declare function btoa(data: string): string;

        interface URLSearchParams {
          readonly size: number;
          append(name: string, value: string): void; delete(name: string, value?: string): void; get(name: string): string | null; getAll(name: string): string[];
          has(name: string, value?: string): boolean; set(name: string, value: string): void; sort(): void; toString(): string;
          forEach(callbackfn: (value: string, key: string, parent: URLSearchParams) => void, thisArg?: any): void;
          entries(): ArrayIterator<[string, string]>; keys(): ArrayIterator<string>; values(): ArrayIterator<string>; [Symbol.iterator](): ArrayIterator<[string, string]>;
        }
        declare var URLSearchParams: { readonly prototype: URLSearchParams; new (init?: string | Record<string, string> | Iterable<string[]> | [string, string][] | URLSearchParams): URLSearchParams; };
        interface URL {
          hash: string; host: string; hostname: string; href: string; readonly origin: string; password: string; pathname: string; port: string;
          protocol: string; search: string; readonly searchParams: URLSearchParams; username: string;
          toString(): string; toJSON(): string;
        }
        declare var URL: {
          readonly prototype: URL;
          new (url: string | URL, base?: string | URL): URL;
          canParse(url: string | URL, base?: string | URL): boolean;
          parse(url: string | URL, base?: string | URL): URL | null;
          createObjectURL(obj: Blob): string;
          revokeObjectURL(url: string): void;
        };

        type BlobPart = BufferSource | Blob | string;
        interface BlobPropertyBag { type?: string; endings?: "transparent" | "native"; }
        interface Blob {
          readonly size: number; readonly type: string;
          arrayBuffer(): Promise<ArrayBuffer>; bytes(): Promise<Uint8Array<ArrayBuffer>>; slice(start?: number, end?: number, contentType?: string): Blob;
          stream(): ReadableStream<Uint8Array<ArrayBuffer>>; text(): Promise<string>;
        }
        declare var Blob: { readonly prototype: Blob; new (blobParts?: BlobPart[] | Iterable<BlobPart>, options?: BlobPropertyBag): Blob; };
        interface File extends Blob { readonly name: string; readonly lastModified: number; readonly webkitRelativePath: string; }
        declare var File: { readonly prototype: File; new (fileBits: BlobPart[] | Iterable<BlobPart>, fileName: string, options?: BlobPropertyBag & { lastModified?: number }): File; };
        type FormDataEntryValue = File | string;
        interface FormData {
          append(name: string, value: string | Blob, fileName?: string): void; delete(name: string): void; get(name: string): FormDataEntryValue | null;
          getAll(name: string): FormDataEntryValue[]; has(name: string): boolean; set(name: string, value: string | Blob, fileName?: string): void;
          forEach(callbackfn: (value: FormDataEntryValue, key: string, parent: FormData) => void, thisArg?: any): void;
          entries(): ArrayIterator<[string, FormDataEntryValue]>; keys(): ArrayIterator<string>; values(): ArrayIterator<FormDataEntryValue>;
          [Symbol.iterator](): ArrayIterator<[string, FormDataEntryValue]>;
        }
        declare var FormData: { readonly prototype: FormData; new (form?: any, submitter?: any): FormData; };

        type ReadableStreamReadResult<T> = { done: false; value: T } | { done: true; value: T | undefined };
        interface UnderlyingSource<R = any> {
          type?: "bytes"; autoAllocateChunkSize?: number;
          start?(controller: ReadableStreamDefaultController<R>): any;
          pull?(controller: ReadableStreamDefaultController<R>): void | PromiseLike<void>;
          cancel?(reason?: any): void | PromiseLike<void>;
        }
        interface UnderlyingSink<W = any> {
          start?(controller: WritableStreamDefaultController): any;
          write?(chunk: W, controller: WritableStreamDefaultController): void | PromiseLike<void>;
          close?(): void | PromiseLike<void>;
          abort?(reason?: any): void | PromiseLike<void>;
        }
        interface Transformer<I = any, O = any> {
          start?(controller: TransformStreamDefaultController<O>): any;
          transform?(chunk: I, controller: TransformStreamDefaultController<O>): void | PromiseLike<void>;
          flush?(controller: TransformStreamDefaultController<O>): void | PromiseLike<void>;
          cancel?(reason?: any): void | PromiseLike<void>;
        }
        interface QueuingStrategy<T = any> { highWaterMark?: number; size?(chunk: T): number; }
        interface QueuingStrategySize<T = any> { readonly highWaterMark: number; size(chunk?: T): number; }
        interface CountQueuingStrategy extends QueuingStrategySize<any> {}
        declare var CountQueuingStrategy: { readonly prototype: CountQueuingStrategy; new (init: { highWaterMark: number }): CountQueuingStrategy; };
        interface ByteLengthQueuingStrategy extends QueuingStrategySize<ArrayBufferView> {}
        declare var ByteLengthQueuingStrategy: { readonly prototype: ByteLengthQueuingStrategy; new (init: { highWaterMark: number }): ByteLengthQueuingStrategy; };
        interface StreamPipeOptions { preventClose?: boolean; preventAbort?: boolean; preventCancel?: boolean; signal?: AbortSignal; }
        interface ReadableStreamDefaultController<R = any> { readonly desiredSize: number | null; close(): void; enqueue(chunk?: R): void; error(e?: any): void; }
        interface ReadableStreamDefaultReader<R = any> { readonly closed: Promise<void>; cancel(reason?: any): Promise<void>; read(): Promise<ReadableStreamReadResult<R>>; releaseLock(): void; }
        interface ReadableStreamBYOBReader { readonly closed: Promise<void>; cancel(reason?: any): Promise<void>; read<T extends ArrayBufferView>(view: T): Promise<ReadableStreamReadResult<T>>; releaseLock(): void; }
        interface ReadableStream<R = any> {
          readonly locked: boolean;
          cancel(reason?: any): Promise<void>;
          getReader(options: { mode: "byob" }): ReadableStreamBYOBReader;
          getReader(): ReadableStreamDefaultReader<R>;
          pipeThrough<T>(transform: { writable: WritableStream<R>; readable: ReadableStream<T> }, options?: StreamPipeOptions): ReadableStream<T>;
          pipeTo(destination: WritableStream<R>, options?: StreamPipeOptions): Promise<void>;
          tee(): [ReadableStream<R>, ReadableStream<R>];
          values(options?: { preventCancel?: boolean }): AsyncIteratorObject<R, undefined, unknown>;
          [Symbol.asyncIterator](options?: { preventCancel?: boolean }): AsyncIteratorObject<R, undefined, unknown>;
        }
        declare var ReadableStream: {
          readonly prototype: ReadableStream;
          new <R = any>(underlyingSource?: UnderlyingSource<R>, strategy?: QueuingStrategy<R>): ReadableStream<R>;
          from<R>(iterable: Iterable<R> | AsyncIterable<R>): ReadableStream<R>;
        };
        interface WritableStreamDefaultController { readonly signal: AbortSignal; error(e?: any): void; }
        interface WritableStreamDefaultWriter<W = any> {
          readonly closed: Promise<void>; readonly desiredSize: number | null; readonly ready: Promise<void>;
          abort(reason?: any): Promise<void>; close(): Promise<void>; releaseLock(): void; write(chunk?: W): Promise<void>;
        }
        interface WritableStream<W = any> { readonly locked: boolean; abort(reason?: any): Promise<void>; close(): Promise<void>; getWriter(): WritableStreamDefaultWriter<W>; }
        declare var WritableStream: { readonly prototype: WritableStream; new <W = any>(underlyingSink?: UnderlyingSink<W>, strategy?: QueuingStrategy<W>): WritableStream<W>; };
        interface TransformStreamDefaultController<O = any> { readonly desiredSize: number | null; enqueue(chunk?: O): void; error(reason?: any): void; terminate(): void; }
        interface TransformStream<I = any, O = any> { readonly readable: ReadableStream<O>; readonly writable: WritableStream<I>; }
        declare var TransformStream: { readonly prototype: TransformStream; new <I = any, O = any>(transformer?: Transformer<I, O>, writableStrategy?: QueuingStrategy<I>, readableStrategy?: QueuingStrategy<O>): TransformStream<I, O>; };
        interface CompressionStream { readonly readable: ReadableStream<Uint8Array<ArrayBuffer>>; readonly writable: WritableStream<BufferSource>; }
        declare var CompressionStream: { readonly prototype: CompressionStream; new (format: "deflate" | "deflate-raw" | "gzip"): CompressionStream; };
        interface DecompressionStream { readonly readable: ReadableStream<Uint8Array<ArrayBuffer>>; readonly writable: WritableStream<BufferSource>; }
        declare var DecompressionStream: { readonly prototype: DecompressionStream; new (format: "deflate" | "deflate-raw" | "gzip"): DecompressionStream; };

        type HeadersInit = [string, string][] | string[][] | Record<string, string> | Headers;
        interface Headers {
          append(name: string, value: string): void; delete(name: string): void; get(name: string): string | null; getSetCookie(): string[];
          has(name: string): boolean; set(name: string, value: string): void;
          forEach(callbackfn: (value: string, key: string, parent: Headers) => void, thisArg?: any): void;
          entries(): ArrayIterator<[string, string]>; keys(): ArrayIterator<string>; values(): ArrayIterator<string>; [Symbol.iterator](): ArrayIterator<[string, string]>;
        }
        declare var Headers: { readonly prototype: Headers; new (init?: HeadersInit): Headers; };
        type BodyInit = ReadableStream | Blob | BufferSource | FormData | URLSearchParams | string;
        interface Body {
          readonly body: ReadableStream<Uint8Array<ArrayBuffer>> | null; readonly bodyUsed: boolean;
          arrayBuffer(): Promise<ArrayBuffer>; blob(): Promise<Blob>; bytes(): Promise<Uint8Array<ArrayBuffer>>; formData(): Promise<FormData>;
          json(): Promise<any>; text(): Promise<string>;
        }
        type RequestCache = "default" | "force-cache" | "no-cache" | "no-store" | "only-if-cached" | "reload";
        type RequestCredentials = "include" | "omit" | "same-origin";
        type RequestMode = "cors" | "navigate" | "no-cors" | "same-origin";
        type RequestRedirect = "error" | "follow" | "manual";
        type ReferrerPolicy = "" | "no-referrer" | "no-referrer-when-downgrade" | "origin" | "origin-when-cross-origin" | "same-origin" | "strict-origin" | "strict-origin-when-cross-origin" | "unsafe-url";
        interface RequestInit {
          body?: BodyInit | null; cache?: RequestCache; credentials?: RequestCredentials; headers?: HeadersInit; integrity?: string; keepalive?: boolean;
          method?: string; mode?: RequestMode; priority?: "auto" | "high" | "low"; redirect?: RequestRedirect; referrer?: string; referrerPolicy?: ReferrerPolicy;
          signal?: AbortSignal | null; window?: null; duplex?: "half";
        }
        interface Request extends Body {
          readonly cache: RequestCache; readonly credentials: RequestCredentials; readonly destination: string; readonly headers: Headers; readonly integrity: string;
          readonly keepalive: boolean; readonly method: string; readonly mode: RequestMode; readonly redirect: RequestRedirect; readonly referrer: string;
          readonly referrerPolicy: ReferrerPolicy; readonly signal: AbortSignal; readonly url: string;
          clone(): Request;
        }
        type RequestInfo = Request | string;
        declare var Request: { readonly prototype: Request; new (input: RequestInfo | URL, init?: RequestInit): Request; };
        type ResponseType = "basic" | "cors" | "default" | "error" | "opaque" | "opaqueredirect";
        interface ResponseInit { headers?: HeadersInit; status?: number; statusText?: string; }
        interface Response extends Body {
          readonly headers: Headers; readonly ok: boolean; readonly redirected: boolean; readonly status: number; readonly statusText: string;
          readonly type: ResponseType; readonly url: string;
          clone(): Response;
        }
        declare var Response: {
          readonly prototype: Response;
          new (body?: BodyInit | null, init?: ResponseInit): Response;
          error(): Response;
          json(data: any, init?: ResponseInit): Response;
          redirect(url: string | URL, status?: number): Response;
        };
        declare function fetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response>;

        type KeyUsage = "decrypt" | "deriveBits" | "deriveKey" | "encrypt" | "sign" | "unwrapKey" | "verify" | "wrapKey";
        type KeyFormat = "jwk" | "pkcs8" | "raw" | "spki";
        type AlgorithmIdentifier = string | { name: string; [parameter: string]: any };
        interface CryptoKey { readonly algorithm: any; readonly extractable: boolean; readonly type: "private" | "public" | "secret"; readonly usages: KeyUsage[]; }
        interface CryptoKeyPair { publicKey: CryptoKey; privateKey: CryptoKey; }
        interface SubtleCrypto {
          decrypt(algorithm: AlgorithmIdentifier, key: CryptoKey, data: BufferSource): Promise<ArrayBuffer>;
          deriveBits(algorithm: AlgorithmIdentifier, baseKey: CryptoKey, length?: number | null): Promise<ArrayBuffer>;
          deriveKey(algorithm: AlgorithmIdentifier, baseKey: CryptoKey, derivedKeyType: AlgorithmIdentifier, extractable: boolean, keyUsages: KeyUsage[]): Promise<CryptoKey>;
          digest(algorithm: AlgorithmIdentifier, data: BufferSource): Promise<ArrayBuffer>;
          encrypt(algorithm: AlgorithmIdentifier, key: CryptoKey, data: BufferSource): Promise<ArrayBuffer>;
          exportKey(format: "jwk", key: CryptoKey): Promise<any>;
          exportKey(format: KeyFormat, key: CryptoKey): Promise<ArrayBuffer>;
          generateKey(algorithm: AlgorithmIdentifier, extractable: boolean, keyUsages: KeyUsage[]): Promise<any>;
          importKey(format: KeyFormat, keyData: any, algorithm: AlgorithmIdentifier, extractable: boolean, keyUsages: KeyUsage[]): Promise<CryptoKey>;
          sign(algorithm: AlgorithmIdentifier, key: CryptoKey, data: BufferSource): Promise<ArrayBuffer>;
          unwrapKey(format: KeyFormat, wrappedKey: BufferSource, unwrappingKey: CryptoKey, unwrapAlgorithm: AlgorithmIdentifier, unwrappedKeyAlgorithm: AlgorithmIdentifier, extractable: boolean, keyUsages: KeyUsage[]): Promise<CryptoKey>;
          verify(algorithm: AlgorithmIdentifier, key: CryptoKey, signature: BufferSource, data: BufferSource): Promise<boolean>;
          wrapKey(format: KeyFormat, key: CryptoKey, wrappingKey: CryptoKey, wrapAlgorithm: AlgorithmIdentifier): Promise<ArrayBuffer>;
        }
        interface Crypto { readonly subtle: SubtleCrypto; getRandomValues<T extends ArrayBufferView>(array: T): T; randomUUID(): string; }
        declare var crypto: Crypto;

        interface PerformanceEntry { readonly name: string; readonly entryType: string; readonly startTime: number; readonly duration: number; }
        interface Performance {
          readonly timeOrigin: number; now(): number;
          mark(name: string, options?: { detail?: any; startTime?: number }): PerformanceEntry;
          measure(name: string, startOrOptions?: string | { detail?: any; start?: string | number; end?: string | number; duration?: number }, end?: string): PerformanceEntry;
          getEntriesByName(name: string, type?: string): PerformanceEntry[]; getEntriesByType(type: string): PerformanceEntry[];
          clearMarks(name?: string): void; clearMeasures(name?: string): void;
        }
        declare var performance: Performance;

        interface MessagePort extends EventTarget { onmessage: ((ev: MessageEvent) => any) | null; postMessage(message: any, transfer?: any[]): void; start(): void; close(): void; }
        interface MessageChannel { readonly port1: MessagePort; readonly port2: MessagePort; }
        declare var MessageChannel: { readonly prototype: MessageChannel; new (): MessageChannel; };
        interface WebSocket extends EventTarget {
          binaryType: "blob" | "arraybuffer"; readonly bufferedAmount: number; readonly extensions: string; readonly protocol: string; readonly readyState: number; readonly url: string;
          onopen: ((ev: Event) => any) | null; onclose: ((ev: any) => any) | null; onerror: ((ev: Event) => any) | null; onmessage: ((ev: MessageEvent) => any) | null;
          close(code?: number, reason?: string): void; send(data: string | BufferSource | Blob): void;
          readonly CONNECTING: 0; readonly OPEN: 1; readonly CLOSING: 2; readonly CLOSED: 3;
        }
        declare var WebSocket: { readonly prototype: WebSocket; new (url: string | URL, protocols?: string | string[]): WebSocket; readonly CONNECTING: 0; readonly OPEN: 1; readonly CLOSING: 2; readonly CLOSED: 3; };

        """;
}
