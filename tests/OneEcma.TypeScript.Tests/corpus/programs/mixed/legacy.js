import { scale } from "./scale.ts";

export function summarize(values) {
  return { count: values.length, sum: values.reduce((a, b) => a + scale(b), 0) };
}

export const version = "1.0";
