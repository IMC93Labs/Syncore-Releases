param(
    [Parameter(Mandatory=$true)][string]$DataRoot,
    [Parameter(Mandatory=$true)][string]$LocalAppDataRoot
)
$ErrorActionPreference = 'Stop'
$base = [IO.Path]::GetFullPath($LocalAppDataRoot).TrimEnd('\')
$expected = [IO.Path]::GetFullPath((Join-Path $base 'SynCore')).TrimEnd('\')
$target = [IO.Path]::GetFullPath($DataRoot).TrimEnd('\')
if (-not [string]::Equals($target, $expected, [StringComparison]::OrdinalIgnoreCase) -or
    -not [string]::Equals([IO.Path]::GetDirectoryName($target), $base, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The local data path is not the current profile SynCore directory.'
}
if (-not (Test-Path -LiteralPath $target)) { exit 0 }
function Assert-NoLinks([string]$path) {
    $entry = Get-Item -LiteralPath $path -Force
    if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "A reparse point prevents safe local data removal: $path"
    }
    if ($entry.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $path -Force) { Assert-NoLinks $child.FullName }
    }
}
function Remove-TreeWithoutFollowingLinks([string]$path) {
    $entry = Get-Item -LiteralPath $path -Force
    if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Data changed during removal.' }
    if ($entry.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $path -Force) { Remove-TreeWithoutFollowingLinks $child.FullName }
    }
    Remove-Item -LiteralPath $path -Force
}
Assert-NoLinks $target
Remove-TreeWithoutFollowingLinks $target
