using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace CushtyUI.Platform.Uia;

// The COM interfaces UI Automation asks a provider for (uiautomationcore.h / UIAutomationCore.idl), declared for
// .NET's source-generated COM so they are NativeAOT safe. The order of the methods is the order of the vtable.

[GeneratedComInterface, Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c")]
internal partial interface IRawElementProviderSimple
{
    int GetProviderOptions();

    [return: MarshalAs(UnmanagedType.Interface)]
    object? GetPatternProvider(int patternId);

    ComVariant GetPropertyValue(int propertyId);
    IRawElementProviderSimple? GetHostRawElementProvider();
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public double Left, Top, Width, Height;
}

[GeneratedComInterface, Guid("f7063da8-8359-439c-9297-bbc5299a7d87")]
internal partial interface IRawElementProviderFragment
{
    IRawElementProviderFragment? Navigate(int direction);
    nint GetRuntimeId();                 // a SAFEARRAY of int
    UiaRect GetBoundingRectangle();
    nint GetEmbeddedFragmentRoots();     // a SAFEARRAY of IRawElementProviderFragment, or null
    void SetFocus();
    IRawElementProviderFragmentRoot? GetFragmentRoot();
}

[GeneratedComInterface, Guid("620ce2a5-ab8f-40a9-86cb-de3c75599b58")]
internal partial interface IRawElementProviderFragmentRoot
{
    IRawElementProviderFragment? ElementProviderFromPoint(double x, double y);
    IRawElementProviderFragment? GetFocus();
}

[GeneratedComInterface, Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2")]
internal partial interface IInvokeProvider
{
    void Invoke();
}

[GeneratedComInterface, Guid("56d00bd0-c4f4-433c-a836-1a52a57e0892")]
internal partial interface IToggleProvider
{
    void Toggle();
    int GetToggleState();
}

[GeneratedComInterface, Guid("c7935180-6fb3-4201-b174-7df73adbf64a")]
internal partial interface IValueProvider
{
    void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string GetValue();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetIsReadOnly();
}

[GeneratedComInterface, Guid("36dc7aef-33e6-4691-afe1-2be7274b3d33")]
internal partial interface IRangeValueProvider
{
    void SetValue(double value);
    double GetValue();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetIsReadOnly();
    double GetMaximum();
    double GetMinimum();
    double GetLargeChange();
    double GetSmallChange();
}

[GeneratedComInterface, Guid("2acad808-b2d4-452d-a407-91ff1ad167b2")]
internal partial interface ISelectionItemProvider
{
    void Select();
    void AddToSelection();
    void RemoveFromSelection();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetIsSelected();
    IRawElementProviderSimple? GetSelectionContainer();
}

[GeneratedComInterface, Guid("d847d3a5-cab0-4a98-8c32-ecb45c59ad24")]
internal partial interface IExpandCollapseProvider
{
    void Expand();
    void Collapse();
    int GetExpandCollapseState();
}

internal static partial class UiaNative
{
    public const int GetObjectMessage = 0x003D; // WM_GETOBJECT
    public const int UiaRootObjectId = -25;
    public const int ProviderOptionsServerSide = 0x2;

    [LibraryImport("uiautomationcore.dll")]
    public static partial nint UiaReturnRawElementProvider(
        nint window, nint wParam, nint lParam, IRawElementProviderSimple? provider);

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaHostProviderFromHwnd(nint window, out IRawElementProviderSimple? provider);

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaRaiseAutomationEvent(IRawElementProviderSimple provider, int eventId);

    [LibraryImport("uiautomationcore.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UiaClientsAreListening();

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaDisconnectProvider(IRawElementProviderSimple provider);

    // A language's Windows locale id from its BCP 47 tag ("ar", "fr-CA"); 0 for one it doesn't know.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int LocaleNameToLCID(string name, uint flags);

    [LibraryImport("oleaut32.dll")]
    public static partial nint SafeArrayCreateVector(ushort variantType, int lowerBound, uint elements);

    [LibraryImport("oleaut32.dll")]
    public static unsafe partial int SafeArrayPutElement(nint array, int* index, void* value);

    /// <summary>A SAFEARRAY of the ints, for a fragment's runtime id.</summary>
    public static unsafe nint IntArray(ReadOnlySpan<int> values)
    {
        nint array = SafeArrayCreateVector(3 /* VT_I4 */, 0, (uint)values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            int index = i;
            int value = values[i];
            SafeArrayPutElement(array, &index, &value);
        }

        return array;
    }

    // UIA_ ids (UIAutomationClient.h).
    public const int EventFocusChanged = 20005;
    public const int EventStructureChanged = 20002;
    public const int PatternInvoke = 10000;
    public const int PatternValue = 10002;
    public const int PatternRangeValue = 10003;
    public const int PatternExpandCollapse = 10005;
    public const int PatternSelectionItem = 10010;
    public const int PatternToggle = 10015;
}
