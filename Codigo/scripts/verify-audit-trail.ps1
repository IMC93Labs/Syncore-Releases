[CmdletBinding()]
param([switch]$Demo,[string]$Path)
$ErrorActionPreference='Stop'
if(-not $Path){$base=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GameSyncHub';if($Demo){$base=Join-Path $base 'Demo'};$Path=Join-Path $base 'Audit\audit-trail.jsonl'}
if(-not(Test-Path -LiteralPath $Path)){Write-Output "Cadena válida: archivo inexistente, 0 entradas.";exit 0}
$previous='GENESIS';$expected=[long]1;$count=0
foreach($line in [IO.File]::ReadLines([IO.Path]::GetFullPath($Path))){if([string]::IsNullOrWhiteSpace($line)){continue};$entry=$line|ConvertFrom-Json
  if([long]$entry.sequence -ne $expected){throw "Secuencia inválida: se esperaba $expected"}
  if([string]$entry.previousHash -cne $previous){throw "PreviousHash inválido en secuencia $expected"}
  $canonical=[Text.RegularExpressions.Regex]::Replace($line,'"currentHash":"[0-9A-Fa-f]*"','"currentHash":""',1)
  $bytes=[Text.Encoding]::UTF8.GetBytes(([string]$entry.previousHash+"`n"+$canonical));$sha=[Security.Cryptography.SHA256]::Create()
  try{$actual=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}finally{$sha.Dispose()}
  if($actual -cne ([string]$entry.currentHash).ToUpperInvariant()){throw "Hash inválido en secuencia $expected"}
  $previous=[string]$entry.currentHash;$expected++;$count++
}
Write-Output "Cadena válida: $count entradas."
