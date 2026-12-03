param([string]$src,[string]$dst)
Stop-Process -Name GTDesigner -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 1000
Copy-Item -LiteralPath $src -Destination $dst -Force
Write-Output ("swapped -> " + $dst + " " + (Get-Item -LiteralPath $dst).Length + " " + (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash)
