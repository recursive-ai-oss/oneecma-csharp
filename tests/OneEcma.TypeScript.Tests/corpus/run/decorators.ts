// expect: 10|f:field:value,C:class:Foo|2
const log: string[] = [];
function tag(name: string) { return (value: any, ctx: any) => { log.push(name + ":" + ctx.kind + ":" + String(ctx.name)); }; }
function twice(fn: any, ctx: any) { return function (this: any, ...a: any[]) { return fn.apply(this, a) * 2; }; }
function dbl(_: undefined, ctx: any) { return (v: number) => v * 2; }
@tag("C")
class Foo {
  @tag("f") value = 1;
  @dbl count = 1;
  @twice calc(x: number) { return x + 1; }
}
const foo = new Foo();
[foo.calc(4), log.join(","), foo.count].join("|")
