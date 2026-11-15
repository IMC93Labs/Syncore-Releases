param([Parameter(Mandatory=$true)][string]$Zig,[Parameter(Mandatory=$true)][string]$Sdk,[Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
# A rebuilt digest requires review and pinning in native/pin.json and the C# client.
$buildOutput = $Output + '.build.dll'
& $Zig c++ -target x86_64-windows-gnu -std=c++17 -O2 -shared -static-libstdc++ -static-libgcc -fms-extensions -DWIN32_LEAN_AND_MEAN -DNOMINMAX -I $Sdk (Join-Path $PSScriptRoot 'control.cpp') -o $buildOutput -ladvapi32 -lbcrypt -lshell32
if($LASTEXITCODE -ne 0){throw 'Native bridge compilation failed'}
$bytes = [IO.File]::ReadAllBytes($buildOutput)
if($bytes.Length -lt 64 -or $bytes[0] -ne 77 -or $bytes[1] -ne 90){throw 'Native output is not a PE DLL'}
$pe = [BitConverter]::ToInt32($bytes,60)
if($pe -lt 64 -or $pe + 24 -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes,$pe) -ne 17744 -or [BitConverter]::ToUInt16($bytes,$pe+4) -ne 34404 -or ([BitConverter]::ToUInt16($bytes,$pe+22) -band 8192) -eq 0){throw 'Native output is not an x64 DLL'}
Move-Item -LiteralPath $buildOutput -Destination $Output -Force
Get-FileHash -LiteralPath $Output -Algorithm SHA256
