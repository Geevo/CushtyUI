# FeedbackMotion

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: How an element's hover and press feedback moves (see `Element.InstantFeedback` and `Element.FeedbackSpring`).

- `Default`: gpu-cs's feedback curves: quick where the pointer goes, eased on and off from nothing.
- `Instant`: In one frame, as KWin's Breeze buttons change.
- `Spring`: On the element's own spring.
