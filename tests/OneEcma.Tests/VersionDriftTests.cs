using System.Reflection;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <see cref="ScriptEngine.Version"/> is a hand-kept constant; it must match the version the
/// package is built with, or a release reports the wrong number.
/// </summary>
public class VersionDriftTests
{
    [Fact]
    public void ScriptEngineVersionMatchesAssemblyVersion()
    {
        string? info = typeof(ScriptEngine).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.False(string.IsNullOrEmpty(info));
        int plus = info.IndexOf('+', StringComparison.Ordinal);
        string baseVersion = plus < 0 ? info : info[..plus];
        Assert.Equal(ScriptEngine.Version, baseVersion);
    }
}
