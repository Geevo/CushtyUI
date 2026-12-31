# Contributing

Thanks for wanting to help. Bug reports, fixes and ideas are all welcome.

## Reporting a bug

Say what you did, what you expected and what happened, with your OS and GPU. If it's on a page, the headless
script can show it without a screenshot: `--headless -c "...; check; tree"` with what it printed.

## A Mac, or an AMD GPU

Nobody working on CushtyUI has either: macOS has run only in CI, on Apple Silicon, and AMD only on users' own PCs.
Running `dotnet run --project samples/Gallery` there and saying what looks or feels wrong is a real help.

## Changing the code

1. Build and test as [AGENTS.md](AGENTS.md) describes. It's written for coding agents, and it's the quickest way in
   for people too.
2. Add a test that fails without your change.
3. Run the tests: `dotnet run --project tests/CushtyUI.Tests -c Release`. Those that compare with FreeType, HarfBuzz
   and SDL skip themselves, as the builds they compare with aren't published.
4. Keep the build clean: warnings are errors, and the analyzers and `.editorconfig` set the style.
5. If the change is meant to be fast or allocation-free, measure it on a published NativeAOT build and say what you
   measured.

### Features nobody uses are trimmed out

Every feature is on by default, and the NativeAOT compiler trims out what an app doesn't use. Make a best effort to
write a new feature so that it can be trimmed, where it makes sense: a few KB is little alone, but it adds up when every
app carries it. If trimming it would make the code harder to follow for a small saving, leave it and say so in the pull
request.

- The compiler keeps any code it can see a call to, even behind an `if` that is never true. So the way into a feature is
  best as something only the app writes, such as an option it sets or an object it creates.
- `DesktopOptions.Icon` is an example: only setting it brings in the image decoders, so an app with no icon or images
  has none.
- To check, publish an app that doesn't use the feature with NativeAOT, with and without your change, and compare the
  two sizes. Put both in the pull request.

Commit messages are a short subject line, then at most a few lines on what changed and what was measured.

## Releasing

Set `Version` in `Directory.Build.props` and in the docs' and the template's package references (a test holds them
together), merge, then tag it: `git tag v0.1.0 && git push origin v0.1.0`. `release.yml` tests it and publishes both
packages to nuget.org. Run by hand from the Actions page, it builds the same packages and publishes nothing.

## Licence

CushtyUI is under the [MIT licence](LICENSE). By contributing, you agree that your contribution is under it too
(a change to the two `HunspellDictionary` files is under theirs, MPL 1.1).
