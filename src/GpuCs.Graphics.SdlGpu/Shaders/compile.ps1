# Compiles quad.hlsl, blur.hlsl, and clear.hlsl offline into DXIL (D3D12), SPIR-V (Vulkan), and MSL (Metal).
# Usage: pwsh src/GpuCs.Graphics.SdlGpu/Shaders/compile.ps1
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$out = Join-Path $dir "Compiled"
New-Item -ItemType Directory -Force $out | Out-Null

$dxc = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\dxc.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $dxc) {
    $dxc = (Get-Command dxc -ErrorAction Stop).Source
}
Write-Host "Using dxc: $dxc"

$spirvCross = Get-Command spirv-cross -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
$naga = Get-Command naga -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source

$shaders = @(
    @{ Name = 'quad';  Stage = 'vert'; Profile = 'vs_6_0'; Entry = 'vs_main'; Def = 'VERTEX' },
    @{ Name = 'quad';  Stage = 'frag'; Profile = 'ps_6_0'; Entry = 'fs_main'; Def = 'FRAGMENT' },
    @{ Name = 'blur';  Stage = 'vert'; Profile = 'vs_6_0'; Entry = 'vs_main'; Def = 'VERTEX' },
    @{ Name = 'blur';  Stage = 'frag'; Profile = 'ps_6_0'; Entry = 'fs_main'; Def = 'FRAGMENT' },
    @{ Name = 'clear'; Stage = 'vert'; Profile = 'vs_6_0'; Entry = 'vs_main'; Def = 'VERTEX' },
    @{ Name = 'clear'; Stage = 'frag'; Profile = 'ps_6_0'; Entry = 'fs_main'; Def = 'FRAGMENT' }
)

foreach ($s in $shaders) {
    $src = Join-Path $dir "$($s.Name).hlsl"
    $base = "$($s.Name).$($s.Stage)"
    $dxil = Join-Path $out "$base.dxil"
    $spv  = Join-Path $out "$base.spv"
    $msl  = Join-Path $out "$base.msl"

    & $dxc -T $s.Profile -E $s.Entry -D $s.Def -O3 -Fo $dxil $src
    if ($LASTEXITCODE) { throw "DXIL compile failed for $base" }

    $spvOut = & $dxc -spirv -fspv-target-env=vulkan1.0 -T $s.Profile -E $s.Entry -D $s.Def -O3 -Fo $spv $src 2>&1
    if ($LASTEXITCODE -ne 0) {
        if ("$spvOut" -match "SPIR-V CodeGen not available") {
            Write-Warning "Skipping SPIR-V for $base (Windows SDK dxc lacks SPIR-V codegen; use Microsoft DXC release or shadercross for .spv/.msl)"
        } else {
            Write-Error "$spvOut"
            throw "SPIR-V compile failed for $base"
        }
    } elseif ($spirvCross) {
        & $spirvCross --msl --msl-version 20100 --output $msl $spv
        if ($LASTEXITCODE) { throw "MSL compile failed for $base" }
    } elseif ($naga) {
        & $naga $spv $msl
        if ($LASTEXITCODE) { throw "MSL compile (naga) failed for $base" }
    }
}

Get-ChildItem $out | Format-Table Name, Length -AutoSize
