$script:Codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$script:RuntimePublish=Join-Path $script:Codigo 'artifacts\v0419-runtime-publish'
$script:RuntimeExe=Join-Path $script:RuntimePublish 'GameSyncHub.exe'

function Assert-V0419TestPath([string]$Path){
    $full=[IO.Path]::GetFullPath($Path);$allowed=[IO.Path]::GetFullPath('C:\GameSyncHub_Test\v0.4.19')
    if($full-ne$allowed-and-not$full.StartsWith($allowed+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw "Ruta fuera del ámbito v0.4.19: $full"}
    return $full
}

function Ensure-V0419RuntimeExe([switch]$Force){
    if($Force-and(Test-Path -LiteralPath $script:RuntimePublish)){Remove-Item -LiteralPath $script:RuntimePublish -Recurse -Force}
    if(Test-Path -LiteralPath $script:RuntimeExe){return $script:RuntimeExe}
    New-Item -ItemType Directory -Force -Path $script:RuntimePublish|Out-Null
    $publishOutput=& dotnet publish (Join-Path $script:Codigo 'src\SynCore.App\SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $script:RuntimePublish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false
    if($LASTEXITCODE-ne0-or-not(Test-Path -LiteralPath $script:RuntimeExe)){throw "No se pudo publicar el EXE real para v0.4.19.`n$($publishOutput-join[Environment]::NewLine)"}
    return $script:RuntimeExe
}

function Start-V0419Process([string]$Exe,[string[]]$Arguments,[hashtable]$Environment=@{}){
    $info=[Diagnostics.ProcessStartInfo]::new();$info.FileName=$Exe;$info.UseShellExecute=$false;$info.CreateNoWindow=$true;$info.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $quoted=foreach($argument in $Arguments){if($argument.Contains('"')){throw 'Argumento de prueba no válido.'};'"'+$argument+'"'};$info.Arguments=$quoted-join' '
    $process=[Diagnostics.Process]::new();$process.StartInfo=$info
    $previous=@{};foreach($key in $Environment.Keys){$previous[$key]=[Environment]::GetEnvironmentVariable($key,'Process');[Environment]::SetEnvironmentVariable($key,[string]$Environment[$key],'Process')}
    try{if(-not$process.Start()){throw 'Windows no inició GameSyncHub.exe.'}}
    finally{foreach($key in $Environment.Keys){[Environment]::SetEnvironmentVariable($key,$previous[$key],'Process')}}
    return $process
}

function Invoke-V0419Process([string]$Exe,[string[]]$Arguments,[hashtable]$Environment=@{},[int]$TimeoutMilliseconds=60000){
    $process=Start-V0419Process $Exe $Arguments $Environment
    try{
        if(-not$process.WaitForExit($TimeoutMilliseconds)){$process.Kill($true);throw "GameSyncHub.exe excedió $TimeoutMilliseconds ms."}
        if($process.ExitCode-ne0){throw "GameSyncHub.exe finalizó con código $($process.ExitCode)."}
    }finally{$process.Dispose()}
}

function Get-V0419TreeHash([string]$Path){
    if(-not(Test-Path -LiteralPath $Path)){return 'MISSING'}
    $entries=Get-ChildItem -LiteralPath $Path -Recurse -File|Sort-Object FullName|ForEach-Object{"$($_.FullName.Substring($Path.Length))|$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"}
    $bytes=[Text.Encoding]::UTF8.GetBytes(($entries-join"`n"));$sha=[Security.Cryptography.SHA256]::Create();try{return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','')}finally{$sha.Dispose()}
}
