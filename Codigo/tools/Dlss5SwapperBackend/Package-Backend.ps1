param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$backendDirectory = $PSScriptRoot
$packageDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($packageDirectory -eq $backendDirectory -or $packageDirectory.StartsWith($backendDirectory + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'La salida debe estar fuera del directorio del backend.' }
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
$pin = Get-Content -LiteralPath (Join-Path $backendDirectory 'upstream/pin.json') -Raw | ConvertFrom-Json
$destination = Join-Path $packageDirectory "syncore-swapper-$($pin.version)-$($pin.commit.Substring(0,8)).zip"
if (Test-Path -LiteralPath $destination) { throw 'El paquete ya existe; utiliza una carpeta independiente.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($destination, [IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem -LiteralPath $backendDirectory -File -Recurse -Force | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($backendDirectory, $_.FullName)
        if (-not $relative.StartsWith('tests\') -and $relative -ne 'Package-Backend.ps1') {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $relative.Replace('\','/'), [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
} finally { $zip.Dispose() }
[pscustomobject]@{version=$pin.version;commit=$pin.commit;protocol=$pin.protocol;adapterRevision=7;consumerSha256='342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a';bridgeProtocol=1;bridgeSha256='67342f936a492bf82e060e017417ce0b607e2124c23219dd87e7602b94ba4ee2';sha256=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash;file=$destination} |
    ConvertTo-Json | Set-Content -LiteralPath ($destination + '.review.json') -Encoding utf8
Write-Output $destination

