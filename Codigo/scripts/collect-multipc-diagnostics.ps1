param([string]$OutputDirectory = (Get-Location).Path)

$ErrorActionPreference = 'Stop'
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) { throw 'La carpeta de salida no existe.' }
$scratch = Join-Path $OutputDirectory ("syncore-diagnostics-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $scratch

function Redact([string]$value) {
    if ($null -eq $value) { return $null }
    $value = $value -replace '(?i)(access[_ -]?token|refresh[_ -]?token|client[_ -]?secret|api[_ -]?key|authorization|password)["'']?\s*[:=]\s*["'']?[^\s,"'';]+', '$1=[REDACTED]'
    $value = $value -replace '(?i)Bearer\s+[A-Za-z0-9._~+/-]+', 'Bearer [REDACTED]'
    $value = $value -replace '(?i)[A-Z]:\\Users\\Public', '%PUBLIC%'
    $value = $value -replace '(?i)[A-Z]:\\Users\\[^\\"\r\n]+', '%USERPROFILE%'
    $value = [regex]::Replace($value, '(?i)[A-Z]:\\[^\r\n",;]+', [System.Text.RegularExpressions.MatchEvaluator]{ param($match)
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($match.Value.ToUpperInvariant())
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try { '[LOCAL_PATH:' + ([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','').Substring(0,12)) + ']' }
        finally { $sha.Dispose() }
    })
    $value = $value -replace '(?i)https?://[^\s"\r\n]+', '[URL]'
    $value = $value -replace '[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}', '[EMAIL]'
    return $value
}

try {
    $root = Join-Path $env:LOCALAPPDATA 'SynCore'
    $journals = Join-Path $root 'Recovery\ConfigureThisDevice\Journals'
    $rows = @()
    if (Test-Path -LiteralPath $journals) {
        foreach ($file in @(Get-ChildItem -LiteralPath $journals -File -Filter '*.json' | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 12)) {
            try {
                $item = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                $rows += [pscustomobject]@{
                    OperationId = $item.OperationId; GameId = $item.GameId; DeviceId = $item.DeviceId
                    Stage = $item.Stage; Choice = $item.Choice; UpdatedUtc = $item.UpdatedUtc
                    OriginalSavePath = Redact ([string]$item.OriginalSavePath)
                    ManagedSavePath = Redact ([string]$item.ManagedSavePath)
                    PreviousJunctionTarget = Redact ([string]$item.PreviousJunctionTarget)
                    RecoveryCopyPath = Redact ([string]$item.RecoveryCopyPath)
                    RemoteCommitId = $item.RemoteCommitId
                    Error = Redact ([string]$item.Error)
                }
            } catch { $rows += [pscustomobject]@{ File = $file.Name; ReadError = Redact $_.Exception.Message } }
        }
    }
    $rows | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $scratch 'recovery-journals.json') -Encoding UTF8
    $linkChecks = @()
    foreach ($path in @(Get-ChildItem -LiteralPath $journals -File -Filter '*.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 12 | ForEach-Object {
        try { (Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).OriginalSavePath } catch { $null }
    } | Where-Object { $_ } | Select-Object -Unique)) {
        $result = @(& fsutil reparsepoint query $path 2>&1 | Select-Object -First 24)
        $linkChecks += ('Junction ' + (Redact $path) + ': ' + (($result | ForEach-Object { Redact ([string]$_) }) -join ' | '))
    }
    $linkChecks | Set-Content -LiteralPath (Join-Path $scratch 'physical-reparse-checks.txt') -Encoding UTF8

    $junctions = Join-Path $root 'JunctionOperations'
    $junctionRows = @()
    if (Test-Path -LiteralPath $junctions) {
        foreach ($file in @(Get-ChildItem -LiteralPath $junctions -File -Filter '*.json' | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 24)) {
            try {
                $item = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                $junctionRows += [pscustomobject]@{
                    OperationId = $item.OperationId; GameId = $item.GameId
                    SaveProfileId = $item.SaveProfileId; DeviceId = $item.DeviceId
                    State = $item.State; UpdatedUtc = $item.UpdatedUtc
                    SourcePath = Redact ([string]$item.SourcePath)
                    TargetPath = Redact ([string]$item.TargetPath)
                    BackupPath = Redact ([string]$item.BackupPath)
                    JunctionTarget = Redact ([string]$item.JunctionTarget)
                    ReparseTag = $item.ReparseTag
                    FailureReason = Redact ([string]$item.FailureReason)
                }
            } catch { $junctionRows += [pscustomobject]@{ File = $file.Name; ReadError = Redact $_.Exception.Message } }
        }
    }
    $junctionRows | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $scratch 'junction-journals.json') -Encoding UTF8

    $logSources = @(
        @{ Path = (Join-Path $env:ProgramData 'SYNCORE\InstallerLogs'); Name = 'installer' },
        @{ Path = (Join-Path $env:ProgramFiles 'SYNCORE\InstallerLogs'); Name = 'installer-current' },
        @{ Path = (Join-Path $root 'Logs'); Name = 'app' }
    )
    foreach ($source in $logSources) {
        if (-not (Test-Path -LiteralPath $source.Path)) { continue }
        $lines = @()
        foreach ($file in @(Get-ChildItem -LiteralPath $source.Path -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 8)) {
            if ($file.Length -gt 10MB) { continue }
            $hits = @(Select-String -LiteralPath $file.FullName -Pattern 'HidHide|junction|reparse|ConfigureThisDevice|YAZS|Yet Another Zombie|error|fail|0xE0000001|536870911' -ErrorAction SilentlyContinue | Select-Object -Last 120)
            foreach ($hit in $hits) { $lines += ('[' + $file.Name + ':' + $hit.LineNumber + '] ' + (Redact $hit.Line)) }
        }
        $lines | Set-Content -LiteralPath (Join-Path $scratch ($source.Name + '-events.txt')) -Encoding UTF8
    }

    $setupApi = Join-Path $env:WINDIR 'INF\setupapi.dev.log'
    if (Test-Path -LiteralPath $setupApi) {
        $hits = @(Select-String -LiteralPath $setupApi -Pattern 'HidHide|Nefarius|0xe0000001' -Context 8,16 -ErrorAction SilentlyContinue | Select-Object -Last 12)
        @($hits | ForEach-Object {
            '[' + $_.LineNumber + '] ' + (Redact $_.Line)
            $_.Context.PreContext | ForEach-Object { Redact $_ }
            $_.Context.PostContext | ForEach-Object { Redact $_ }
        }) |
            Set-Content -LiteralPath (Join-Path $scratch 'setupapi-hidhide.txt') -Encoding UTF8
    }
    $zip = Join-Path $OutputDirectory ("SynCore-MultiPC-diagnostics-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.zip')
    Compress-Archive -Path (Join-Path $scratch '*') -DestinationPath $zip
    Write-Output "ZIP: $zip"
    Write-Output 'Revisa el ZIP antes de compartirlo. El script no modifica SYNCORE ni sus partidas.'
} finally {
    $resolvedScratch = [System.IO.Path]::GetFullPath($scratch)
    if ($resolvedScratch.StartsWith($OutputDirectory.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force -ErrorAction SilentlyContinue
    }
}
