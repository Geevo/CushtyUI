; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
GPUCS001 | GpuCs | Warning | A string built every render
GPUCS002 | GpuCs | Info | A colour that isn't the theme's
GPUCS003 | GpuCs | Warning | Use Share() to split a row evenly
GPUCS004 | GpuCs | Warning | An element made in a loop without a key
GPUCS005 | GpuCs | Warning | A button with only an icon and no name
GPUCS006 | GpuCs | Error | A [Command] method that can't be made a command
GPUCS007 | GpuCs | Warning | A lambda that allocates every render
GPUCS009 | GpuCs | Warning | A container opened without a using
GPUCS010 | GpuCs | Warning | A setting that can stay in the chain
GPUCS011 | GpuCs | Warning | A page member named as one of the page's calls
GPUCS012 | GpuCs | Warning | A container kept as an Element
GPUCS013 | GpuCs | Warning | A command given the window's context
GPUCS014 | GpuCs | Warning | Async work started in a page's constructor
GPUCS015 | GpuCs | Warning | Waiting on a task on the app thread
GPUCS016 | GpuCs | Warning | A second Content in one render
GPUCS017 | GpuCs | Error | A translated key the source language doesn't have
GPUCS018 | GpuCs | Error | A line of a Strings file that can't be used
GPUCS019 | GpuCs | Warning | A translation that lacks some of the source language's keys
GPUCS020 | GpuCs | Warning | A plural key that lacks a form its language uses
GPUCS021 | GpuCs | Warning | A hole's format that doesn't suit its type
GPUCS022 | GpuCs | Info | Words a person reads that aren't translated
GPUCS023 | GpuCs | Info | A sentence made of two keys
