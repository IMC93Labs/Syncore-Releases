[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$projectRoot=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$compiled=Join-Path $projectRoot 'Compilados';$stage=Join-Path $codigo 'artifacts\publish-v050-add-game-enrichment-phase2';$base='GameSyncHub_v0.5.0_AddGameEnrichmentPhase2_win-x64'
$exe=Join-Path $compiled ($base+'.exe');$zip=Join-Path $compiled ($base+'.zip')
foreach($target in @($exe,$exe+'.sha256',$zip,$zip+'.sha256')){if(Test-Path -LiteralPath $target){throw "No se sobrescribirá: $target"}}
if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Recurse -Force}
New-Item -ItemType Directory -Force -Path $stage,$compiled|Out-Null
dotnet publish (Join-Path $codigo 'src\SynCore.App\SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false
if($LASTEXITCODE-ne0){throw 'Falló la publicación de la Fase 2.'}
Copy-Item (Join-Path $stage 'GameSyncHub.exe') $exe
$exeHash=(Get-FileHash $exe -Algorithm SHA256).Hash;[IO.File]::WriteAllText($exe+'.sha256',"$exeHash  $([IO.Path]::GetFileName($exe))`r`n",[Text.Encoding]::ASCII)
$delivery=Join-Path $stage 'delivery';New-Item -ItemType Directory $delivery|Out-Null;Copy-Item $exe $delivery;Copy-Item (Join-Path $codigo 'docs\RELEASE_NOTES_v0.5.0_AddGameEnrichmentPhase2.txt') (Join-Path $delivery 'RELEASE_NOTES.txt')
Add-Type -AssemblyName System.IO.Compression.FileSystem;[IO.Compression.ZipFile]::CreateFromDirectory($delivery,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive=[IO.Compression.ZipFile]::OpenRead($zip);try{$names=@($archive.Entries|ForEach-Object{$_.FullName});if($names.Count-ne2-or$names-notcontains([IO.Path]::GetFileName($exe))-or$names-notcontains'RELEASE_NOTES.txt'){throw "ZIP inesperado: $($names-join', ')"}}finally{$archive.Dispose()}
$zipHash=(Get-FileHash $zip -Algorithm SHA256).Hash;[IO.File]::WriteAllText($zip+'.sha256',"$zipHash  $([IO.Path]::GetFileName($zip))`r`n",[Text.Encoding]::ASCII)
Remove-Item $stage -Recurse -Force;Write-Output "EXE_SHA256=$exeHash";Write-Output "ZIP_SHA256=$zipHash"
