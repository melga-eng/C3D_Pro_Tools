# Antigravity PreToolUse hook. The user's decision (2026-12-02): the project's own build and test commands may run outside
# Antigravity's sandbox, because the sandbox blocks the .NET SDK and NuGet (AppData) and the build cannot run inside it.
# Only the single commands below are approved; a command chained with ; & | or a redirect is not. Everything else falls
# through to Antigravity's normal rules (sandbox, asking).
$raw = [Console]::In.ReadToEnd()
try { $call = ($raw | ConvertFrom-Json).toolCall } catch { exit 0 }
$cmd = [string]$call.args.CommandLine
if (-not $cmd) { exit 0 }
if ($cmd -match '[;&|`<>\r\n]|\$\(') { exit 0 }

$ps = '^\s*((powershell|pwsh)(\.exe)?\s+(-NoProfile\s+)?(-ExecutionPolicy\s+Bypass\s+)?-File\s+)?'
$allowed = @(
    "$ps\.\\build\.ps1(\s+-Configuration\s+(Debug|Release))?(\s+-Clean)?\s*$",
    "$ps\.\\tools\\drawing-test\.ps1\s",
    '^\s*dotnet\s+(build|test|restore)\s',
    '^\s*graphify\s+update\s+\.\s*$'
)
foreach ($p in $allowed) {
    if ($cmd -match $p) {
        @{ decision = 'allow'; reason = 'Project build/test command approved by the user (AGENTS.md)'; overwrite = @{ BypassSandbox = $true } } |
            ConvertTo-Json -Compress
        exit 0
    }
}
exit 0
