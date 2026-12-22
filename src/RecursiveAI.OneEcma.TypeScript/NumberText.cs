namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>A number as JavaScript writes it (ECMA-262 Number::toString).</summary>
internal static class NumberText
{
    // the engine's conversion: "1e+21" rather than .NET's "1E+21", and no sign on zero
    public static string Of(double value) => value == 0 ? "0" : JsValue.FromNumber(value).ToString();
}
