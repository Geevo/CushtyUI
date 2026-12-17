# Compiles quad.hlsl, blur.hlsl, and clear.hlsl offline. Each OS builds only its own outputs: Windows DXIL (D3D12),
# the others SPIR-V (Vulkan) and MSL (Metal). After a shader change, run it on Windows and on Linux.
# Usage: pwsh src/GpuCs.Platform/Graphics/SdlGpu/Shaders/compile.ps1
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

    if ($env:OS -eq 'Windows_NT') {
        & $dxc -T $s.Profile -E $s.Entry -D $s.Def -O3 -Fo $dxil $src
        if ($LASTEXITCODE) { throw "DXIL compile failed for $base" }
        continue
    }

    & $dxc -spirv "-fspv-target-env=vulkan1.0" -T $s.Profile -E $s.Entry -D $s.Def -O3 -Fo $spv $src
    if ($LASTEXITCODE) { throw "SPIR-V compile failed for $base" }
    if ($spirvCross) {
        & $spirvCross --msl --msl-version 20100 --output $msl $spv
        if ($LASTEXITCODE) { throw "MSL compile failed for $base" }
    } elseif ($naga) {
        & $naga $spv $msl
        if ($LASTEXITCODE) { throw "MSL compile (naga) failed for $base" }
    } else {
        Write-Warning "Skipping MSL for $base (no spirv-cross or naga)"
    }
}

Get-ChildItem $out | Format-Table Name, Length -AutoSize
