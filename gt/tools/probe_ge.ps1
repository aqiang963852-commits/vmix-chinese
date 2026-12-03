$ErrorActionPreference='Stop'
$dir='C:\Program Files (x86)\vMix\GT'
$ge=[System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes((Join-Path $dir 'GraphicsEngine.dll')))
Write-Output ("loaded " + $ge.FullName)
$ts = $ge.GetTypes()
Write-Output ("types=" + $ts.Count)
$ts | Where-Object { $_.IsPublic } | ForEach-Object { Write-Output ("  " + $_.Name + " ctor0=" + [bool]($_.GetConstructor([Type[]]@()))) }
