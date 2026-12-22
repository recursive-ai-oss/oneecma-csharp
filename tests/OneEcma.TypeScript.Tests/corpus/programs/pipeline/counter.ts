export class Counter<K extends string> {
  private readonly counts = new Map<K, number>();

  add(key: K): void {
    if (!key) throw new RangeError("empty key");
    this.counts.set(key, (this.counts.get(key) ?? 0) + 1);
  }

  entries(): IterableIterator<[K, number]> {
    return this.counts.entries();
  }
}
