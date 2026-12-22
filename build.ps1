$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "64-bit .NET Framework csc.exe not found at $csc"
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$outExe = Join-Path $root "ThermalGuard.exe"

$sources = Get-ChildItem -Path (Join-Path $root "src") -Recurse -Filter "*.cs" | ForEach-Object { $_.FullName }

Write-Host "Compiling $($sources.Count) C# source files into $outExe ..."

$iconPath = Join-Path $root "icon\ThermalGuard.ico"
$svgPath = Join-Path $root "icon\cpu.svg"

$args = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/warn:4",
    "/out:$outExe",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Management.dll"
)
if (Test-Path $iconPath) {
    $args += "/win32icon:$iconPath"
}
if (Test-Path $svgPath) {
    $args += "/resource:$svgPath,ThermalGuard.cpu.svg"
}
$args += $sources

& $csc $args
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$fi = Get-Item $outExe
Write-Host ("Build succeeded: {0} ({1:N1} KB)" -f $fi.FullName, ($fi.Length / 1KB))
