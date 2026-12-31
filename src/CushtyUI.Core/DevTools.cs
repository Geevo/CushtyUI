using System.Diagnostics.CodeAnalysis;

namespace CushtyUI;

/// <summary>
/// CushtyUI's tools for people and agents building an app: the headless script (<c>--headless</c>, with <c>check</c>,
/// <c>tree</c>, <c>film</c> and the rest), the script for the real window (<c>--live</c>) and the inspector
/// (Ctrl+Shift+I). What <c>dotnet build</c> and <c>dotnet run</c> make has them, a release build too.
/// <c>dotnet publish</c> leaves them out, so the app people get is smaller and nobody drives it from a script;
/// <c>dotnet publish -p:CushtyDevTools=true</c> keeps them, to debug a published build. <c>CushtyDevTools</c> set to
/// <c>false</c> in the project leaves them out of every build. Set by <c>build/CushtyUI.App.targets</c>.
/// </summary>
public static class DevTools
{
    /// <summary>Whether this build has them. An app published without <c>-p:CushtyDevTools=true</c> doesn't.</summary>
    [FeatureSwitchDefinition("CushtyUI.DevTools")]
    public static bool IsEnabled => !AppContext.TryGetSwitch("CushtyUI.DevTools", out bool on) || on;

    /// <summary>What a build without them says when asked for them, with how to have them.</summary>
    public const string NotInThisBuild =
        "CushtyUI's developer tools aren't in this build: dotnet publish leaves them out. To debug a published app, "
        + "publish it with -p:CushtyDevTools=true.";
}
