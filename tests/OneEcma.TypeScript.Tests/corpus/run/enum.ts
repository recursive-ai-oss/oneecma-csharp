// expect: 0,5,6,Blue,n,3,8
enum Color { Red, Green = 5, Blue, Name = "n" }
const enum Bits { A = 1 << 0, B = 1 << 1, C = A | B }
declare const nope: number;
interface X { a: number }
type T = X | null;
enum Dyn { A = "abc".length, B = 4 }
const c: Color = Color.Blue;
String([Color.Red, Color.Green, c, Color[6], Color.Name, Bits.C, Dyn.A + Dyn.B + 1].join(","))
