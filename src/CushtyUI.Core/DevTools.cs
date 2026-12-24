using System.Diagnostics.CodeAnalysis;

namespace CushtyUI;

/// <summary>
/// CushtyUI's tools for people and agents building an app: the headless script (<c>--headless</c>, with <c>check</c>,
/// <c>tree</c>, <c>film</c> and the rest) and the inspector (Ctrl+Shift+I). Every build has them, published ones too,
/// so an agent can drive the very binary that ships. In a <c>dotnet publish</c> build they wait to be asked for:
/// <c>--headless</c> is asking, and the inspector's shortcut works only with <c>CUSHTY_DEVTOOLS=1</c> set, so a
/// person using the app never opens it by accident. <c>-p:CushtyDevTools=true</c> makes a published build behave as
/// <c>dotnet run</c> does; <c>-p:CushtyDevTools=false</c> leaves them out of any build, and the trimmer removes them
/// (about 450 KB of the Gallery). Set by <c>build/CushtyUI.App.targets</c>.
/// </summary>
public static class DevTools
{
    /// <summary>Whether the build has them: false only with <c>-p:CushtyDevTools=false</c>.</summary>
    [FeatureSwitchDefinition("CushtyUI.DevTools")]
    public static bool IsEnabled => !AppContext.TryGetSwitch("CushtyUI.DevTools", out bool on) || on;

    /// <summary>
    /// Whether they're on without being asked for, as in <c>dotnet build</c> and <c>dotnet run</c>: the inspector's
    /// shortcut works. A published build needs <c>CUSHTY_DEVTOOLS=1</c> in the environment.
    /// </summary>
    public static bool IsOn { get => IsEnabled && field; } = !AskFirst
        || Environment.GetEnvironmentVariable("CUSHTY_DEVTOOLS") is "1" or "true";

    // Set in published builds, where the tools wait to be asked for.
    private static bool AskFirst => AppContext.TryGetSwitch("CushtyUI.DevTools.AskFirst", out bool ask) && ask;

    /// <summary>What a build without them says when asked for them.</summary>
    public const string NotInThisBuild =
        "CushtyUI's developer tools aren't in this build (it was built with -p:CushtyDevTools=false).";
}
