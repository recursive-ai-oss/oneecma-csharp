export interface Item {
  sku: string;
  name: string;
  price: number;
  tags: readonly string[];
}

export type Stock = Map<string, number>;
export type Result<T> = { ok: true; value: T } | { ok: false; error: string };
