namespace GpuCs.UI;

// Field layout constants and Field() close hook.
public sealed partial class Ui<TMsg>
{
    /// <summary>Size of the colour picker's saturation and brightness square, in logical px.</summary>
    public const float ColorPadWidth = 216, ColorPadHeight = 148;

    // Closing a field: its control takes the label and the error, and the message or hint goes under it.
    private void CloseField(int field)
    {
        ref ElementDesc<TMsg> fieldDesc = ref Items[field];
        string label = fieldDesc.FieldLabel!;
        string? error = fieldDesc.FieldError, hint = fieldDesc.FieldHint;
        int control = fieldDesc.FirstChild;
        if (control >= 0)
        {
            ref ElementDesc<TMsg> controlDesc = ref Items[control];
            if (controlDesc.Label == null && controlDesc.LabelLength == 0 || controlDesc.LabelIsFallback)
            {
                controlDesc.Label = label;
                controlDesc.LabelIsFallback = false;
            }

            if (error != null)
            {
                controlDesc.Invalid = true;
                controlDesc.Paint.BorderColor = Theme.Error;
                controlDesc.Paint.BorderWidth = MathF.Max(1, controlDesc.Paint.BorderWidth);
                controlDesc.Description ??= error;
            }
            else if (hint != null)
            {
                controlDesc.Description ??= hint;
            }
        }

        // The label, made last and moved first (paths are by key, so order doesn't change identity).
        int index = Text(label).Id("gpu-cs.field.label").FontSize(Theme.FontSize - 1).Bold().Index;
        // Taken again: adding elements since may have grown the arena.
        fieldDesc = ref Items[field];
        if (fieldDesc.FirstChild != index)
        {
            int previous = fieldDesc.FirstChild;
            while (Items[previous].NextSibling != index)
            {
                previous = Items[previous].NextSibling;
            }

            Items[previous].NextSibling = -1;
            fieldDesc.LastChild = previous;
            Items[index].NextSibling = fieldDesc.FirstChild;
            fieldDesc.FirstChild = index;
        }

        if (error != null)
        {
            Element<TMsg> element = Text(error).Id("gpu-cs.field.error").FontSize(Theme.FontSize - 1)
                .TextColor(Theme.Readable(Theme.Error)).Wrap();
            Items[element.Index].RevealOnAppear = true;
        }
        else if (hint != null)
        {
            Text(hint).Id("gpu-cs.field.hint").FontSize(Theme.FontSize - 1).TextColor(Theme.MutedText).Wrap();
        }
    }
}
