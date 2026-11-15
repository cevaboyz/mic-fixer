#Requires -Version 5.1
<#
.SYNOPSIS
Mantiene il volume dei microfoni selezionati al 100%, tramite Core Audio.
.DESCRIPTION
Nessuna dipendenza esterna. Notifiche native e watchdog, mute preservato,
recupero automatico, istanza singola per sessione utente, log con rotazione.
Usare -ListDevices o -Diagnose per verifiche senza modificare il volume.
#>
[CmdletBinding(DefaultParameterSetName = 'Monitor')]
param(
    [ValidateRange(0, 100)]
    [float]$TargetVolume = 100,
    [ValidateSet('All', 'Console', 'Multimedia', 'Communications')]
    [string]$Role = 'All',
    [string]$DeviceId,
    [Alias('BaseIntervalSeconds')]
    [ValidateRange(1, 60)]
    [int]$WatchdogSeconds = 5,
    [ValidateRange(100, 10000)]
    [int]$MinWriteMilliseconds = 250,
    [string]$LogPath = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MicFixer\MantieniVolume.log'),
    [ValidateRange(1, 100)]
    [int]$MaxLogMB = 1,
    [ValidateRange(1, 10)]
    [int]$LogBackups = 3,
    [Parameter(ParameterSetName = 'Monitor')]
    [switch]$Quiet,
    [Parameter(ParameterSetName = 'Monitor')]
    [switch]$DryRun,
    [Parameter(ParameterSetName = 'Monitor')]
    [ValidateRange(0, 86400)]
    [int]$RunForSeconds = 0,
    [Parameter(Mandatory = $true, ParameterSetName = 'List')]
    [switch]$ListDevices,
    [Parameter(Mandatory = $true, ParameterSetName = 'Diagnose')]
    [switch]$Diagnose,
    [Parameter(Mandatory = $true, ParameterSetName = 'Test')]
    [switch]$Test
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$exitCode = 0
$mutex = $null
$ownsMutex = $false
$monitor = $null
$logger = $null
$script:logWarning = $false

function Write-Events {
    param([object[]]$Entries)
    foreach ($entry in $Entries) {
        if ($null -ne $logger) {
            $written = $logger.Write($entry)
            if (-not $written -and -not $script:logWarning) {
                Write-Warning ('Log su file non disponibile: {0}. Il controllo audio continua; nuovo tentativo tra 30 s.' -f $logger.LastError)
                $script:logWarning = $true
            }
            if ($written) { $script:logWarning = $false }
        }
        if (-not $Quiet -or $entry.Level -in @('ERRORE', 'FATALE', 'AVVISO')) {
            Write-Host $entry.ToString()
        }
    }
}

try {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Questo programma richiede Windows.' }
    if ($Test) {
        & (Join-Path $PSScriptRoot 'tests\Run-Tests.ps1')
        return
    }
    if (-not ('MicFixer.V6.Monitor' -as [type])) {
        Add-Type -Path @((Join-Path $PSScriptRoot 'src\Controller.cs'), (Join-Path $PSScriptRoot 'src\CoreAudio.cs'), (Join-Path $PSScriptRoot 'src\Evidence.cs'))
    }

    $options = New-Object MicFixer.V6.Options
    $options.Target = $TargetVolume / 100.0
    # ValidateSet is case insensitive; the native options use canonical names.
    $options.Role = @('All', 'Console', 'Multimedia', 'Communications') | Where-Object { $_ -eq $Role }
    $options.DeviceId = $DeviceId
    $options.WatchdogMilliseconds = $WatchdogSeconds * 1000
    $options.MinWriteMilliseconds = $MinWriteMilliseconds
    $options.ReadOnly = [bool]$DryRun
    $options.Validate()

    if ($ListDevices -or $Diagnose) {
        # No PowerShell scriptblocks on native callback threads.
        $backend = New-Object MicFixer.V6.CoreAudioBackend ([MicFixer.V6.Diagnostics]::IgnoreCallback)
        try {
            if ($ListDevices) { $backend.ListDevices(); return }
            $devices = $backend.Resolve($options)
            if ($devices.Length -eq 0) { throw 'Nessun microfono selezionato disponibile. Usa -ListDevices per vedere i dispositivi attivi.' }
            foreach ($device in $devices) {
                $endpoint = $null
                try {
                    $endpoint = $backend.Open($device, [Guid]::NewGuid(), [MicFixer.V6.Diagnostics]::IgnoreCallback)
                    [pscustomobject]@{
                        Name = $device.Name
                        Id = $device.Id
                        VolumePercent = [math]::Round($endpoint.ReadVolume() * 100, 2)
                        Muted = $endpoint.ReadMute()
                        VolumeNotifications = $endpoint.NotificationsActive
                        DeviceNotifications = $backend.NotificationsActive
                    }
                }
                finally { if ($null -ne $endpoint) { $endpoint.Dispose() } }
            }
        }
        finally { $backend.Dispose() }
        return
    }

    # A second v4 instance with a different target would otherwise fight this one.
    # DryRun is a passive observer and can coexist with the running guard.
    if (-not $DryRun) {
        $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
        try { $sid = $identity.User.Value } finally { $identity.Dispose() }
        $mutex = New-Object System.Threading.Mutex($false, ('Local\MicFixer.V4.' + $sid))
        try { $ownsMutex = $mutex.WaitOne(0) }
        catch [System.Threading.AbandonedMutexException] { $ownsMutex = $true }
        if (-not $ownsMutex) { throw 'MicFixer e'' gia'' attivo in questa sessione utente.' }
    }
    # Passive observers do not share the running guard's rotating log by default.
    if ($DryRun -and -not $PSBoundParameters.ContainsKey('LogPath')) {
        $LogPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('MicFixer\Osservazione-{0}.log' -f $PID)
    }
    try { $logger = New-Object MicFixer.V6.RotatingLog($LogPath, ($MaxLogMB * 1MB), $LogBackups) }
    catch { Write-Warning ('Percorso log non utilizzabile: {0}. Il controllo audio continua senza log su file.' -f $_.Exception.Message) }
    Write-Events @([MicFixer.V6.LogEntry]::new('AVVIO', ('Target {0}% | Ruolo {1} | Sola lettura {2} | Ctrl+C per terminare' -f $TargetVolume, $Role, [bool]$DryRun)))
    $monitor = New-Object MicFixer.V6.Monitor($options)
    $monitor.Start()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($monitor.IsRunning) {
        [void]$monitor.WaitForUpdate(500)
        Write-Events $monitor.Drain()
        if ($RunForSeconds -gt 0 -and $clock.Elapsed.TotalSeconds -ge $RunForSeconds) { break }
    }
    if ($monitor.FatalError) { throw $monitor.FatalError }
}
catch {
    $exitCode = 1
    Write-Error -Message $_.Exception.Message -ErrorAction Continue
}
finally {
    if ($null -ne $monitor) {
        try { $monitor.Dispose() }
        catch { $exitCode = 1; Write-Warning $_.Exception.Message }
        Write-Events $monitor.Drain()
        if ($monitor.FatalError -and $exitCode -eq 0) {
            $exitCode = 1
            Write-Error -Message $monitor.FatalError -ErrorAction Continue
        }
    }
    if ($ownsMutex) { $mutex.ReleaseMutex() }
    if ($null -ne $mutex) { $mutex.Dispose() }
}
if ($exitCode -ne 0) { exit $exitCode }
