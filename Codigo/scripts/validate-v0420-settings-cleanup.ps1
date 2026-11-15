[CmdletBinding()]param()
$ErrorActionPreference='Stop';$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$xaml=Get-Content -Raw -Encoding utf8 (Join-Path $codigo 'src\SynCore.App\MainWindow.xaml')
foreach($text in @('Inicio y segundo plano','Al iniciar un juego','Content="Conectar"','x:Name="GoogleDriveMoreButton"','x:Name="TestGoogleDriveMenuItem"','x:Name="ReviewRemoteDataMenuItem"','x:Name="AboutLocalDataCard"','Text="Datos locales"')){if(-not$xaml.Contains($text)){throw "Falta $text"}}
foreach($text in @('Mostrar opciones avanzadas','Click="ImportGoogleOAuth_Click"','Click="RevokeGoogleDrive_Click"')){if($xaml.Contains($text)){throw "Sigue expuesto: $text"}};Write-Output 'PASS settings/about cleanup'
