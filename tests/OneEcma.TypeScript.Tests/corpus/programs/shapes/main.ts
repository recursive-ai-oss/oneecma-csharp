import * as shapes from "./index.ts";
import { largest, Shape } from "./index.ts";

const all: Shape[] = [new shapes.Circle(1), new shapes.Rect(2, 3), new shapes.Rect(5, 1)];
all.forEach((s) => console.log(s.describe()));
console.log(largest(all)?.describe() ?? "none", shapes.Rect.count);
console.log(Object.keys(new shapes.Rect(1, 1)).join(), all[0] instanceof Shape);
