using RecursiveAI.OneEcma.TypeScript;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>The reference compiler's default libraries include the DOM, so every file measured here sees it too.</summary>
internal sealed class WithDom : TypeScriptExtension
{
    public static WithDom Instance { get; } = new();

    public override bool IsBrowserModule(string path) => true;
}
