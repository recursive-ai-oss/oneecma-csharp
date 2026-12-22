// expect: Rect:6|42|11|3|1|true
abstract class Shape {
  abstract area(): number;
  describe(): string { return `${this.constructor.name}:${this.area()}`; }
}
class Rect extends Shape {
  static count = 0;
  #secret = 42;
  readonly tag?: string;
  declare phantom: number;
  constructor(private w: number, public h: number = 2) { super(); Rect.count++; }
  area(): number { return this.w * this.h; }
  get secret(): number { return this.#secret; }
  static { Rect.count += 10; }
  method(this: Rect, x: number): number;
  method(x: string): string;
  method(x: any): any { return x; }
}
const r = new Rect(3);
[r.describe(), r.secret, Rect.count, (r as any).w, r.method(1), r instanceof Shape].join("|")
