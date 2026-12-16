# Builds everything, runs the tests, and stages the plugin files in artifacts\plugin\XpIntrusion.
# Usage:  .\build.ps1            (Release)
#         .\build.ps1 -Preview   (also opens the screens in a window, no XProtect needed)
#         .\build.ps1 -Demo      (the staged plugin shows made-up data in the Smart Client instead of asking
#                                 the Event Server; for looking at the screens before a server is set up)
#         .\build.ps1 -Installer (also builds artifacts\installer\IntrusionCentral-Setup-<release>.exe: one file, with the
#                                 staged plugin inside it, and Alarm Tools for XProtect's MSI, which it installs too)
#         .\build.ps1 -Installer -AlarmToolsVersion 1.1.0   (which released Alarm Tools to carry; -AlarmToolsVersion none: none)
param([switch]$Preview, [switch]$Demo, [switch]$Installer, [string]$AlarmToolsVersion = '1.2.1')

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot

# The .NET SDK may be installed for this user only; prefer that copy when it exists.
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' } else { $env:DOTNET_ROOT = Split-Path $dotnet }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

& $dotnet build (Join-Path $repo 'XpIntrusion.slnx') -c Release --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

& $dotnet test (Join-Path $repo 'tests\XpIntrusion.Core.Tests') -c Release --no-build --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

# Stage only what the plugin folder needs. XProtect supplies its own assemblies.
# The same folder goes on the Event Server, the Management Client PCs and the Smart Client PCs.
$out = Join-Path $repo 'src\XpIntrusion.Plugin\bin\Release'
$stage = Join-Path $repo 'artifacts\plugin\XpIntrusion'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in 'XpIntrusion.Plugin.dll', 'XpIntrusion.Ui.dll', 'XpIntrusion.Core.dll', 'XpIntrusion.Drivers.Bosch.dll', 'plugin.def', 'acplugin.def') {
    Copy-Item (Join-Path $out $f) $stage
}
if (Test-Path (Join-Path $out 'licenses')) { Copy-Item (Join-Path $out 'licenses') $stage -Recurse }
if ($Demo) {
    Set-Content (Join-Path $stage 'demo-data.txt') 'While this file is here, the Smart Client shows made-up data and says so. Delete it to show what the Event Server reports.' -Encoding utf8
}
"Plugin staged in $stage" + $(if ($Demo) { ' (demo data in the Smart Client)' } else { '' })
Get-ChildItem $stage -Recurse -File | ForEach-Object { '  {0,9}  {1}' -f $_.Length, $_.FullName.Substring($stage.Length + 1) }

if ($Installer) {
    # An installer never carries the made-up data switch.
    if ($Demo) { throw '-Installer and -Demo do not go together: an installer must never carry demo-data.txt.' }

    # The list that travels with the files: the version, the oldest XProtect it loads in, and each file with its size and hash.
    $version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $stage 'XpIntrusion.Plugin.dll')).Version.ToString(3)

    # The release as people see it ("1.0.0-beta.1" while it is a beta), from the plugin's product version without the commit.
    $label = ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage 'XpIntrusion.Plugin.dll')).ProductVersion -split '\+')[0]
    if (-not $label) { $label = $version }
    $lines = @("version=$version", "label=$label", 'needs-xprotect=26.1')

    # Alarm Tools for XProtect (Solutions Central's Alarm Manager additions) goes in as its released MSI, so it stays
    # installed, upgraded and removed by its own installer. Fetched once per version from its GitHub release and checked.
    $alarmToolsMsi = $null
    if ($AlarmToolsVersion -and $AlarmToolsVersion -ne 'none') {
        $alarmToolsMsi = Join-Path $repo "artifacts\alarm-tools\AlarmToolsForXProtect-$AlarmToolsVersion.msi"
        if (-not (Test-Path $alarmToolsMsi)) {
            New-Item -ItemType Directory -Force (Split-Path $alarmToolsMsi) | Out-Null
            $url = "https://github.com/Solutions-Central/Alarm-Tools-for-XProtect/releases/download/v$AlarmToolsVersion/AlarmToolsForXProtect-$AlarmToolsVersion.msi"
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile "$alarmToolsMsi.part"
            Move-Item "$alarmToolsMsi.part" $alarmToolsMsi -Force
        }

        # Read straight from msi.dll: PowerShell gets empty text back from Windows Installer's COM object.
        if (-not ('MsiProperty' -as [type])) {
            Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class MsiProperty {
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiOpenPackageEx(string path, uint options, out IntPtr product);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiGetProductProperty(IntPtr product, string name, StringBuilder value, ref uint length);
  [DllImport("msi.dll")] static extern uint MsiCloseHandle(IntPtr handle);
  [DllImport("msi.dll")] static extern int MsiSetInternalUI(int level, IntPtr window);
  public static string Get(string path, string name) {
    MsiSetInternalUI(2, IntPtr.Zero);
    IntPtr product; if (MsiOpenPackageEx(path, 1, out product) != 0) return null;
    try { var value = new StringBuilder(512); uint length = 512; return MsiGetProductProperty(product, name, value, ref length) == 0 ? value.ToString() : null; }
    finally { MsiCloseHandle(product); }
  }
}
'@
        }
        $product = [MsiProperty]::Get($alarmToolsMsi, 'ProductName')
        $productVersion = [MsiProperty]::Get($alarmToolsMsi, 'ProductVersion')
        if ($product -ne 'Alarm Tools for XProtect' -or $productVersion -ne $AlarmToolsVersion) {
            throw "The fetched Alarm Tools MSI is '$product' $productVersion, not Alarm Tools for XProtect ${AlarmToolsVersion}: $alarmToolsMsi"
        }
        $lines += "alarm-tools=$AlarmToolsVersion"
        "Carrying Alarm Tools for XProtect $AlarmToolsVersion ($((Get-Item $alarmToolsMsi).Length) bytes)."
    }
    foreach ($file in Get-ChildItem $stage -Recurse -File | Sort-Object FullName) {
        $relative = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
        $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $lines += "file=$relative|$($file.Length)|$hash"
    }

    $dist = Join-Path $repo 'artifacts\installer'
    New-Item -ItemType Directory -Force $dist | Out-Null
    $zip = Join-Path $dist 'payload.zip'
    if (Test-Path $zip) { Remove-Item $zip -Force -Confirm:$false }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem $stage -Recurse -File) {
            $relative = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $relative)
        }
        $entry = $archive.CreateEntry('setup-manifest.txt')
        $writer = New-Object IO.StreamWriter($entry.Open(), (New-Object Text.UTF8Encoding($false)))
        $writer.Write(($lines -join "`r`n") + "`r`n")
        $writer.Dispose()
    }
    finally { $archive.Dispose() }

    $project = Join-Path $repo 'installer\XpIntrusion.Setup\XpIntrusion.Setup.csproj'
    $alarmToolsArgs = @(); if ($alarmToolsMsi) { $alarmToolsArgs = @("-p:AlarmToolsMsi=$alarmToolsMsi") }
    & $dotnet build $project -c Release --nologo -v minimal "-p:PayloadZip=$zip" "-p:Version=$label" @alarmToolsArgs
    if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }
    $exe = Join-Path $dist "IntrusionCentral-Setup-$label.exe"
    Copy-Item (Join-Path $repo 'installer\XpIntrusion.Setup\bin\Release\Intrusion-Setup.exe') $exe -Force
    Remove-Item $zip -Force -Confirm:$false
    "Installer built: $exe"
}

if ($Preview) {
    & (Join-Path $repo 'tools\XpIntrusion.Preview\bin\Release\XpIntrusion.Preview.exe')
}
