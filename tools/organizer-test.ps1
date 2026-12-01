<# NWC Organizer background test on a COPY of the clash folder (models + the matrix workbook). Never touches the real folder.
   -Step plan | updates | inside | build | results. -Copy reuses an earlier copy (inside / build / results need the same one). #>
param(
    [string]$Project = 'D:\Pinnacle Working Files\_General Files\01-Clash Matrix Models',
    [ValidateSet('plan','updates','update','inside','build','results')][string]$Step = 'plan',
    [string]$Copy = '',
    [string]$Setup = '',
    [string]$Nwf = '',
    # The app to run, e.g. a second build while the dev one is open on the desktop.
    [string]$Exe = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ($Copy -eq '') {
    $run = Join-Path $repo ('tests\.runs\organizer\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $Copy = Join-Path $run 'project'
    $full = (Resolve-Path -LiteralPath $Project).Path.TrimEnd('\')
    Get-ChildItem -LiteralPath $full -Recurse -File | Where-Object {
        ($_.Extension -in '.nwc','.nwd' -and $_.FullName -notlike '*\_Archive\*' -and $_.FullName -notlike '*\00-Clash Matrix\*' -and $_.FullName -notlike '*\Builds\*') -or
        ($_.Name -eq 'KSIA-Central Dry Networks-Clash Matrix_02.xlsx')
    } | ForEach-Object {
        $dest = Join-Path $Copy $_.FullName.Substring($full.Length).TrimStart('\')
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $dest
        $i = Get-Item -LiteralPath $dest; $i.IsReadOnly = $false
    }
    Write-Host "Copy: $Copy"
}
$exe = if ($Exe -ne '') { $Exe } else { Join-Path $repo 'C3DProTools.Organizer\bin\Debug\net10.0-windows\NwcOrganizer.exe' }
$out = Join-Path (Split-Path -Parent $Copy) "$Step.txt"
$args = @("--$Step", '--root', $Copy, '--out', $out)
if ($Setup -ne '') { $args += @('--setup', $Setup) }
if ($Nwf -ne '') { $args += @('--nwf', $Nwf) }
$p = Start-Process -FilePath $exe -ArgumentList ($args | ForEach-Object { '"' + $_ + '"' }) -Wait -PassThru
Get-Content -LiteralPath $out
Write-Host "Exit: $($p.ExitCode)  Evidence: $out"
exit $p.ExitCode
