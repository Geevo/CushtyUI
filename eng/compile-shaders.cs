// Compiles the shaders, src/CushtyUI.Platform/Graphics/SdlGpu/Shaders/*.hlsl, for the renderers that take them
// compiled.
//
// Each system builds its own, so after a change to a shader run this on Windows and on Linux, and
// eng/gles-shaders.cs on either:
//   Windows  DXBC (Direct3D 11) and DXIL (Direct3D 12), with the Windows SDK's fxc and dxc
//   Linux    SPIR-V (Vulkan), with dxc
// Metal's, Compiled/*.msl, are ported by hand and not written here: MslShaderTests fails until they follow a change.
// It is checked in, so a build needs none of these. From the repository root:
//   dotnet run eng/compile-shaders.cs
using System.Diagnostics;
using System.Text.RegularExpressions;

const string Sources = "src/CushtyUI.Platform/Graphics/SdlGpu/Shaders";
const string Compiled = $"{Sources}/Compiled";
const string Direct3D11 = "src/CushtyUI.Platform/Graphics/D3D11/Shaders";

string[] shaders = ["quad", "blur", "clear"];
Stage[] stages = [new("vert", "vs", "vs_main", "VERTEX"), new("frag", "ps", "fs_main", "FRAGMENT")];

if (OperatingSystem.IsWindows())
{
    CompileDxbc();
    CompileDxil();
}
else
{
    CompileSpirv();
}

// Shader model 5.0 has no register spaces and no select(), so both are rewritten on the way in.
void CompileDxbc()
{
    string fxc = SdkTool("fxc.exe") ?? throw new FileNotFoundException("The Windows SDK's fxc isn't installed.");
    string work = Directory.CreateTempSubdirectory("cushtyui-shaders-").FullName;
    try
    {
        foreach (string shader in shaders)
        {
            string text = Regex.Replace(File.ReadAllText($"{Sources}/{shader}.hlsl"), @",\s*space\d", "");
            string source = Path.Combine(work, $"{shader}.hlsl");
            File.WriteAllText(source, "#define select(c, a, b) ((c) ? (a) : (b))\n#line 1\n" + text);
            foreach (Stage stage in stages)
            {
                Make(
                    $"{Direct3D11}/{shader}.{stage.Name}.dxbc",
                    fxc,
                    [
                        "/nologo", "/T", $"{stage.Profile}_5_0", "/E", stage.Entry, "/D", $"{stage.Define}=1",
                        "/D", "DDS_D3D11=1", "/O3",
                        "/Qstrip_debug", "/Qstrip_reflect", "/Fo", $"{Direct3D11}/{shader}.{stage.Name}.dxbc", source,
                    ]);
            }
        }
    }
    finally
    {
        Directory.Delete(work, recursive: true);
    }
}

void CompileDxil()
{
    string dxc = SdkTool("dxc.exe") ?? "dxc";
    foreach (string shader in shaders)
    {
        foreach (Stage stage in stages)
        {
            string output = $"{Compiled}/{shader}.{stage.Name}.dxil";
            Make(output, dxc, [.. DxcArguments(shader, stage), "-Fo", output, $"{Sources}/{shader}.hlsl"]);
        }
    }
}

void CompileSpirv()
{
    foreach (string shader in shaders)
    {
        foreach (Stage stage in stages)
        {
            string output = $"{Compiled}/{shader}.{stage.Name}.spv";
            string[] target = ["-spirv", "-fspv-target-env=vulkan1.0"];
            Make(
                output,
                "dxc",
                [.. target, .. DxcArguments(shader, stage), "-Fo", output, $"{Sources}/{shader}.hlsl"]);
        }
    }
}

static string[] DxcArguments(string shader, Stage stage) =>
    ["-T", $"{stage.Profile}_6_0", "-E", stage.Entry, "-D", stage.Define, "-O3"];

// The newest installed Windows SDK's tool, or null.
static string? SdkTool(string name)
{
    const string Sdks = @"C:\Program Files (x86)\Windows Kits\10\bin";
    return !Directory.Exists(Sdks)
        ? null
        : Directory.GetDirectories(Sdks, "10.*")
            .Select(sdk => Path.Combine(sdk, "x64", name))
            .Where(File.Exists)
            .MaxBy(tool => Version.Parse(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(tool))!)));
}

// Runs a compiler that writes the output, and says how big it is. What it prints is shown only when it fails.
static void Make(string output, string tool, string[] arguments)
{
    var start = new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
    using Process process = Process.Start(start)!;
    Task<string> errors = process.StandardError.ReadToEndAsync();
    string printed = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        Console.Error.WriteLine($"{tool} {string.Join(' ', arguments)}\n{printed}{errors.Result}");
        Environment.Exit(process.ExitCode);
    }

    Console.WriteLine($"{output}: {new FileInfo(output).Length:N0} bytes");
}

// A stage's name in the files, its shader model without the version, its entry point and the macro that turns it on.
internal sealed record Stage(string Name, string Profile, string Entry, string Define);
