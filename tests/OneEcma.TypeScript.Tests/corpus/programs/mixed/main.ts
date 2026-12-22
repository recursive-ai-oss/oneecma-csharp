import { summarize, version } from "./legacy.js";
import * as legacy from "./legacy.js";
import { factor } from "./scale.ts";

const out = summarize([1, 2, 3]);
console.log(version, out.count, out.sum, factor, Object.keys(legacy).join());
