$ErrorActionPreference='Stop'
$target=Join-Path (Split-Path $PSScriptRoot -Parent) 'Assets\Console\Audio\ambient-horizon.wav'
$rate=22050
$seconds=24
$samples=$rate*$seconds
$dataBytes=$samples*2
$stream=[IO.File]::Open($target,[IO.FileMode]::Create)
$writer=[IO.BinaryWriter]::new($stream)
try {
  $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
  $writer.Write([int](36+$dataBytes))
  $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
  $writer.Write([int]16);$writer.Write([int16]1);$writer.Write([int16]1)
  $writer.Write([int]$rate);$writer.Write([int]($rate*2));$writer.Write([int16]2);$writer.Write([int16]16)
  $writer.Write([Text.Encoding]::ASCII.GetBytes('data'));$writer.Write([int]$dataBytes)
  for($i=0;$i-lt$samples;$i++){
    $t=$i/[double]$rate
    $fade=[Math]::Min(1,[Math]::Min($t/2,($seconds-$t)/2))
    $pulse=.72+.28*[Math]::Sin(2*[Math]::PI*$t/8)
    $sample=(.17*[Math]::Sin(2*[Math]::PI*110*$t)+.10*[Math]::Sin(2*[Math]::PI*164.81*$t)+.07*[Math]::Sin(2*[Math]::PI*220*$t)+.035*[Math]::Sin(2*[Math]::PI*329.63*$t))*$fade*$pulse
    $sample=[Math]::Max(-1,[Math]::Min(1,$sample))
    $writer.Write([int16]([Math]::Round($sample*32767)))
  }
} finally {$writer.Dispose();$stream.Dispose()}
Write-Output $target
