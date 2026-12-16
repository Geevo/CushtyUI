# gpu-cs

Desktop apps in C#, drawn on the GPU and published with NativeAOT as one executable.

- `GpuCs` is everything: the components (buttons, fields, lists, dialogs, themes) and what they are drawn with.
- `GpuCs.Primitives` is the same without the components, for an app that makes its own from rows, columns, text,
  images and input.

Both bring every renderer and the native libraries, so there is nothing else to install or build.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="GpuCs" Version="0.1.0-dev" />
  </ItemGroup>
</Project>
```

```csharp
return DesktopHost.Run(new HelloApp(), new DesktopOptions { Title = "Hello", Width = 480, Height = 320 });

public sealed partial class HelloApp : ComponentApp
{
    private int _count;

    protected override void Render()
    {
        using (Column().Grow().Pad(24).Gap(12))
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
