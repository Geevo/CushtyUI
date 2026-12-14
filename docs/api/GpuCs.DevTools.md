# DevTools

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs](GpuCs.md). Static class: gpu-cs's tools for people and agents building an app: the headless script (`--headless`, with `check`, `tree`, `film` and the rest) and the inspector (Ctrl+Shift+I). Every build has them, published ones too, so an agent can drive the very binary that ships. In a `dotnet publish` build they wait to be asked for: `--headless` is asking, and the inspector's shortcut works only with `GPUCS_DEVTOOLS=1` set, so a person using the app never opens it by accident. `-p:GpuCsDevTools=true` makes a published build behave as `dotnet run` does; `-p:GpuCsDevTools=false` leaves them out of any build, and the trimmer removes them (about 450 KB of the Gallery). Set by `build/GpuCs.App.targets`.

- `bool IsEnabled { get; }`: Whether the build has them: false only with `-p:GpuCsDevTools=false`.
- `bool IsOn { get; }`: Whether they're on without being asked for, as in `dotnet build` and `dotnet run`: the inspector's shortcut works. A published build needs `GPUCS_DEVTOOLS=1` in the environment.
- `string NotInThisBuild = "gpu-cs's developer tools aren't in this build (it was built with -p:GpuCsDevTools=false)."`: What a build without them says when asked for them.
