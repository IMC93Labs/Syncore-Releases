[CmdletBinding()]param()
. (Join-Path $PSScriptRoot 'v0315-common.ps1')
if((Invoke-FakeGame 'conflict-branch-a' 'save' 0)-ne 0-or(Invoke-FakeGame 'conflict-branch-b' 'save' 0)-ne 0){throw 'Ramas reales no creadas.'};$lines=@('PASS | Dos ramas producidas por procesos FakeGame reales')+(Invoke-PhaseTests 'FullyQualifiedName~DiscardedConflictVariantCanBeRestoredAsNewCommit|FullyQualifiedName~CommitDagDetectsSiblingConflictWithoutUsingTimestamps');$report=Write-V0315Report 'v0.3.15-conflict-restore.txt' $lines;Write-Output "PASS - conflicto y restauración - $report"
