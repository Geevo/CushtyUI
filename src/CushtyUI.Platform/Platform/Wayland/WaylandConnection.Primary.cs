using System.Text;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The primary selection (zwp_primary_selection_unstable_v1): the text last selected, in this app or another, that a
/// middle click pastes. Kept as the clipboard is: another app's offer is read through a pipe, ours written to whoever
/// asks.
/// </summary>
internal static unsafe partial class WaylandConnection
{
    public static nint PrimaryDevice;
    private static readonly Dictionary<nint, List<string>> PrimaryOffers = [];
    private static nint s_primaryOffer; // another app's selection; 0 when it's ours or there is none
    private static nint s_primarySource; // ours
    private static string s_primaryText = "";

    private static void OnPrimaryDevice(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // data_offer(new offer): its types come next
                PrimaryOffers[args[0].Pointer] = [];
                Listen(args[0].Pointer, WaylandObject.PrimaryOffer);
                break;
            case 1: // selection(offer or null)
                if (s_primaryOffer != 0 && s_primaryOffer != args[0].Pointer)
                {
                    const uint DestroyOffer = 1;
                    PrimaryOffers.Remove(s_primaryOffer);
                    Wl.Destroy(s_primaryOffer, DestroyOffer);
                }

                s_primaryOffer = args[0].Pointer;
                break;
            default:
                break;
        }
    }

    private static void OnPrimaryOffer(nint offer, uint opcode, WlArgument* args)
    {
        if (opcode == 0 && PrimaryOffers.TryGetValue(offer, out List<string>? types))
        {
            types.Add(Wl.Text((byte*)args[0].Pointer) ?? "");
        }
    }

    private static void OnPrimarySource(nint source, uint opcode, WlArgument* args)
    {
        const uint DestroySource = 1;
        switch (opcode)
        {
            case 0: // send(type, fd)
                WriteAndClose(args[1].Int, s_primaryText);
                break;
            case 1: // cancelled: another app's selection replaced ours
                Wl.Destroy(source, DestroySource);
                if (source == s_primarySource)
                {
                    s_primarySource = 0;
                }

                break;
            default:
                break;
        }
    }

    /// <summary>Offers text as the primary selection; nothing where the compositor has none.</summary>
    public static void SetPrimarySelection(ReadOnlySpan<char> text)
    {
        if (PrimaryManager == 0 || PrimaryDevice == 0)
        {
            return;
        }

        const uint CreateSource = 0, Offer = 0, DestroySource = 1, SetSelection = 0;
        s_primaryText = text.ToString();
        if (s_primarySource != 0)
        {
            Wl.Destroy(s_primarySource, DestroySource);
        }

        s_primarySource = Wl.Create(PrimaryManager, CreateSource, WaylandProtocols.PrimarySource, [default]);
        Listen(s_primarySource, WaylandObject.PrimarySource);
        foreach (string type in (string[])[PlainText, "text/plain", "UTF8_STRING"])
        {
            Wl.RequestText(s_primarySource, Offer, type);
        }

        Wl.Request(PrimaryDevice, SetSelection, [WlArgument.Of(s_primarySource), WlArgument.Of(InputSerial)]);
        Wl.wl_display_flush(Display);
    }

    /// <summary>The primary selection's text into <paramref name="buffer"/>; 0 when there is none.</summary>
    public static int GetPrimarySelection(ref char[] buffer)
    {
        const uint ReceiveRequest = 0;
        string text;
        if (s_primarySource != 0)
        {
            text = s_primaryText; // ours: the compositor would ask us, and we'd wait on ourselves
        }
        else if (s_primaryOffer != 0 && PrimaryOffers.TryGetValue(s_primaryOffer, out List<string>? types)
            && FirstOf(types, PlainText, "text/plain", "UTF8_STRING") is { } type)
        {
            text = Encoding.UTF8.GetString(Receive(s_primaryOffer, type, ReceiveRequest));
        }
        else
        {
            return 0;
        }

        return CopyOut(text, ref buffer);
    }

    private static string? FirstOf(List<string> types, params string[] wanted)
    {
        foreach (string type in wanted)
        {
            if (types.Contains(type))
            {
                return type;
            }
        }

        return null;
    }
}
