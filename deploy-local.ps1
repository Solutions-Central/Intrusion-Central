# Copies the staged plugin into the XProtect plugin folder on this PC so the Smart Client loads it.
# Run .\build.ps1 first.
#
# The first run needs an administrator, because the folder is under Program Files. That run also lets the
# account that started it write to this one folder, so every later run copies without asking.
# Only do that on a development PC: whoever can write to a plugin folder decides what XProtect loads from it.
#
#
# Usage:  .\deploy-local.ps1          copy the staged plugin
#         .\deploy-local.ps1 -Check   say what would happen, change nothing
param(
    [string]$Target = 'C:\Program Files\Milestone\MIPPlugins\XpIntrusion',
    [switch]$Check,
    [string]$GrantTo,     # set by this script when it restarts itself as administrator
    [switch]$Elevated     # set by this script when it restarts itself as administrator
)

$ErrorActionPreference = 'Stop'
$stage = Join-Path $PSScriptRoot 'artifacts\plugin\XpIntrusion'

function Test-CanWrite([string]$folder) {
    if (-not (Test-Path $folder)) { return $false }
    $probe = Join-Path $folder ('.write-test-' + [Guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllText($probe, '')
        Remove-Item $probe -Force -Confirm:$false
        return $true
    }
    catch { return $false }
}

function Get-RunningClients {
    Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -eq 'Client' -or $_.ProcessName -eq 'VideoOS.Administration' } |
        ForEach-Object { if ($_.ProcessName -eq 'Client') { 'Smart Client' } else { 'Management Client' } } |
        Select-Object -Unique
}

function Copy-Plugin {
    New-Item -ItemType Directory -Force $Target | Out-Null

    # Files from an earlier build that are no longer part of the plugin must go, or they keep having an effect
    # (the demo-data marker, for one).
    $wanted = Get-ChildItem $stage -Recurse -File | ForEach-Object { $_.FullName.Substring($stage.Length + 1) }
    Get-ChildItem $Target -Recurse -File | Where-Object { $wanted -notcontains $_.FullName.Substring($Target.Length + 1) } |
        Remove-Item -Force -Confirm:$false

    Copy-Item (Join-Path $stage '*') $Target -Recurse -Force
    "Installed to $Target"
    if (Test-Path (Join-Path $Target 'demo-data.txt')) { 'This build shows demo data in the Smart Client, and says so on screen.' }
    $open = @(Get-RunningClients)
    if ($open.Count -gt 0) { "Close and reopen the $($open -join ' and ') to load it." }
    else { 'Start the XProtect Smart Client and open the Intrusion tab.' }
}

try {
    if (-not (Test-Path (Join-Path $stage 'XpIntrusion.Plugin.dll'))) { throw 'Nothing is staged. Run .\build.ps1 first.' }

    # A running client holds the plugin files open, so they cannot be replaced. A first install has nothing to replace.
    $running = @(Get-RunningClients)
    $installed = Test-Path (Join-Path $Target 'XpIntrusion.Plugin.dll')
    $blocked = $installed -and $running.Count -gt 0
    $canWrite = Test-CanWrite $Target

    if ($Check) {
        if ($blocked) { "Blocked: close the $($running -join ' and ') first. It holds the plugin files open." }
        elseif ($canWrite) { 'Ready: the plugin folder can be written to, so no administrator is needed.' }
        else { 'Needs an administrator once: the plugin folder does not exist yet or cannot be written to.' }
        return
    }

    if ($blocked) { throw "Close the $($running -join ' and ') first. It holds the plugin files open." }

    if ($Elevated) {
        # Checked before "can write": an administrator can always write, and the access still has to be given.
        New-Item -ItemType Directory -Force $Target | Out-Null
        if ($GrantTo) {
            # By security identifier, so it also works when the account's domain cannot be reached.
            & icacls $Target /grant "*${GrantTo}:(OI)(CI)M" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Could not give the account write access to the plugin folder.' }
            'The account that started this can now update this folder without an administrator.'
        }
        Copy-Plugin
    }
    elseif ($canWrite) {
        Copy-Plugin
    }
    else {
        $me =[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        'Windows is asking for an administrator. This is needed once; the result shows in the new window.'
        Start-Process powershell -Verb RunAs -ArgumentList @(
            '-NoProfile', '-File', "`"$PSCommandPath`"", '-Elevated', '-GrantTo', $me, '-Target', "`"$Target`"")
    }
}
catch {
    # Without this the administrator window would close before the reason could be read.
    "Not installed: $($_.Exception.Message)"
}

if ($Elevated) { Read-Host 'Press Enter to close this window' | Out-Null }
