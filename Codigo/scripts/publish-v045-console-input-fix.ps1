$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectRoot=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$compiled=Join-Path $projectRoot 'Compilados'
$stage=Join-Path $codigo 'artifacts\publish-v045-console-input-fix'
$base='GameSyncHub_v0.4.5_ConsoleInputFix_win-x64'
$finalExe=Join-Path $compiled ($base+'.exe')
$finalZip=Join-Path $compiled ($base+'.zip')
foreach($target in @($finalExe,$finalExe+'.sha256',$finalZip,$finalZip+'.sha256')){
    if(Test-Path -LiteralPath $target){throw "El artefacto ya existe y no se sobrescribira: $target"}
}
if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Recurse -Force}
New-Item -ItemType Directory -Force -Path $stage,$compiled|Out-Null
& dotnet publish (Join-Path $codigo 'src\SynCore.App\SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false
if($LASTEXITCODE-ne0){throw 'Fallo la publicacion v0.4.5 ConsoleInputFix.'}
$published=Join-Path $stage 'GameSyncHub.exe'
Copy-Item -LiteralPath $published -Destination $finalExe
$exeHash=(Get-FileHash $finalExe -Algorithm SHA256).Hash
[IO.File]::WriteAllText($finalExe+'.sha256',"$exeHash  $([IO.Path]::GetFileName($finalExe))`r`n",[Text.Encoding]::ASCII)
$delivery=Join-Path $stage 'delivery'
New-Item -ItemType Directory -Force $delivery|Out-Null
Copy-Item -LiteralPath $finalExe -Destination $delivery
Copy-Item -LiteralPath (Join-Path $codigo 'docs\RELEASE_NOTES_v0.4.5_ConsoleInputFix.txt') -Destination (Join-Path $delivery 'RELEASE_NOTES.txt')
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($delivery,$finalZip,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive=[IO.Compression.ZipFile]::OpenRead($finalZip)
try{
    $names=@($archive.Entries|ForEach-Object{$_.FullName})
    if($names.Count-ne2-or$names-notcontains([IO.Path]::GetFileName($finalExe))-or$names-notcontains'RELEASE_NOTES.txt'){throw "ZIP inesperado: $($names-join', ')"}
}finally{$archive.Dispose()}
$zipHash=(Get-FileHash $finalZip -Algorithm SHA256).Hash
[IO.File]::WriteAllText($finalZip+'.sha256',"$zipHash  $([IO.Path]::GetFileName($finalZip))`r`n",[Text.Encoding]::ASCII)
Remove-Item -LiteralPath $stage -Recurse -Force
Write-Output "EXE_SHA256=$exeHash"
Write-Output "ZIP_SHA256=$zipHash"
