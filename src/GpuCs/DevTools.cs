using System.Diagnostics.CodeAnalysis;

namespace GpuCs;

/// <summary>
/// gpu-cs's tools for people and agents building an app: the headless script (<c>--headless</c>, with <c>check</c>,
/// <c>tree</c>, <c>film</c> and the rest) and the inspector (Ctrl+Shift+I). Every build has them, published ones too,
/// so an agent can drive the very binary that ships. In a <c>dotnet publish</c> build they wait to be asked for:
/// <c>--headless</c> is asking, and the inspector's shortcut works only with <c>GPUCS_DEVTOOLS=1</c> set, so a
/// person using the app never opens it by accident. <c>-p:GpuCsDevTools=true</c> makes a published build behave as
/// <c>dotnet run</c> does; <c>-p:GpuCsDevTools=false</c> leaves them out of any build, and the trimmer removes them
/// (about 450 KB of the Gallery). Set by <c>build/GpuCs.App.targets</c>.
/// </summary>
public static class DevTools
{
    /// <summary>Whether the build has them: false only with <c>-p:GpuCsDevTools=false</c>.</summary>
    [FeatureSwitchDefinition("GpuCs.DevTools")]
    public static bool IsEnabled => !AppContext.TryGetSwitch("GpuCs.DevTools", out bool on) || on;

    /// <summary>
    /// Whether they're on without being asked for, as in <c>dotnet build</c> and <c>dotnet run</c>: the inspector's
    /// shortcut works. A published build needs <c>GPUCS_DEVTOOLS=1</c> in the environment.
    /// </summary>
    public static bool IsOn { get => IsEnabled && field; } = !AskFirst
        || Environment.GetEnvironmentVariable("GPUCS_DEVTOOLS") is "1" or "true";

    // Set in published builds, where the tools wait to be asked for.
    private static bool AskFirst => AppContext.TryGetSwitch("GpuCs.DevTools.AskFirst", out bool ask) && ask;

    /// <summary>What a build without them says when asked for them.</summary>
    public const string NotInThisBuild =
        "gpu-cs's developer tools aren't in this build (it was built with -p:GpuCsDevTools=false).";
}
