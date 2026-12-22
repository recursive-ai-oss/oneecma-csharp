export interface Reading { id: number; value: number | null }

export async function* readings(n: number): AsyncGenerator<Reading> {
  for (let id = 0; id < n; id++) {
    await null;
    yield { id, value: id % 3 === 0 ? null : id * id };
  }
}
