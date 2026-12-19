# gpu-cs

Desktop apps in C#, drawn on the GPU and published with NativeAOT as one executable.

One package, with every renderer and the native libraries in it, so there is nothing else to install or build. An app
inherits one of:

- `App`, with the components: buttons, fields, lists, dialogs and the rest.
- `UiApp`, without them, to make its own from rows, columns, text, images and input. NativeAOT leaves out what an app
  doesn't use.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="GpuCs" Version="0.1.0-dev" />
  </ItemGroup>
</Project>
```

```csharp
return DesktopHost.Run(new HelloApp(), new WindowOptions { Title = "Hello", Width = 480, Height = 320 });

public sealed partial class HelloApp : App
{
    private int _count;

    protected override void Render()
    {
        using (Content("Hello").Pad(24).Gap(12))
        {
            Text($"Clicked {_count} times").Title();
            Button("Click", ClickCommand, ButtonKind.Primary);
        }
    }

    [Command]
    private void Click()
    {
        _count++;
    }
}
```

`dotnet run` starts it. `dotnet publish -r win-x64` makes one executable with the native libraries linked in, which
needs the C++ build tools NativeAOT asks for.
