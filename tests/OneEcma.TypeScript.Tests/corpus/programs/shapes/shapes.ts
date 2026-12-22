export abstract class Shape {
  abstract area(): number;
  describe(): string {
    return `${this.constructor.name} ${this.area().toFixed(3)}`;
  }
}

export class Circle extends Shape {
  #r: number;
  constructor(r: number) {
    super();
    this.#r = r;
  }
  override area(): number {
    return Math.PI * this.#r ** 2;
  }
}

export class Rect extends Shape {
  readonly w: number;
  readonly h: number;
  static count = 0;
  constructor(w: number, h: number) {
    super();
    this.w = w;
    this.h = h;
    Rect.count++;
  }
  area(): number {
    return this.w * this.h;
  }
}

export default function largest<T extends Shape>(shapes: T[]): T | undefined {
  return [...shapes].sort((a, b) => b.area() - a.area())[0];
}
