param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'

# Locate fxc.exe from installed Windows 10/11 SDK
$fxc = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "fxc.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\fxc\.exe$' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $fxc) {
    throw "fxc.exe not found in Windows Kits. Install the Windows 10/11 SDK to recompile HLSL shaders."
}

Write-Host "Using FXC: $fxc"

$shadersDir = Join-Path $ProjectRoot "Shaders"
$outFile = Join-Path $ProjectRoot "CompiledShaders.cs"
$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("HdrJxrShaders_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

$jobs = @(
    @{ Name = "WallpaperVS"; File = "Wallpaper.hlsl"; Entry = "VSMain"; Profile = "vs_5_0" },
    @{ Name = "WallpaperPS"; File = "Wallpaper.hlsl"; Entry = "PSMain"; Profile = "ps_5_0" },
    @{ Name = "ToneMapVS";   File = "ToneMap.hlsl";   Entry = "VSMain"; Profile = "vs_5_0" },
    @{ Name = "ToneMapPS";   File = "ToneMap.hlsl";   Entry = "PSMain"; Profile = "ps_5_0" },
    @{ Name = "MenuGlowVS";  File = "MenuGlow.hlsl";  Entry = "VSMain"; Profile = "vs_5_0" },
    @{ Name = "MenuGlowPS";  File = "MenuGlow.hlsl";  Entry = "PSMain"; Profile = "ps_5_0" }
)

try {
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("using System;")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("namespace HdrJxrWallpaper;")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("// Precompiled DXBC bytecode (SM 5.0, /O3) generated from Shaders/*.hlsl by scripts/Compile-Shaders.ps1.")
    [void]$sb.AppendLine("// Eliminates runtime d3dcompiler_47.dll dependency and startup shader compilation overhead.")
    [void]$sb.AppendLine("internal static class CompiledShaders")
    [void]$sb.AppendLine("{")

    foreach ($job in $jobs) {
        $src = Join-Path $shadersDir $job.File
        $cso = Join-Path $tmpDir ($job.Name + ".cso")
        Write-Host "Compiling $($job.File) ($($job.Entry), $($job.Profile)) -> $($job.Name)..."
        & $fxc /nologo /O3 /T $job.Profile /E $job.Entry /Fo $cso $src
        if ($LASTEXITCODE -ne 0) {
            throw "FXC failed on $($job.File) ($($job.Entry))"
        }

        [byte[]]$bytes = [System.IO.File]::ReadAllBytes($cso)
        [void]$sb.AppendLine("    public static ReadOnlySpan<byte> $($job.Name) => new byte[]")
        [void]$sb.AppendLine("    {")
        for ($i = 0; $i -lt $bytes.Length; $i += 16) {
            $end = [Math]::Min($i + 15, $bytes.Length - 1)
            $line = ($i..$end | ForEach-Object { "0x{0:X2}" -f $bytes[$_] }) -join ", "
            $comma = if ($end -lt $bytes.Length - 1) { "," } else { "" }
            [void]$sb.AppendLine("        $line$comma")
        }
        [void]$sb.AppendLine("    };")
        [void]$sb.AppendLine("")
    }

    [void]$sb.AppendLine("}")
    [System.IO.File]::WriteAllText($outFile, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
    Write-Host "Successfully wrote $outFile"
}
finally {
    if (Test-Path $tmpDir) {
        Remove-Item -Recurse -Force $tmpDir -ErrorAction SilentlyContinue
    }
}
