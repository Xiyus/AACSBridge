#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$CaseDirectory
)
$ErrorActionPreference = 'Stop'
$casePath = (Resolve-Path -LiteralPath $CaseDirectory).Path
$roaming = Join-Path $casePath 'roaming'
$local = Join-Path $casePath 'local'
$settingsPath = Join-Path $roaming 'SlayTheSpire2/default/1/settings.save'
$settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json -AsHashtable
foreach ($bus in 'master','sfx','bgm','ambience') { $settings["volume_$bus"] = 0 }
$settings | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $settingsPath -Encoding utf8NoBOM
$logPath = Join-Path $casePath 'game.log'
$arguments = '--headless --audio-driver Dummy --disable-vsync --max-fps 60 --force-steam=off --log-file "' + $logPath + '"'
Start-Process -FilePath (Join-Path $GameDirectory 'SlayTheSpire2.exe') -WorkingDirectory $GameDirectory `
    -ArgumentList $arguments -Environment @{ APPDATA=$roaming; LOCALAPPDATA=$local; COMBATSOLVER_HEADLESS='1'; DOTNET_gcServer='0'; COMPlus_gcServer='0' } `
    -WindowStyle Hidden -RedirectStandardOutput (Join-Path $casePath 'stdout.log') `
    -RedirectStandardError (Join-Path $casePath 'stderr.log') -PassThru
