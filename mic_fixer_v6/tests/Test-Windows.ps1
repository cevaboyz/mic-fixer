#Requires -Version 5.1
<# Test di integrazione in sola lettura: serve un microfono attivo. #>
[CmdletBinding()]
param([ValidateRange(2, 60)][int]$ObserveSeconds = 10)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not ('MicFixer.V6.Monitor' -as [type])) {
    Add-Type -Path @((Join-Path $root 'src\Controller.cs'), (Join-Path $root 'src\CoreAudio.cs'), (Join-Path $root 'src\Evidence.cs'))
}
$options = New-Object MicFixer.V6.Options
$options.ReadOnly = $true
$backend = New-Object MicFixer.V6.CoreAudioBackend ([MicFixer.V6.Diagnostics]::IgnoreCallback)
try {
    $all = $backend.ListDevices()
    if ($all.Length -eq 0) { throw 'Test non eseguibile: nessun microfono attivo.' }
    Write-Output ('PASS Enumerazione di {0} microfoni attivi' -f $all.Length)
    foreach ($role in @('All', 'Console', 'Multimedia', 'Communications')) {
        $options.Role = $role
        $selected = $backend.Resolve($options)
        Write-Output ('PASS Risoluzione ruolo {0}: {1} endpoint' -f $role, $selected.Length)
    }
    $options.Role = 'All'
    foreach ($device in $all) {
        $options.DeviceId = $device.Id
        $selected = $backend.Resolve($options)
        if ($selected.Length -ne 1 -or $selected[0].Id -cne $device.Id) { throw 'Selezione per ID errata.' }
        $endpoint = $backend.Open($device, [Guid]::NewGuid(), [MicFixer.V6.Diagnostics]::IgnoreCallback)
        try {
            $volume = $endpoint.ReadVolume()
            if ([float]::IsNaN($volume) -or $volume -lt 0 -or $volume -gt 1) { throw 'Volume non valido.' }
            Write-Output ('PASS Lettura {0}: {1:N2}% | mute {2} | notifiche {3}' -f $device.Name, ($volume * 100), $endpoint.ReadMute(), $endpoint.NotificationsActive)
        }
        finally { $endpoint.Dispose() }
        # Synthetic marker for a read-only probe, not a real observed volume drop.
        $probe = New-Object MicFixer.V6.DropInfo(0, $device.Id, $device.Name, 1, 1)
        $evidence = $backend.ReadEvidence($probe)
        if ($evidence.Error) { throw $evidence.Error }
        if ($evidence.Processes.Length -gt 8) { throw 'Limite processi superato.' }
        Write-Output ('PASS API sessioni microfono: {0} candidati; parziale {1}; nessuna attribuzione di responsabilita' -f $evidence.Processes.Length, $evidence.Partial)
    }
    $options.DeviceId = 'mic-fixer-test-id-inesistente'
    if ($backend.Resolve($options).Length -ne 0) { throw 'ID inesistente accettato.' }
    Write-Output 'PASS ID inesistente: nessun fallback verso altri dispositivi'
    $options.DeviceId = $null
}
finally { $backend.Dispose() }

$monitor = New-Object MicFixer.V6.Monitor($options)
$events = New-Object 'System.Collections.Generic.List[MicFixer.V6.LogEntry]'
$process = [Diagnostics.Process]::GetCurrentProcess()
try {
    $monitor.Start()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $cpuBefore = $process.TotalProcessorTime.TotalMilliseconds
    while ($watch.Elapsed.TotalSeconds -lt $ObserveSeconds) {
        [void]$monitor.WaitForUpdate(250)
        foreach ($entry in $monitor.Drain()) { $events.Add($entry) }
        if (-not $monitor.IsRunning) { throw ('Worker terminato: ' + $monitor.FatalError) }
    }
    $process.Refresh()
    $cpuDelta = $process.TotalProcessorTime.TotalMilliseconds - $cpuBefore
    $cpuOneCore = $cpuDelta / $watch.Elapsed.TotalMilliseconds * 100
    Write-Output ('MISURA {0:N1}s: CPU {1:N3}% di un core; WorkingSet {2:N1} MiB; memoria privata {3:N1} MiB' -f $watch.Elapsed.TotalSeconds, $cpuOneCore, ($process.WorkingSet64 / 1MB), ($process.PrivateMemorySize64 / 1MB))
}
finally {
    $monitor.Dispose()
    foreach ($entry in $monitor.Drain()) { $events.Add($entry) }
    $process.Dispose()
}
if ($events | Where-Object { $_.Level -in @('ERRORE', 'FATALE', 'CORREZIONE') }) { throw ($events | Out-String) }
if (-not ($events | Where-Object { $_.Level -eq 'CONNESSO' })) { throw 'Worker non collegato.' }
if (-not ($events | Where-Object { $_.Level -eq 'STOP' })) { throw 'Arresto non completato.' }
Write-Output 'PASS Worker MTA, osservazione in sola lettura e arresto con rilascio risorse'

# Hold the production mutex while starting a child: it must fail BEFORE it can
# start a worker or touch the volume. No second real guard is needed for this test.
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $identity.User.Value } finally { $identity.Dispose() }
$mutex = New-Object System.Threading.Mutex($false, ('Local\MicFixer.V4.' + $sid))
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { throw 'Chiudi MicFixer (v4 o v5) prima del test di istanza singola.' }
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $PSHOME 'powershell.exe'
    $info.Arguments = '-NoProfile -MTA -ExecutionPolicy Bypass -File "{0}" -RunForSeconds 1' -f (Join-Path $root 'MantieniVolume.ps1')
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardOutput = $true
    $child = [Diagnostics.Process]::Start($info)
    try {
        $outputTask = $child.StandardOutput.ReadToEndAsync()
        $errorTask = $child.StandardError.ReadToEndAsync()
        if (-not $child.WaitForExit(15000)) { $child.Kill(); throw 'Timeout del launcher.' }
        $childError = $errorTask.Result
        if ($child.ExitCode -ne 1 -or $childError -notmatch 'gia.*attivo') { throw ('Protezione istanza singola fallita: ' + $childError) }
        Write-Output 'PASS Seconda istanza rifiutata con exit code 1'
    }
    finally { $child.Dispose() }
}
finally { if ($owned) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
Write-Output 'PASS Integrazione Windows completata. Nessuna scrittura di volume o mute.'
