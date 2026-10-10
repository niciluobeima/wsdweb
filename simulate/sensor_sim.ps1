# Temperature/Humidity sensor simulator with periodic ALARM injection
# Two devices (BN=1, BN=2) report every 1s; every ~40s one device sends out-of-limit values for ~6s
# Runs forever until stopped (Ctrl+C or kill the process)
# Usage: powershell -ExecutionPolicy Bypass -File sensor_sim.ps1
$ErrorActionPreference = 'Stop'

$Endpoint = 'http://localhost:86/BoxData'
$Devices  = @(1, 2)          # existing device numbers
$Interval = 1                # 1s per round (each device reports one packet per round)

# Per-device baseline temp/humidity (within thresholds 10-30C / 30-70%)
$Base = @{ 1 = @{ T = 24.5; H = 52.0 }; 2 = @{ T = 26.0; H = 48.0 } }
$Rand = New-Object System.Random

# Alarm injection: every AlarmCycle rounds, the first AlarmLen rounds send out-of-limit values.
# Alarm type rotates across windows: 0 temp-high / 1 humi-high / 2 temp-low / 3 humi-low
$AlarmCycle = 40
$AlarmLen   = 6

$ok = 0; $fail = 0; $failMsg = @(); $alarmCount = 0
$alarmBN = 1; $alarmType = 0

$r = 0
while ($true) {
    $r++
    $pos = $r % $AlarmCycle
    $alarmRound = $pos -lt $AlarmLen
    if ($alarmRound -and $pos -eq 0) {
        # new alarm window: pick device + next alarm type
        $alarmBN   = $Rand.Next(2) + 1          # 1 or 2
        $alarmType = [int](($r / $AlarmCycle) % 4)
        $alarmCount++
    }
    foreach ($bn in $Devices) {
        $useAlarm = $alarmRound -and ($bn -eq $alarmBN)
        if ($useAlarm) {
            switch ($alarmType) {
                0 { $t = [math]::Round(31.0 + $Rand.NextDouble() * 3.0, 1); $h = [math]::Round($Base[$bn].H + ($Rand.NextDouble() * 4.0 - 2.0), 1) }  # temp high (>30)
                1 { $t = [math]::Round($Base[$bn].T + ($Rand.NextDouble() * 1.6 - 0.8), 1); $h = [math]::Round(72.0 + $Rand.NextDouble() * 6.0, 1) }  # humi high (>70)
                2 { $t = [math]::Round(6.0 + $Rand.NextDouble() * 3.0, 1); $h = [math]::Round($Base[$bn].H + ($Rand.NextDouble() * 4.0 - 2.0), 1) }  # temp low (<10)
                3 { $t = [math]::Round($Base[$bn].T + ($Rand.NextDouble() * 1.6 - 0.8), 1); $h = [math]::Round(24.0 + $Rand.NextDouble() * 5.0, 1) }  # humi low (<30)
            }
        } else {
            $t = [math]::Round($Base[$bn].T + ($Rand.NextDouble() * 1.6 - 0.8), 1)
            $h = [math]::Round($Base[$bn].H + ($Rand.NextDouble() * 6.0 - 3.0), 1)
        }
        $body = '[{"BN":"' + $bn + '","DT":"3","V":' + $t + '},{"BN":"' + $bn + '","DT":"4","V":' + $h + '}]'
        try {
            $resp = Invoke-WebRequest -Uri $Endpoint -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 10 -UseBasicParsing
            if ($resp.Content -match '0x00') { $ok++ } else { $fail++; $failMsg += "R$r BN=$bn resp=$($resp.Content)" }
        } catch {
            $fail++; $failMsg += "R$r BN=$bn ERR=$($_.Exception.Message)"
        }
    }
    $ts = Get-Date -Format 'HH:mm:ss'
    # print every 10 normal rounds; always print alarm windows
    if ($alarmRound) {
        Write-Host ("[{0}] round {1} ALARM bn={2} type={3} | ok={4} fail={5} alarmWin={6}" -f $ts, $r, $alarmBN, $alarmType, $ok, $fail, $alarmCount)
    } elseif ($r % 10 -eq 0) {
        Write-Host ("[{0}] round {1} done | ok={2} fail={3} alarmWin={4}" -f $ts, $r, $ok, $fail, $alarmCount)
    }
    Start-Sleep -Seconds $Interval
}
