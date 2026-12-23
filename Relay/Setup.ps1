# Puts Yug's phone link on your own free Vercel account and tells the installed Yug about it.
# It downloads Vercel's official command line tool through npx. You sign in and accept terms yourself.
# Later, for AWS or a VPS: run "node server.js" there behind HTTPS, then:  .\Setup.ps1 -Address https://your.address -Key THE_SAME_KEY
param([string]$Address, [string]$Key)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$root = Join-Path $env:LOCALAPPDATA 'YugPersonal'
if (-not (Test-Path (Join-Path $root 'Yug.exe'))) { throw 'Install Yug first, then run this again.' }
function Invoke-Vercel { & npx --yes vercel@latest @args; if ($LASTEXITCODE -ne 0) { throw "Vercel stopped at: $($args[0]). Read the message above, fix it and run this again." } }

if (-not $Address) {
    if (-not (Get-Command npx -ErrorAction SilentlyContinue)) { throw 'Install Node.js from nodejs.org first.' }
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $Key = -join ($bytes | ForEach-Object { $_.ToString('x2') })
    # The address is public, so it has no personal name in it.
    $name = 'yug-' + (-join ($bytes[0..4] | ForEach-Object { ($_ -bxor 0x5a).ToString('x2') }))

    Write-Host "`n1 of 4  Sign in to Vercel (a browser opens)." -ForegroundColor Cyan
    Invoke-Vercel login
    Write-Host "`n2 of 4  Creating the project $name." -ForegroundColor Cyan
    if (Test-Path .vercel) { Remove-Item .vercel -Recurse -Force }
    Invoke-Vercel project add $name
    Invoke-Vercel link --yes --project $name
    $Key | & npx --yes vercel@latest env add YUG_KEY production
    if ($LASTEXITCODE -ne 0) { throw 'Vercel could not save the key.' }

    Write-Host "`n3 of 4  Add the free database. In the page that opens:" -ForegroundColor Cyan
    Write-Host "   Open the project $name > Storage > Create Database > Upstash > Redis > Free plan, then connect it to $name."
    Write-Host '   Keep the suggested variable names.'
    Start-Process 'https://vercel.com/dashboard'
    Read-Host '   Press Enter here when the database is connected'

    Write-Host "`n4 of 4  Publishing." -ForegroundColor Cyan
    Invoke-Vercel deploy --prod --yes
    $Address = "https://$name.vercel.app"
}
$Address = $Address.Trim().TrimEnd('/')
$Key = "$Key".Trim()
if ($Address -notmatch '^https://[^/\s]+$' -or $Key.Length -lt 40) { throw 'Give an https:// address and the key.' }

# Make sure it answers with this key and reaches its database before Yug uses it.
Start-Sleep -Seconds 3
try { $null = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$Address/pc/pull" -Headers @{ Authorization = "Bearer $Key" } -ContentType 'application/json' -Body '{}' }
catch { throw "$Address did not answer correctly: $($_.Exception.Message). Check Storage in the Vercel project, redeploy, and run this again." }

Add-Type -AssemblyName System.Security
$secret = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes("$Address`n$Key"), $null, 'CurrentUser')
[IO.File]::WriteAllBytes((Join-Path $root 'relay.bin'), $secret)
Write-Host "`nDone. Your phone link is $Address" -ForegroundColor Green
Write-Host 'In Yug: Phone & devices > Enable with Windows Hello, then scan the code with your phone.'
Write-Host 'If you paired phones before through Tailscale, choose Forget all devices first.'
