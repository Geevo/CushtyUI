using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Xml.Linq;
using CushtyUI.Hosting;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

/// <summary>
/// The help an editor shows beside a call. The build fails on a public member with none (CS1591), but takes an
/// <c>inheritdoc</c> for help wherever it leads: one that leads nowhere shows nothing, and no build says so.
/// </summary>
public class HelpTests
{
    private static readonly string[] Pages = ["App", "App`1", "View", "View`1", "UiApp`1", "UiView`1", "Ui`1"];

    private static readonly Assembly[] Libraries =
    [
        typeof(Keys).Assembly, typeof(Role).Assembly, typeof(SliderState).Assembly, typeof(HeadlessHost).Assembly,
    ];

    [Test]
    public async Task EveryMemberHasHelp()
    {
        if (Allocations.Measured)
        {
            Skip.Test("a published build is trimmed: reflection misses members the code never calls");
        }

        Dictionary<string, XElement> members = Documented();
        List<string> calls = [.. members.Keys.Where(IsPageCall)];
        await Assert.That(calls.Count).IsGreaterThan(500);
        // A '#' inside a name is an interface's member written out in full, which only that interface's users see.
        IEnumerable<string> shown = members.Keys.Where(member => !member.Replace("#ctor", "").Contains('#'));
        await Assert.That(shown.Where(member => !HasSummary(member, members) && IsVisible(member))).IsEmpty();
    }

    // SDL is the tests' alone, to compare drawings with: neither a name nor a line of help offers it to an app.
    [Test]
    public async Task AppsSeeNothingOfSdl()
    {
        if (Allocations.Measured)
        {
            Skip.Test("a published build is trimmed: reflection misses members the code never calls");
        }

        IEnumerable<string> naming = Documented()
            .Where(member => member.Value.ToString().Contains("SDL", StringComparison.OrdinalIgnoreCase))
            .Select(member => member.Key);
        await Assert.That(naming.Where(IsVisible)).IsEmpty();
    }

    private static readonly string[] AppLibraries =
        ["CushtyUI", "CushtyUI.Core", "CushtyUI.Components", "CushtyUI.Hosting"];

    // Every member of the libraries an app uses that has help of its own or takes another's, by its documentation id.
    private static Dictionary<string, XElement> Documented()
    {
        var members = new Dictionary<string, XElement>();
        foreach (string library in AppLibraries)
        {
            string file = Path.Combine(AppContext.BaseDirectory, library + ".xml");
            foreach (XElement member in XDocument.Load(file).Descendants("member"))
            {
                members[member.Attribute("name")!.Value] = member;
            }
        }

        return members;
    }

    private static bool IsPageCall(string member) =>
        Pages.Any(page => member.StartsWith($"M:CushtyUI.{page}.", StringComparison.Ordinal));

    private static bool HasSummary(string name, Dictionary<string, XElement> members)
    {
        const int MOST_STEPS = 5;
        for (int step = 0; step < MOST_STEPS && members.TryGetValue(name, out XElement? member); step++)
        {
            if (member.Element("summary") != null)
            {
                return true;
            }

            if (member.Element("inheritdoc") is not { } inherited)
            {
                return false;
            }

            string? cref = inherited.Attribute("cref")?.Value;
            if (cref == null)
            {
                return BaseHasSummary(name, members);
            }

            // An app's editor sees no internal member, so it can't show its help either.
            if (!IsVisible(cref))
            {
                return false;
            }

            name = cref;
        }

        return false;
    }

    // Whether an app sees the member with this documentation id: it and its type are public or protected.
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "A published build skips the test.")]
    private static bool IsVisible(string member)
    {
        string path = member[2..].Split('(')[0];
        if (member[0] == 'T')
        {
            return TypeOf(path) is not { IsVisible: false };
        }

        int dot = path.LastIndexOf('.');
        string name = path[(dot + 1)..].Split('`')[0].Replace("#ctor", ".ctor");
        if (TypeOf(path[..dot]) is not { } type)
        {
            return true;
        }

        const BindingFlags ALL =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        return type.IsVisible && type.GetMember(name, ALL).Any(found => found switch
        {
            MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
            FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
            PropertyInfo property => property.GetAccessors(nonPublic: true)
                .Any(method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly),
            _ => true,
        });
    }

    // A nested type's id has a dot where reflection has a plus.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "A published build skips the test.")]
    private static Type? TypeOf(string path)
    {
        for (string name = path; ;)
        {
            if (Libraries.Select(library => library.GetType(name)).FirstOrDefault(found => found != null) is { } type)
            {
                return type;
            }

            int dot = name.LastIndexOf('.');
            if (dot < 0)
            {
                return null;
            }

            name = $"{name[..dot]}+{name[(dot + 1)..]}";
        }
    }

    // An inheritdoc with no cref takes the help of what the member overrides or implements: found by its name in the
    // types its own is made from. One of .NET's has help of its own.
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "A published build skips the test.")]
    private static bool BaseHasSummary(string member, Dictionary<string, XElement> members)
    {
        string path = member[2..].Split('(')[0];
        int dot = path.LastIndexOf('.');
        string name = path[(dot + 1)..].Split('`')[0];
        if (TypeOf(path[..dot]) is not { } type)
        {
            return false;
        }

        foreach (Type from in BasesOf(type))
        {
            bool ours = Libraries.Contains(from.Assembly);
            if (!from.IsVisible)
            {
                continue;
            }

            string prefix = $"{member[..2]}{from.FullName}.{name}";
            if (ours && members.Any(found => found.Key.Split('(')[0] is var id
                && (id == prefix || id.StartsWith(prefix + "``", StringComparison.Ordinal))
                && found.Value.Element("summary") != null))
            {
                return true;
            }

            if (!ours && from.GetMember(name).Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "A published build skips the test.")]
    private static IEnumerable<Type> BasesOf(Type type)
    {
        for (Type? from = type.BaseType; from != null; from = from.BaseType)
        {
            yield return from.IsGenericType ? from.GetGenericTypeDefinition() : from;
        }

        foreach (Type from in type.GetInterfaces())
        {
            yield return from.IsGenericType ? from.GetGenericTypeDefinition() : from;
        }
    }
}
