; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CUSHTY001 | CushtyUI | Warning | A string built every render
CUSHTY002 | CushtyUI | Info | A colour that isn't the theme's
CUSHTY003 | CushtyUI | Warning | Use Share() to split a row evenly
CUSHTY004 | CushtyUI | Warning | An element made in a loop without a key
CUSHTY005 | CushtyUI | Warning | A button with only an icon and no name
CUSHTY006 | CushtyUI | Error | A [Command] method that can't be made a command
CUSHTY007 | CushtyUI | Warning | A lambda that allocates every render
CUSHTY009 | CushtyUI | Warning | A container opened without a using
CUSHTY011 | CushtyUI | Warning | A page member named as one of the page's calls
CUSHTY012 | CushtyUI | Warning | A container kept as an Element
CUSHTY013 | CushtyUI | Warning | A command given the window's context
CUSHTY014 | CushtyUI | Warning | Async work started in a page's constructor
CUSHTY015 | CushtyUI | Warning | Waiting on a task on the app thread
CUSHTY016 | CushtyUI | Warning | A second Content in one render
CUSHTY017 | CushtyUI | Error | A translated key the source language doesn't have
CUSHTY018 | CushtyUI | Error | A line of a Strings file that can't be used
CUSHTY019 | CushtyUI | Warning | A translation that lacks some of the source language's keys
CUSHTY020 | CushtyUI | Warning | A plural key that lacks a form its language uses
CUSHTY021 | CushtyUI | Warning | A hole's format that doesn't suit its type
CUSHTY022 | CushtyUI | Info | Words a person reads that aren't translated
CUSHTY023 | CushtyUI | Info | A sentence made of two keys
