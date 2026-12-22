namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// Ambient browser declarations, seen only by modules the host says run in a browser (see TypeScriptExtension.IsBrowserModule). A small
/// hand-written subset of the DOM with loose event types rather than all of lib.dom, which would cost far more to parse than it would
/// catch. A module's own <c>declare</c> of any of these names shadows them.
/// </summary>
internal static class DomLibSource
{
    public const string Text = """
        interface Event { readonly type: string; readonly target: any; readonly currentTarget: any; preventDefault(): void; stopPropagation(): void; readonly defaultPrevented: boolean; }
        interface UIEvent extends Event { readonly detail: number; }
        interface MouseEvent extends UIEvent { readonly clientX: number; readonly clientY: number; readonly offsetX: number; readonly offsetY: number; readonly button: number; readonly shiftKey: boolean; readonly ctrlKey: boolean; readonly altKey: boolean; readonly metaKey: boolean; }
        interface KeyboardEvent extends UIEvent { readonly key: string; readonly code: string; readonly shiftKey: boolean; readonly ctrlKey: boolean; readonly altKey: boolean; readonly metaKey: boolean; readonly repeat: boolean; }
        interface InputEvent extends UIEvent { readonly data: string | null; }
        interface CustomEvent<T = any> extends Event { readonly detail: T; }
        interface PointerEvent extends MouseEvent { readonly pointerId: number; }
        interface EventListenerOptions { capture?: boolean; passive?: boolean; once?: boolean; }
        interface EventTarget {
          addEventListener(type: string, listener: (ev: any) => any, options?: boolean | EventListenerOptions): void;
          removeEventListener(type: string, listener: (ev: any) => any, options?: boolean | EventListenerOptions): void;
          dispatchEvent(event: Event): boolean;
        }
        interface DOMTokenList { readonly length: number; add(...tokens: string[]): void; remove(...tokens: string[]): void; toggle(token: string, force?: boolean): boolean; contains(token: string): boolean; replace(token: string, newToken: string): boolean; }
        interface CSSStyleDeclaration { [property: string]: any; cssText: string; setProperty(name: string, value: string | null): void; removeProperty(name: string): string; getPropertyValue(name: string): string; }
        interface DOMRect { readonly x: number; readonly y: number; readonly width: number; readonly height: number; readonly top: number; readonly left: number; readonly right: number; readonly bottom: number; }
        interface NodeListOf<T> extends ArrayLike<T> { forEach(callbackfn: (value: T, key: number, parent: NodeListOf<T>) => void): void; item(index: number): T | null; [Symbol.iterator](): Iterator<T>; }
        interface HTMLCollection extends ArrayLike<Element> { item(index: number): Element | null; [Symbol.iterator](): Iterator<Element>; }
        interface Node extends EventTarget {
          textContent: string | null;
          readonly parentNode: Node | null;
          readonly parentElement: HTMLElement | null;
          readonly childNodes: NodeListOf<Node>;
          readonly firstChild: Node | null;
          readonly lastChild: Node | null;
          readonly nextSibling: Node | null;
          readonly previousSibling: Node | null;
          appendChild<T extends Node>(node: T): T;
          removeChild<T extends Node>(child: T): T;
          insertBefore<T extends Node>(node: T, child: Node | null): T;
          replaceChild<T extends Node>(node: Node, child: T): T;
          cloneNode(deep?: boolean): Node;
          contains(other: Node | null): boolean;
        }
        interface Text extends Node { data: string; }
        interface Element extends Node {
          id: string;
          className: string;
          innerHTML: string;
          readonly outerHTML: string;
          readonly tagName: string;
          readonly classList: DOMTokenList;
          readonly children: HTMLCollection;
          readonly firstElementChild: Element | null;
          readonly lastElementChild: Element | null;
          readonly nextElementSibling: Element | null;
          readonly previousElementSibling: Element | null;
          readonly shadowRoot: ShadowRoot | null;
          readonly clientWidth: number;
          readonly clientHeight: number;
          scrollTop: number;
          scrollLeft: number;
          readonly scrollHeight: number;
          readonly scrollWidth: number;
          getAttribute(name: string): string | null;
          setAttribute(name: string, value: string): void;
          removeAttribute(name: string): void;
          hasAttribute(name: string): boolean;
          toggleAttribute(name: string, force?: boolean): boolean;
          querySelector<T extends Element = Element>(selectors: string): T | null;
          querySelectorAll<T extends Element = Element>(selectors: string): NodeListOf<T>;
          closest<T extends Element = Element>(selectors: string): T | null;
          matches(selectors: string): boolean;
          append(...nodes: (Node | string)[]): void;
          prepend(...nodes: (Node | string)[]): void;
          before(...nodes: (Node | string)[]): void;
          after(...nodes: (Node | string)[]): void;
          replaceWith(...nodes: (Node | string)[]): void;
          replaceChildren(...nodes: (Node | string)[]): void;
          remove(): void;
          insertAdjacentHTML(position: string, text: string): void;
          attachShadow(init: { mode: string }): ShadowRoot;
          scrollIntoView(arg?: boolean | { behavior?: string; block?: string }): void;
          getBoundingClientRect(): DOMRect;
        }
        interface ShadowRoot extends Element { readonly host: Element; }
        interface HTMLElement extends Element {
          innerText: string;
          hidden: boolean;
          title: string;
          lang: string;
          tabIndex: number;
          draggable: boolean;
          contentEditable: string;
          readonly dataset: { [key: string]: string | undefined };
          readonly style: CSSStyleDeclaration;
          readonly offsetWidth: number;
          readonly offsetHeight: number;
          readonly offsetTop: number;
          readonly offsetLeft: number;
          onclick: ((ev: any) => any) | null;
          oninput: ((ev: any) => any) | null; onchange: ((ev: any) => any) | null; onkeydown: ((ev: any) => any) | null; onkeyup: ((ev: any) => any) | null; onkeypress: ((ev: any) => any) | null; onsubmit: ((ev: any) => any) | null; onfocus: ((ev: any) => any) | null; onblur: ((ev: any) => any) | null; onload: ((ev: any) => any) | null; onerror: ((ev: any) => any) | null; onpointerdown: ((ev: any) => any) | null; onpointerup: ((ev: any) => any) | null; onpointermove: ((ev: any) => any) | null; ontouchstart: ((ev: any) => any) | null; ontouchend: ((ev: any) => any) | null; ontouchmove: ((ev: any) => any) | null; onmousedown: ((ev: any) => any) | null; onmouseup: ((ev: any) => any) | null; onmousemove: ((ev: any) => any) | null; onmouseover: ((ev: any) => any) | null; onmouseout: ((ev: any) => any) | null; ondblclick: ((ev: any) => any) | null; oncontextmenu: ((ev: any) => any) | null; onwheel: ((ev: any) => any) | null; onscroll: ((ev: any) => any) | null; onresize: ((ev: any) => any) | null; ontransitionend: ((ev: any) => any) | null; onanimationend: ((ev: any) => any) | null; ondragstart: ((ev: any) => any) | null; ondrop: ((ev: any) => any) | null;
          click(): void;
          focus(options?: { preventScroll?: boolean }): void;
          blur(): void;
        }
        interface HTMLInputElement extends HTMLElement { value: string; checked: boolean; disabled: boolean; type: string; name: string; placeholder: string; min: string; max: string; step: string; required: boolean; readOnly: boolean; valueAsNumber: number; select(): void; }
        interface HTMLTextAreaElement extends HTMLElement { value: string; disabled: boolean; name: string; placeholder: string; rows: number; select(): void; }
        interface HTMLSelectElement extends HTMLElement { value: string; disabled: boolean; name: string; selectedIndex: number; }
        interface HTMLButtonElement extends HTMLElement { disabled: boolean; type: string; name: string; value: string; }
        interface HTMLFormElement extends HTMLElement { reset(): void; submit(): void; }
        interface HTMLAnchorElement extends HTMLElement { href: string; target: string; }
        interface HTMLImageElement extends HTMLElement { src: string; alt: string; width: number; height: number; }
        interface HTMLTemplateElement extends HTMLElement { readonly content: DocumentFragment; }
        interface CanvasRenderingContext2D { [member: string]: any; }
        interface HTMLCanvasElement extends HTMLElement { width: number; height: number; getContext(contextId: string, options?: any): CanvasRenderingContext2D | null; }
        interface DocumentFragment extends Node { querySelector<T extends Element = Element>(selectors: string): T | null; querySelectorAll<T extends Element = Element>(selectors: string): NodeListOf<T>; append(...nodes: (Node | string)[]): void; }
        interface Document extends Node {
          readonly body: HTMLElement;
          readonly head: HTMLElement;
          readonly documentElement: HTMLElement;
          readonly activeElement: Element | null;
          readonly currentScript: HTMLElement | null;
          title: string;
          getElementById(elementId: string): HTMLElement | null;
          querySelector<T extends Element = Element>(selectors: string): T | null;
          querySelectorAll<T extends Element = Element>(selectors: string): NodeListOf<T>;
          createElement(tagName: string, options?: any): HTMLElement;
          createTextNode(data: string): Text;
          createDocumentFragment(): DocumentFragment;
        }
        interface HTMLElementConstructor { prototype: HTMLElement; new (): HTMLElement; }
        interface CustomElementRegistry { define(name: string, constructor: any, options?: any): void; get(name: string): any; whenDefined(name: string): Promise<any>; }
        interface Location { href: string; readonly origin: string; readonly pathname: string; readonly search: string; hash: string; }
        interface Window extends EventTarget {
          [key: string]: any;
          readonly document: Document;
          readonly location: Location;
          readonly innerWidth: number;
          readonly innerHeight: number;
          readonly devicePixelRatio: number;
          readonly parent: Window;
          postMessage(message: any, targetOrigin: string): void;
        }
        interface AudioContext { [member: string]: any; readonly currentTime: number; readonly destination: any; readonly state: string; createOscillator(): any; createGain(): any; resume(): Promise<void>; close(): Promise<void>; }
        interface HTMLAudioElement extends HTMLElement { src: string; volume: number; currentTime: number; play(): Promise<void>; pause(): void; }
        interface Storage { readonly length: number; getItem(key: string): string | null; setItem(key: string, value: string): void; removeItem(key: string): void; clear(): void; }
        interface Navigator { readonly userAgent: string; readonly language: string; vibrate(pattern: number | number[]): boolean; readonly clipboard: any; [member: string]: any; }
        interface MediaQueryList extends EventTarget { readonly matches: boolean; readonly media: string; }
        interface Observer { observe(target: Element, options?: any): void; unobserve(target: Element): void; disconnect(): void; }

        declare var AudioContext: { prototype: AudioContext; new (options?: any): AudioContext };
        declare var Audio: { prototype: HTMLAudioElement; new (src?: string): HTMLAudioElement };
        declare var localStorage: Storage;
        declare var sessionStorage: Storage;
        declare var navigator: Navigator;
        declare var performance: { now(): number };
        declare var ResizeObserver: { new (callback: (entries: any[], observer: Observer) => void): Observer };
        declare var MutationObserver: { new (callback: (records: any[], observer: Observer) => void): Observer };
        declare var IntersectionObserver: { new (callback: (entries: any[], observer: Observer) => void, options?: any): Observer };
        declare function alert(message?: any): void;
        declare function confirm(message?: string): boolean;
        declare function prompt(message?: string, defaultValue?: string): string | null;
        declare function getComputedStyle(elt: Element): CSSStyleDeclaration;
        declare function matchMedia(query: string): MediaQueryList;
        declare var document: Document;
        declare var window: Window;
        declare var globalThis: any;
        declare var customElements: CustomElementRegistry;
        declare var HTMLElement: HTMLElementConstructor;
        declare var Event: { prototype: Event; new (type: string, init?: any): Event };
        declare var CustomEvent: { prototype: CustomEvent; new <T = any>(type: string, init?: { detail?: T; bubbles?: boolean; composed?: boolean }): CustomEvent<T> };
        declare function requestAnimationFrame(callback: (time: number) => void): number;
        declare function cancelAnimationFrame(handle: number): void;
        declare function addEventListener(type: string, listener: (ev: any) => any, options?: boolean | EventListenerOptions): void;
        declare function removeEventListener(type: string, listener: (ev: any) => any, options?: boolean | EventListenerOptions): void;
        """;
}
