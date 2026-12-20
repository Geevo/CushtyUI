using System.Reflection;
using GpuCs.UI;

namespace GpuCs.Tests;

// What a command can call on the app it can call on a page or view too, by the same name and with the same values
// (less the UiContext the app's own takes first): a page awaiting a file dialog, focusing a field or scrolling a
// list writes it as the app does. One added to the app alone fails here until its view twin is added, or it's
// named below as the app's own.
public class ViewCallsTests
{
    // The app's alone: its settings for the window (a page reads Colors, not Theme), the tree and what a host,
    // the inspector or a screen reader drives, and Invalidate, which a command needs no more than a page does.
    private static readonly HashSet<string> AppsOwn =
    [
        "Theme", "FollowsSystemTheme", "Motion", "TooltipDelay", "MiddleClickScrolls", "RightClickGoesOnPastMenus",
        "Spelling", "Tree", "SemanticTree", "SemanticActions", "RenderStats", "Invalidate",
        "Inspector", "InspectorShortcut", "OpenInspector", "CloseInspector",
    ];

    [Test]
    public async Task EveryCallACommandMakesOnTheAppAViewMakesToo()
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type app = typeof(UiApp<Command>);
        HashSet<string> view = [.. typeof(UiView<Command>).GetMethods(Any)
            .Where(method => method.IsPublic || method.IsFamily)
            .Select(method => Signature(method, false))];
        HashSet<string> viewProperties =
            [.. typeof(UiView<Command>).GetProperties(Any).Select(property => property.Name)];
        List<string> missing = [];
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in app.GetMethods(Own))
        {
            string signature = Signature(method, true);
            bool viewHasIt = view.Contains(signature) || AppsOwn.Contains(method.Name);
            if (!method.IsSpecialName && !method.IsVirtual && !viewHasIt)
            {
                missing.Add(signature);
            }
        }

        foreach (PropertyInfo property in app.GetProperties(Own))
        {
            if (!viewProperties.Contains(property.Name) && !AppsOwn.Contains(property.Name))
            {
                missing.Add(property.Name);
            }
        }

        missing.Sort(StringComparer.Ordinal);
        await Assert.That(string.Join("\n", missing.Distinct())).IsEqualTo("");
    }

    private static string Signature(MethodInfo method, bool dropContext)
    {
        IEnumerable<ParameterInfo> values = method.GetParameters();
        if (dropContext && method.GetParameters() is [{ ParameterType.Name: "UiContext" }, ..])
        {
            values = values.Skip(1);
        }

        return $"{method.Name}({string.Join(", ", values.Select(value => value.ParameterType.Name))})";
    }
}
