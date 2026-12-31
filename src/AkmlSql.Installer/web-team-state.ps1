<#
.SYNOPSIS
    Reads the Team state of this install for setup's summary. Dot-source for Get-TeamStateToken only.
.DESCRIPTION
    Spec 048 (contracts/storage-and-backup.md section 4; review R30). The install summary used to decide from the presence
    of team\team.db, which a classic install creates at its first saved query. The Team state itself is in that database,
    and the engine's support tool prints it: "AkmlSql.Engine.exe team status" starts with "State: on|off|never". This
    script runs that verb against the given config and writes one ASCII token to -OutPath: on, off, never, or unknown when
    the state could not be read. It changes nothing; the wording of the summary line stays in setup.
    The verb is always given --config: without it the tool would open the installed service's store.
.PARAMETER EnginePath
    The installed engine ({app}\Engine\AkmlSql.Engine.exe).
.PARAMETER ConfigPath
    The web service's config (%ProgramData%\AKML SQL Web\config.json); the Team store is the team folder next to it.
.PARAMETER OutPath
    The file that receives the token.
.PARAMETER TimeoutSeconds
    How long the support tool may take before the state counts as unknown.
#>
param(
    [string] $EnginePath = '',
    [string] $ConfigPath = '',
    [string] $OutPath = '',
    [ValidateRange(1, 300)] [int] $TimeoutSeconds = 30
)

function Get-TeamStateToken {
    param([string] $StatusText)
    foreach ($line in ([string] $StatusText -split "`r?`n")) {
        if ($line -cmatch '^State: (on|off|never)\s*$') { return $Matches[1] }
    }
    'unknown'
}

if ($MyInvocation.InvocationName -ne '.') {
    $state = 'unknown'
    try {
        if (-not [string]::IsNullOrWhiteSpace($EnginePath) -and -not [string]::IsNullOrWhiteSpace($ConfigPath) -and
            (Test-Path -LiteralPath $EnginePath -PathType Leaf)) {
            $info = New-Object Diagnostics.ProcessStartInfo
            $info.FileName = $EnginePath
            $info.Arguments = 'team status --config "' + $ConfigPath + '"'
            $info.UseShellExecute = $false
            $info.CreateNoWindow = $true
            $info.RedirectStandardOutput = $true
            $info.RedirectStandardError = $true
            $process = [Diagnostics.Process]::Start($info)
            try {
                # Both streams are read while the tool runs, so a full pipe cannot block it.
                $output = $process.StandardOutput.ReadToEndAsync()
                $errors = $process.StandardError.ReadToEndAsync()
                if ($process.WaitForExit($TimeoutSeconds * 1000)) {
                    $process.WaitForExit()
                    [void] $errors.Result
                    if ($process.ExitCode -eq 0) { $state = Get-TeamStateToken $output.Result }
                }
                else { try { $process.Kill() } catch { } }
            }
            finally { $process.Dispose() }
        }
    }
    catch { $state = 'unknown' }   # the summary line says the state was not read; setup goes on
    if (-not [string]::IsNullOrWhiteSpace($OutPath)) {
        try { [IO.File]::WriteAllText($OutPath, $state, (New-Object Text.ASCIIEncoding)) } catch { }
    }
    exit 0
}
