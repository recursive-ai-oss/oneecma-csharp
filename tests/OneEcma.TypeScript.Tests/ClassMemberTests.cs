namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class ClassMemberTests
{
    private static string Reported(string source) =>
        string.Join(" ", C.Errors(source).Where(d => d.Code is "TS2300" or "TS2392" or "TS2393" or "TS2804").Select(d => $"{d.Line}:{d.Code}").Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("class A {\n a = 1;\n a = 2;\n}", "3:TS2300")]
    [InlineData("class A {\n a() {}\n a() {}\n}", "2:TS2393 3:TS2393")]
    [InlineData("class A {\n a: number = 1;\n a() {}\n}", "2:TS2300 3:TS2300")]
    [InlineData("class A {\n a() {}\n a: number = 1;\n}", "3:TS2300")]
    [InlineData("class A {\n get a() { return 1; }\n get a() { return 2; }\n}", "2:TS2300 3:TS2300")]
    [InlineData("class A {\n get a() { return 1; }\n set a(v: number) {}\n a = 1;\n}", "4:TS2300")]
    [InlineData("class A {\n 1: number = 1;\n '1': number = 1;\n}", "3:TS2300")]
    [InlineData("class A {\n static a = 1;\n static a = 1;\n}", "3:TS2300")]
    [InlineData("class A {\n a = 1;\n constructor(public a: number) {}\n}", "3:TS2300")]
    [InlineData("class A {\n constructor() {}\n constructor(x?: number) {}\n}", "2:TS2392 3:TS2392")]
    [InlineData("class A {\n #a = 1;\n #a() {}\n}", "2:TS2300 3:TS2300")]
    [InlineData("class A {\n #a() {}\n #a = 1;\n}", "3:TS2300")]
    [InlineData("class A {\n #a = 1;\n #a = 2;\n}", "3:TS2300")]
    [InlineData("class A {\n #a = 1;\n static #a = 1;\n}", "3:TS2804")]
    [InlineData("const A = class {\n a = 1;\n a = 2;\n};", "3:TS2300")]
    public void Duplicate_members_are_reported(string source, string expected) => Assert.Equal(expected, Reported(source));

    [Fact]
    public void Names_that_may_repeat_are_not_reported() => C.Clean(
        """
        class A {
            a = 1;
            static a = 2;
            get b(): number { return this.a; }
            set b(v: number) { this.a = v; }
            c(x: string): void;
            c(x: number): void;
            c(x: unknown): void {}
            constructor(x: string);
            constructor(x?: string) {}
        }
        """);

    [Fact]
    public void A_property_annotated_with_its_own_type_is_reported() =>
        C.Fails("interface A { x: A[\"x\"][number] }\ndeclare const a: A;\nconst n = a.x;", "TS2502", 1);

    [Theory]
    [InlineData("1e21", "1e+21")]
    [InlineData("1.5e-7", "1.5e-7")]
    [InlineData("100", "100")]
    [InlineData("-0", "0")]
    public void Number_literal_types_print_as_JavaScript_writes_them(string literal, string printed) =>
        Assert.Equal(printed, C.TypeOf($"const n = {literal};", "n"));
}
