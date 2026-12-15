"""Compiles the SdlGpu renderer's shaders for D3D11 (shader model 5.0) with the Windows SDK's fxc.

The sources are shared. SM 5.0 has no register spaces and no select(), so both are rewritten on the way in.
Usage, on Windows: python src/GpuCs.Graphics.D3D11/Shaders/compile.py
"""
import glob
import pathlib
import re
import subprocess
import tempfile

here = pathlib.Path(__file__).parent
sources = here.parent.parent / "GpuCs.Graphics.SdlGpu" / "Shaders"
fxc = sorted(glob.glob(r"C:/Program Files (x86)/Windows Kits/10/bin/*/x64/fxc.exe"))[-1]
with tempfile.TemporaryDirectory() as work:
    for name in ("quad", "blur", "clear"):
        text = re.sub(r",\s*space\d", "", (sources / f"{name}.hlsl").read_text(encoding="utf-8"))
        source = pathlib.Path(work) / f"{name}.hlsl"
        source.write_text("#define select(c, a, b) ((c) ? (a) : (b))\n#line 1\n" + text, encoding="utf-8")
        for stage, profile, entry, define in (
                ("vert", "vs_5_0", "vs_main", "VERTEX"), ("frag", "ps_5_0", "fs_main", "FRAGMENT")):
            subprocess.run(
                [fxc, "/nologo", "/T", profile, "/E", entry, "/D", f"{define}=1", "/O3", "/Qstrip_debug",
                 "/Qstrip_reflect", "/Fo", str(here / f"{name}.{stage}.dxbc"), str(source)], check=True)
