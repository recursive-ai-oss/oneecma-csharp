import type { Only } from "./types";
import { Used, TypeUsed, type Inline } from "./mod";
import Def from "./def";
import * as Ns from "./ns";
import "./side-effect";
import { OnlyTypes } from "./only-types";

export interface Local { a: Only }
export type Alias = TypeUsed;
interface Hidden { x: number }
export const v: Inline = Used(Def, Ns);
export { Hidden, v as w };
export type { Alias as A2 };
export * from "./re";
export default class extends Used { x!: OnlyTypes; }
