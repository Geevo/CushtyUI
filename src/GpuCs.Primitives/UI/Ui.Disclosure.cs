namespace GpuCs.UI;

/// <summary>
/// What a banner or toast tells: its colour, its icon and how it is announced.
/// </summary>
public enum NoticeKind : byte
{
    /// <summary>Information, in the accent colour; read politely.</summary>
    Info,
    /// <summary>Something done; read politely.</summary>
    Success,
    /// <summary>Something that asks for care; read politely.</summary>
    Warning,
    /// <summary>Something that went wrong: read at once, as an alert. An error toast doesn't time out.</summary>
    Error,
    /// <summary>Neither good nor bad, in the muted text colour: a badge for Away, Draft or Archived.</summary>
    Neutral,
}

public sealed partial class Ui<TMsg>
{
    /// <summary>Element id used for a notice's text label.</summary>
    public const string NoticeTextKey = "gpu-cs.notice.text";

    /// <summary>Width of a toast (logical px), less when the window is narrower.</summary>
    public const float ToastWidth = 360;

    /// <summary>The colour of a notice of <paramref name="kind"/> in the current theme.</summary>
    public ColorF NoticeColor(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => Theme.Success,
        NoticeKind.Warning => Theme.Warning,
        NoticeKind.Error => Theme.Error,
        NoticeKind.Neutral => Theme.MutedText,
        _ => Theme.Accent,
    };

    // Closing a banner: its close button goes after the actions the page added (whatever OnClose the page set), and
    // in a banner of the page's own words, the first thing the page put in it takes the room the actions leave.
    private void CloseBanner(int banner)
    {
        CloseButtonLast(banner);
        GrowBannerWords(banner);
    }

    private void CloseButtonLast(int banner)
    {
        ref ElementDesc<TMsg> bannerDesc = ref Items[banner];
        int previous = -1;
        for (int child = bannerDesc.FirstChild; child >= 0; previous = child, child = Items[child].NextSibling)
        {
            if (Items[child].Part != ControlPart.BannerClose)
            {
                continue;
            }

            if (Items[child].NextSibling < 0)
            {
                return; // already last
            }

            if (previous < 0)
            {
                bannerDesc.FirstChild = Items[child].NextSibling;
            }
            else
            {
                Items[previous].NextSibling = Items[child].NextSibling;
            }

            Items[bannerDesc.LastChild].NextSibling = child;
            Items[child].NextSibling = -1;
            bannerDesc.LastChild = child;
            return;
        }
    }

    private void GrowBannerWords(int banner)
    {
        ref ElementDesc<TMsg> bannerDesc = ref Items[banner];
        if (bannerDesc.LabelledBy != 0 || bannerDesc.FirstChild < 0)
        {
            return;
        }

        int words = Items[bannerDesc.FirstChild].NextSibling; // after the icon
        if (words < 0 || Items[words].Part == ControlPart.BannerClose)
        {
            return;
        }

        ref LayoutStyle layout = ref Items[words].Layout;
        if (layout.Grow == 0 && layout.Width.Kind == SizeKind.Auto)
        {
            layout.Grow = 1;
            layout.Shrink = true;
        }
    }
}
