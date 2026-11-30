<# Runs the Navisworks Clash Matrix acceptance test on a complete project COPY. Never uses an existing user process. #>
param(
    [string]$Project = 'D:\Pinnacle Working Files\_General Files\01-Clash Matrix Models',
    [string]$NwfName = 'KSIA-Central Dry Networks-Clash Matrix.nwf',
    [ValidateSet('Debug','Release')][string]$Configuration = 'Debug',
    # acceptance (Codex's full check) or runtests (the Run Clash Tests window's run: -Networks '04 ICT;01 MV', or '*')
    [ValidateSet('acceptance','runtests','runwindow','ifcwindow','hiddenrun','group','modelcheck','review','testfilter','multisend','dumpsets','editfileset')][string]$Operation = 'acceptance',
    [string]$Networks = '*',
    # runtests: areas from NWC Organizer test names ('North;Central'), '*' = all
    [string]$Areas = '*',
    # runtests: proposed-utility models, Latest (FCC) or IFC (each test's [IFC] copy where it has one)
    [ValidateSet('Latest','IFC')][string]$Models = 'Latest',
    # modelcheck: the model file to check (appended as Browse does); -Networks names the network whose tests it goes through
    [string]$File = '',
    # Copy only the NWF and let it load the project's own model files (read only). For NWFs whose search sets name each
    # model by its full path (NWC Organizer), which no longer match once the models are copied.
    [switch]$ReadOriginalModels,
    # dumpsets: the selection sets to describe ('HIDE;Transparant'), read only
    [string]$Sets = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$run = Join-Path $repo ('tests\.runs\clash-matrix\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$copy = Join-Path $run 'project'
New-Item -ItemType Directory -Path $copy -Force | Out-Null
$projectFull = (Resolve-Path -LiteralPath $Project).Path.TrimEnd('\')
# No archive, old backup NWFs or builder assemblies are copied into the test project.
if (-not $ReadOriginalModels) {
Get-ChildItem -LiteralPath $projectFull -Recurse -File | Where-Object {
    $_.Extension -in '.nwc','.nwd' -and $_.FullName -notlike '*\_Archive\*' -and $_.FullName -notlike '*\00-Clash Matrix\*'
} | ForEach-Object {
    $relative = $_.FullName.Substring($projectFull.Length).TrimStart('\')
    $dest = Join-Path $copy $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
    Copy-Item -LiteralPath $_.FullName -Destination $dest
}
}
Copy-Item -LiteralPath (Join-Path $projectFull $NwfName) -Destination (Join-Path $copy $NwfName)
$data = Join-Path $copy '00-Clash Matrix'
New-Item -ItemType Directory -Path $data -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectFull '00-Clash Matrix\Model Register (source of each copy).csv') -Destination $data
& dotnet build (Join-Path $repo 'tests\drawing\ClashMatrix\ClashMatrixFixture.csproj') -c $Configuration -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'Clash Matrix fixture build failed.' }
& dotnet build (Join-Path $repo 'ClashMatrix.Automation\ClashMatrix.Automation.csproj') -c $Configuration -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'Automation host build failed.' }
$request = Join-Path $run 'request.xml'
$xml = New-Object System.Xml.XmlDocument
$root = $xml.CreateElement('Request'); [void]$xml.AppendChild($root)
$root.SetAttribute('Operation', $Operation); $root.SetAttribute('Networks', $Networks); $root.SetAttribute('Areas', $Areas); $root.SetAttribute('Models', $Models); $root.SetAttribute('File', $File); $root.SetAttribute('Sets', $Sets); $root.SetAttribute('Project', $copy); if (-not $ReadOriginalModels) { $root.SetAttribute('RedirectSourceRoot', $projectFull) }
$xml.Save($request)
$hostExe = Join-Path $repo "ClashMatrix.Automation\bin\$Configuration\net48\ClashMatrix.Automation.exe"
$fixture = Join-Path $repo "tests\drawing\ClashMatrix\bin\$Configuration\net48\ClashMatrixFixture.dll"
$report = Join-Path $run 'acceptance.xml'
Write-Host "Testing copy: $copy"
& $hostExe run (Join-Path $copy $NwfName) $fixture 'C3DProTools.ClashMatrixFixture.C3DTest' $request $report
$testExit = $LASTEXITCODE
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
Write-Host "Evidence: $run"
if ($testExit -ne 0) { throw "Navisworks acceptance test failed ($testExit). See $report" }

