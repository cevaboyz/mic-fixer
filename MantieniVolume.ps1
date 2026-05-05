#Requires -Version 5.1

<#
.SYNOPSIS
    Mantiene il volume di registrazione del microfono predefinito a un livello
    specifico, con TUI animata, peak meter live e log su file.

.DESCRIPTION
    Versione 3.0. Loop di controllo periodico sul volume del dispositivo di
    registrazione predefinito. Se il volume scende sotto il target, lo
    reimposta automaticamente e identifica i sospetti (foreground app +
    processi audio noti in esecuzione). Visualizza una TUI live con barra
    volume, peak meter del segnale entrante (via Core Audio
    IAudioMeterInformation), sparkline trend, contatori e log eventi.

.NOTES
    Prerequisiti:
      - Windows 10 1809+ con PowerShell 5.1 (preinstallato).
      - Il modulo 'AudioDeviceCmdlets' viene installato automaticamente da
        PowerShell Gallery al primo avvio (scope utente, no admin).
      - Console UTF-8 e font con supporto Braille + Block Elements (Cascadia
        Mono o Consolas in Windows Terminal vanno bene).
    Parametri:
      -TargetVolume         volume target 0-100 (default 100)
      -BaseIntervalSeconds  polling base in secondi (default 5)
      -LogPath              path del file di log (default: cartella script)
      -NoPeak               disabilita peak meter + sessione WASAPI (max stabilita')
      -Test                 esegue la suite di test integrata
#>

param(
    [float]$TargetVolume        = 100.0,
    [int]  $BaseIntervalSeconds = 5,
    [string]$LogPath            = (Join-Path $PSScriptRoot 'MantieniVolume.log'),
    [switch]$Test,
    # -NoPeak disattiva la sessione WASAPI keep-alive e la lettura del peak
    # meter. Modalita' "max stabilita'": usa solo le API di AudioDeviceCmdlets
    # piu' la session enumeration (per identificare il colpevole) - nessuna
    # cattura audio attiva da parte nostra.
    [switch]$NoPeak
)

# =============================================================================
# 0. Bootstrap: auto-installazione del modulo AudioDeviceCmdlets se mancante
# =============================================================================

function Ensure-AudioDeviceCmdlets {
    # Gia' caricato in questa sessione?
    if (Get-Module -Name AudioDeviceCmdlets) { return $true }

    # Disponibile come modulo installato? Importa.
    if (Get-Module -ListAvailable -Name AudioDeviceCmdlets) {
        try { Import-Module AudioDeviceCmdlets -ErrorAction Stop; return $true } catch { }
    }

    # Modulo bundle locale? (./modules/AudioDeviceCmdlets/...)
    $localPsd1 = Join-Path $PSScriptRoot 'modules\AudioDeviceCmdlets\AudioDeviceCmdlets.psd1'
    if (Test-Path $localPsd1) {
        try { Import-Module $localPsd1 -ErrorAction Stop; return $true } catch { }
    }

    # Auto-installazione dal PowerShell Gallery.
    Write-Host ''
    Write-Host '=== Setup iniziale (una-tantum) ===' -ForegroundColor Cyan
    Write-Host "Modulo 'AudioDeviceCmdlets' non trovato."
    Write-Host 'Installazione da PowerShell Gallery (scope: utente, no admin).'
    Write-Host ''

    try {
        # PSGallery richiede TLS 1.2; su Win10 default e' Tls/Tls11.
        try {
            [Net.ServicePointManager]::SecurityProtocol =
                [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        } catch { }

        # NuGet provider serve a Install-Module ed e' spesso assente al primo uso.
        $nuget = Get-PackageProvider -Name NuGet -ErrorAction SilentlyContinue
        if (-not $nuget -or $nuget.Version -lt [version]'2.8.5.201') {
            Write-Host '  - Installazione provider NuGet...' -ForegroundColor Gray
            Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Scope CurrentUser -Force -ErrorAction Stop | Out-Null
        }

        # Considera PSGallery affidabile per evitare il prompt interattivo.
        $repo = Get-PSRepository -Name PSGallery -ErrorAction SilentlyContinue
        if ($repo -and $repo.InstallationPolicy -ne 'Trusted') {
            Set-PSRepository -Name PSGallery -InstallationPolicy Trusted -ErrorAction SilentlyContinue
        }

        Write-Host '  - Installazione AudioDeviceCmdlets...' -ForegroundColor Gray
        Install-Module -Name AudioDeviceCmdlets -Scope CurrentUser -Force -AllowClobber -ErrorAction Stop
        Import-Module AudioDeviceCmdlets -ErrorAction Stop
        Write-Host '  - OK, modulo pronto.' -ForegroundColor Green
        Write-Host ''
        Start-Sleep -Milliseconds 700
        return $true
    }
    catch {
        Write-Host ''
        Write-Host 'ERRORE durante l''installazione automatica:' -ForegroundColor Red
        Write-Host ('  ' + $_.Exception.Message) -ForegroundColor Red
        Write-Host ''
        Write-Host 'Possibili cause:' -ForegroundColor Yellow
        Write-Host '  - nessuna connessione internet'
        Write-Host '  - firewall/proxy aziendale che blocca PowerShell Gallery'
        Write-Host '  - Windows troppo vecchio (servono Win10 1809+ e PS 5.1)'
        Write-Host ''
        Write-Host 'Soluzione manuale: apri PowerShell e digita:' -ForegroundColor Yellow
        Write-Host '  Install-Module -Name AudioDeviceCmdlets -Scope CurrentUser' -ForegroundColor White
        Write-Host 'Poi rilancia questo script.' -ForegroundColor Yellow
        Write-Host ''
        Write-Host 'Premi INVIO per chiudere...'
        $null = Read-Host
        return $false
    }
}

if (-not (Ensure-AudioDeviceCmdlets)) { exit 1 }

# =============================================================================
# 1. Add-Type: Core Audio meter + foreground process via P/Invoke
# =============================================================================

$cs = @'
using System;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace MicFixer {

    // NB: NON dichiariamo MMDeviceEnumerator come [ComImport] public class.
    // Farlo registrerebbe il nostro tipo come RCW di default per il CLSID
    // BCDE0395-..., causando conflitti con AudioDeviceCmdlets che ottiene
    // poi un MicFixer.MMDeviceEnumerator e fallisce nel cast al suo tipo.
    // Istanziamo invece via Type.GetTypeFromCLSID + Activator.CreateInstance,
    // che restituisce un System.__ComObject neutro.

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    public interface IMMDeviceEnumerator {
        int NotImpl1();
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    public interface IMMDevice {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    public interface IAudioMeterInformation {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }

    // IAudioClient + IAudioCaptureClient: apriamo una sessione di cattura
    // per tenere "vivo" il motore audio sul device. IAudioMeterInformation
    // restituisce 0 sui device di cattura quando nessun client sta
    // streammando sull'endpoint - servono campioni in transito.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    public interface IAudioClient {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr pClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr pDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    public interface IAudioCaptureClient {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out long pu64DevicePosition, out long pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint NumFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    // Session enumeration -> identifies precisely which processes own a
    // capture session on the device at the moment of the volume change.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    public interface IAudioSessionManager2 {
        int NotImpl_GetAudioSessionControl();
        int NotImpl_GetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator ppEnumerator);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    public interface IAudioSessionEnumerator {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    public interface IAudioSessionControl2 {
        [PreserveSig] int GetState(out int state);
        int NotImpl_GetDisplayName();
        int NotImpl_SetDisplayName();
        int NotImpl_GetIconPath();
        int NotImpl_SetIconPath();
        int NotImpl_GetGroupingParam();
        int NotImpl_SetGroupingParam();
        int NotImpl_RegisterAudioSessionNotification();
        int NotImpl_UnregisterAudioSessionNotification();
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    public class SessionInfo {
        public uint   ProcessId;
        public string ProcessName;
        public int    State;          // 0=Inactive, 1=Active, 2=Expired
        public bool   IsSystemSounds;
    }

    public class Meter : IDisposable {
        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_Meter         = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid IID_SMgr2         = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        private static readonly Guid IID_AudioClient   = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_CaptureClient = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        private IMMDeviceEnumerator _enum;
        private IMMDevice _dev;
        private IAudioMeterInformation _meter;
        private IAudioClient _audioClient;
        private IAudioCaptureClient _captureClient;
        public bool KeepAliveActive { get; private set; }

        public Meter() {
            // Crea un System.__ComObject neutro via CLSID; il marshaller fa la
            // QueryInterface a IMMDeviceEnumerator senza intercettare il
            // typename globale per quel CLSID.
            Type comType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (comType == null) throw new InvalidOperationException("MMDeviceEnumerator CLSID non risolvibile");
            object enumObj = Activator.CreateInstance(comType);
            _enum = (IMMDeviceEnumerator)enumObj;
            int hr = _enum.GetDefaultAudioEndpoint(1, 0, out _dev); // eCapture, eConsole
            if (hr != 0) throw new InvalidOperationException("GetDefaultAudioEndpoint HR=0x" + hr.ToString("X8"));
            object obj; Guid g = IID_Meter;
            hr = _dev.Activate(ref g, 23, IntPtr.Zero, out obj); // CLSCTX_ALL
            if (hr != 0) throw new InvalidOperationException("Activate HR=0x" + hr.ToString("X8"));
            _meter = (IAudioMeterInformation)obj;
            // NB: la keep-alive WASAPI e' opt-in via EnableKeepAlive().
            // Senza di essa, GetPeakValue ritorna 0 finche' nessun'altra
            // app sta catturando dal mic.
        }

        public bool EnableKeepAlive() {
            if (_audioClient != null) return true;
            try {
                Guid gAC = IID_AudioClient;
                object clientObj;
                if (_dev.Activate(ref gAC, 23, IntPtr.Zero, out clientObj) != 0) return false;
                _audioClient = (IAudioClient)clientObj;
                IntPtr pFormat = IntPtr.Zero;
                if (_audioClient.GetMixFormat(out pFormat) != 0 || pFormat == IntPtr.Zero) return false;
                try {
                    // shared mode (0), no flags (0), buffer 1 secondo (10_000_000 unita' da 100ns)
                    if (_audioClient.Initialize(0, 0, 10000000L, 0, pFormat, IntPtr.Zero) != 0) return false;
                    Guid gCC = IID_CaptureClient;
                    object captObj;
                    if (_audioClient.GetService(ref gCC, out captObj) != 0) return false;
                    _captureClient = (IAudioCaptureClient)captObj;
                    if (_audioClient.Start() != 0) return false;
                    KeepAliveActive = true;
                    return true;
                } finally {
                    Marshal.FreeCoTaskMem(pFormat);
                }
            } catch {
                return false;
            }
        }

        private void DrainCaptureBuffer() {
            if (_captureClient == null) return;
            try {
                uint packetSize;
                int safety = 32;
                while (safety-- > 0 && _captureClient.GetNextPacketSize(out packetSize) == 0 && packetSize > 0) {
                    IntPtr ppData; uint numFrames; uint flags; long pos; long qpc;
                    if (_captureClient.GetBuffer(out ppData, out numFrames, out flags, out pos, out qpc) != 0) break;
                    _captureClient.ReleaseBuffer(numFrames);
                }
            } catch { }
        }

        private int _drainCounter = 0;
        public float GetPeak() {
            // Buffer da 1s drenato ogni 5 chiamate (~500ms se chiamato a 10Hz):
            // riduce le chiamate COM senza rischiare overflow.
            if (_captureClient != null && ++_drainCounter >= 5) {
                DrainCaptureBuffer();
                _drainCounter = 0;
            }
            float v; int hr = _meter.GetPeakValue(out v);
            if (hr != 0) throw new InvalidOperationException("GetPeakValue HR=0x" + hr.ToString("X8"));
            return v;
        }
        public SessionInfo[] GetCaptureSessions() {
            var list = new System.Collections.Generic.List<SessionInfo>();
            object mgrObj; Guid g = IID_SMgr2;
            int hr = _dev.Activate(ref g, 23, IntPtr.Zero, out mgrObj);
            if (hr != 0) return list.ToArray();
            IAudioSessionManager2 mgr = null;
            IAudioSessionEnumerator e = null;
            try {
                mgr = (IAudioSessionManager2)mgrObj;
                if (mgr.GetSessionEnumerator(out e) != 0) return list.ToArray();
                int count;
                if (e.GetCount(out count) != 0) return list.ToArray();
                for (int i = 0; i < count; i++) {
                    object ctrlObj = null;
                    try {
                        if (e.GetSession(i, out ctrlObj) != 0 || ctrlObj == null) continue;
                        var ctrl2 = (IAudioSessionControl2)ctrlObj;
                        int state = 0; uint pid = 0;
                        ctrl2.GetState(out state);
                        ctrl2.GetProcessId(out pid);
                        int isSys = ctrl2.IsSystemSoundsSession();
                        string name;
                        if (pid == 0) { name = "<system>"; }
                        else {
                            try { name = Process.GetProcessById((int)pid).ProcessName; }
                            catch { name = "<PID " + pid + ">"; }
                        }
                        list.Add(new SessionInfo {
                            ProcessId      = pid,
                            ProcessName    = name,
                            State          = state,
                            IsSystemSounds = (isSys == 0)
                        });
                    } catch { }
                    finally {
                        if (ctrlObj != null) { try { Marshal.ReleaseComObject(ctrlObj); } catch { } }
                    }
                }
            } finally {
                if (e   != null) { try { Marshal.ReleaseComObject(e);   } catch { } }
                if (mgr != null) { try { Marshal.ReleaseComObject(mgr); } catch { } }
            }
            return list.ToArray();
        }
        public void Dispose() {
            if (_captureClient != null) { try { Marshal.ReleaseComObject(_captureClient); } catch { } _captureClient = null; }
            if (_audioClient   != null) {
                try { _audioClient.Stop(); } catch { }
                try { Marshal.ReleaseComObject(_audioClient); } catch { }
                _audioClient = null;
            }
            if (_meter != null) { Marshal.ReleaseComObject(_meter); _meter = null; }
            if (_dev   != null) { Marshal.ReleaseComObject(_dev);   _dev   = null; }
            if (_enum  != null) { Marshal.ReleaseComObject(_enum);  _enum  = null; }
            KeepAliveActive = false;
        }
    }

    public static class Foreground {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        public static string Get() {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return "<nessuna finestra>";
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            try { var p = Process.GetProcessById((int)pid); return p.ProcessName + " (PID " + pid + ")"; }
            catch { return "<PID " + pid + ">"; }
        }
    }
}
'@

try { Add-Type -TypeDefinition $cs -ErrorAction Stop } catch {
    if ($_.Exception.Message -notmatch 'already exists') { throw }
}

# =============================================================================
# 2. Capability detection + costanti UI (Unicode generato a runtime)
# =============================================================================

try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$Esc = [char]27

$useAnsi = $false
try {
    $useAnsi = $Host.UI.SupportsVirtualTerminal -or
               ($null -ne $env:WT_SESSION) -or
               ([System.Environment]::OSVersion.Version.Build -ge 17763)
} catch { $useAnsi = $false }

# Caratteri Unicode definiti via [char] per evitare problemi di encoding del file
$BlockFull = [string][char]0x2588   # block full
$BlockDim  = [string][char]0x2591   # light shade
$Ellipsis  = [string][char]0x2026   # ellipsis
$Arrow     = '->'

$SparkChars = @(
    [string][char]0x2581, [string][char]0x2582, [string][char]0x2583, [string][char]0x2584,
    [string][char]0x2585, [string][char]0x2586, [string][char]0x2587, [string][char]0x2588
)
$SpinnerFrames = @(
    [string][char]0x280B, [string][char]0x2819, [string][char]0x2839, [string][char]0x2838,
    [string][char]0x283C, [string][char]0x2834, [string][char]0x2826, [string][char]0x2827,
    [string][char]0x2807, [string][char]0x280F
)
$Bx = @{
    TL = [string][char]0x2554   # double top-left
    TR = [string][char]0x2557   # double top-right
    BL = [string][char]0x255A   # double bottom-left
    BR = [string][char]0x255D   # double bottom-right
    H  = [string][char]0x2550   # double horizontal
    V  = [string][char]0x2551   # double vertical
    LT = [string][char]0x2560   # double left tee
    RT = [string][char]0x2563   # double right tee
}

# Dimensioni layout: valori iniziali (78x23 minimo). Vengono rimpiazzati
# da Update-Layout in funzione delle dimensioni del terminale; lo script
# riadatta automaticamente bar, sparkline e log box quando si ridimensiona.
$MinBoxWidth   = 78
$MinBoxHeight  = 23
$BoxWidth      = $MinBoxWidth
$InnerWidth    = $BoxWidth - 2
$BarWidth      = 50
$SparkWidth    = 55
$PulseColors   = @("$Esc[91m","$Esc[93m","$Esc[97m","$Esc[93m","$Esc[91m","$Esc[95m")
$SparkPalette  = @(22,28,34,40,46,82,118,154)

# Whitelist app sospette (lowercase, senza estensione)
$AudioApps = @(
    'discord','discordptb','discordcanary',
    'skype','teams','msteams','ms-teams','zoom','slack',
    'chrome','msedge','firefox','brave','opera','vivaldi',
    'obs','obs64','obs32','streamlabs obs','streamlabs','xsplit',
    'audacity','vscode','code','spotify',
    'whatsapp','telegram','signal','element',
    'webexmta','webex','goto','gotomeeting',
    'mumble','teamspeak','ts3client_win64',
    'overwolf','riotclientux','battlenet','steam',
    'vlc','foobar2000','wechat','viber'
)

# =============================================================================
# 3. Stato globale
# =============================================================================

$script:State = [ordered]@{
    TargetVolume        = $TargetVolume
    BaseIntervalSec     = $BaseIntervalSeconds
    DynMultiplier       = 1.5
    MaxStableCycles     = 5
    UiTickMs            = 100
    SparklineLength     = $SparkWidth
    PulseFrames         = 12
    LogVisibleCount     = 5
    LogPath             = $LogPath

    MicrophoneName      = $null
    CurrentVolume       = 0.0
    LastVolume          = 0.0
    PeakValue           = 0.0
    Meter               = $null
    MeterFailedAtMs     = 0
    MeterRetryDelayMs   = 5000

    StableCycles        = 0
    CycleCount          = 0
    CorrectionCount     = 0
    LastCorrectionTime  = $null
    CurrentInterval     = $BaseIntervalSeconds
    NextAudioCheckMs    = 0

    History             = New-Object 'System.Collections.Generic.Queue[float]'
    LogEntries          = New-Object 'System.Collections.Generic.Queue[object]'

    SpinnerIndex        = 0
    PulseRemaining      = 0
    StartTime           = Get-Date
    LastError           = $null
    LastResourceCheckMs = 0
    Cpu                 = 0.0
    RamMb               = 0.0
    DirtyRegions        = New-Object 'System.Collections.Generic.HashSet[string]'
    UseAnsi             = $useAnsi
    WindowWidth         = & { try { [Console]::WindowWidth }  catch { 80 } }
    WindowHeight        = & { try { [Console]::WindowHeight } catch { 24 } }
    Rows                = @{
        TopBorder = 0; Header = 1; SepHeader = 2; EmptyTop = 3
        VolumeBar = 4; PeakBar = 5; EmptyMid1 = 6; Sparkline = 7; EmptyMid2 = 8
        SepBars = 9; Stats1 = 10; Stats2 = 11; Stats3 = 12; SepStats = 13
        LogHeader = 14; LogStart = 15; SepLog = 20; Footer = 21; BottomBorder = 22
    }
}

# =============================================================================
# 4. Helper rendering primitivi
# =============================================================================

function Move-Cursor {
    param([int]$row, [int]$col)
    if ($script:State.UseAnsi) { return ('{0}[{1};{2}H' -f $Esc, ($row + 1), ($col + 1)) }
    [Console]::SetCursorPosition($col, $row); return ''
}

function Write-At {
    param([int]$row, [int]$col, [string]$text)
    if ($script:State.UseAnsi) {
        [Console]::Write((Move-Cursor $row $col) + $text)
    } else {
        [Console]::SetCursorPosition($col, $row)
        [Console]::Write($text)
    }
}

function Hide-Cursor { if ($script:State.UseAnsi) { [Console]::Write("$Esc[?25l") } }
function Show-Cursor { if ($script:State.UseAnsi) { [Console]::Write("$Esc[?25h") } }

function Set-RegionDirty {
    param([string[]]$Regions)
    foreach ($r in $Regions) { [void]$script:State.DirtyRegions.Add($r) }
}

function Update-Layout {
    # Ricalcola dimensioni e posizioni in base alle dimensioni attuali del
    # terminale. Chiamata al boot e su resize. Tutto cresce in larghezza
    # (volume bar, peak bar, sparkline) e in altezza (numero di voci di log).
    $w = & { try { [Console]::WindowWidth }  catch { $MinBoxWidth } }
    $h = & { try { [Console]::WindowHeight } catch { $MinBoxHeight } }
    if ($w -lt $MinBoxWidth)  { $w = $MinBoxWidth }
    if ($h -lt $MinBoxHeight) { $h = $MinBoxHeight }

    $script:BoxWidth        = $w
    $script:InnerWidth      = $w - 2
    # Volume / Peak bar: prefisso 13 + ']  XXX%' 7 + 6 di margine = 26 char overhead
    $script:BarWidth        = $script:InnerWidth - 26
    # Sparkline: prefisso 12 + '  N samp' 9 = 21 char overhead
    $script:SparkWidth      = $script:InnerWidth - 21

    $script:State.WindowWidth     = $w
    $script:State.WindowHeight    = $h
    # Layout fisso 18 righe (header, bars, stats, footer + bordi); il resto
    # va alla log box. Minimo 5 voci, nessun massimo.
    $logCount = [math]::Max(5, $h - 18)
    $script:State.LogVisibleCount = $logCount

    $script:State.Rows = @{
        TopBorder    = 0
        Header       = 1
        SepHeader    = 2
        EmptyTop     = 3
        VolumeBar    = 4
        PeakBar      = 5
        EmptyMid1    = 6
        Sparkline    = 7
        EmptyMid2    = 8
        SepBars      = 9
        Stats1       = 10
        Stats2       = 11
        Stats3       = 12
        SepStats     = 13
        LogHeader    = 14
        LogStart     = 15
        SepLog       = 15 + $logCount
        Footer       = 16 + $logCount
        BottomBorder = 17 + $logCount
    }
}

function Strip-Ansi {
    param([string]$s)
    [regex]::Replace($s, "$Esc\[[0-9;]*[a-zA-Z]", '')
}

function Pad-Line {
    param([string]$content, [int]$width)
    $stripped = Strip-Ansi $content
    $pad = $width - $stripped.Length
    if ($pad -gt 0) { return $content + (' ' * $pad) }
    if ($pad -lt 0) {
        # tronca preservando le sequenze ANSI gia' inserite
        $target = $stripped.Length + $pad   # = $width
        $sb = New-Object System.Text.StringBuilder
        $j = 0
        $visibleSeen = 0
        while ($j -lt $content.Length -and $visibleSeen -lt $target) {
            $ch = $content[$j]
            if ($ch -eq $Esc) {
                while ($j -lt $content.Length -and $content[$j] -notmatch '[a-zA-Z]') {
                    [void]$sb.Append($content[$j]); $j++
                }
                if ($j -lt $content.Length) { [void]$sb.Append($content[$j]); $j++ }
                continue
            }
            [void]$sb.Append($ch); $j++; $visibleSeen++
        }
        if ($script:State.UseAnsi) { [void]$sb.Append("$Esc[0m") }
        return $sb.ToString()
    }
    return $content
}

# =============================================================================
# 5. Helper grafici
# =============================================================================

function New-VolumeBar {
    param([float]$value, [int]$width, [bool]$pulsing)
    $value  = [math]::Max(0, [math]::Min(100, $value))
    $filled = [int][math]::Round(($value / 100.0) * $width)
    $rest   = $width - $filled
    if (-not $script:State.UseAnsi) {
        return ($BlockFull * $filled) + ($BlockDim * $rest)
    }
    $color = if ($pulsing)         { $PulseColors[$script:State.SpinnerIndex % 6] }
             elseif ($value -ge 95) { "$Esc[92m" }
             elseif ($value -ge 60) { "$Esc[93m" }
             else                    { "$Esc[91m" }
    "$color" + ($BlockFull * $filled) + "$Esc[90m" + ($BlockDim * $rest) + "$Esc[0m"
}

function New-PeakBar {
    param([float]$value, [int]$width)
    $value  = [math]::Max(0, [math]::Min(100, $value))
    $filled = [int][math]::Round(($value / 100.0) * $width)
    $rest   = $width - $filled
    if (-not $script:State.UseAnsi) {
        return ($BlockFull * $filled) + ($BlockDim * $rest)
    }
    "$Esc[96m" + ($BlockFull * $filled) + "$Esc[90m" + ($BlockDim * $rest) + "$Esc[0m"
}

function New-Sparkline {
    param([float[]]$samples, [int]$width)
    $sb = New-Object System.Text.StringBuilder
    $count = if ($samples) { $samples.Count } else { 0 }
    if ($count -lt $width) { [void]$sb.Append(' ' * ($width - $count)) }
    $start = [math]::Max(0, $count - $width)
    for ($i = $start; $i -lt $count; $i++) {
        $v = [float]$samples[$i]
        $idx = [math]::Min(7, [math]::Max(0, [int][math]::Floor($v / 12.5)))
        if ($script:State.UseAnsi) {
            [void]$sb.Append("$Esc[38;5;$($SparkPalette[$idx])m")
        }
        [void]$sb.Append($SparkChars[$idx])
    }
    if ($script:State.UseAnsi) { [void]$sb.Append("$Esc[0m") }
    $sb.ToString()
}

function Get-SpinnerFrame { $SpinnerFrames[$script:State.SpinnerIndex % $SpinnerFrames.Count] }

function Format-Uptime {
    param([datetime]$start)
    $span = (Get-Date) - $start
    '{0:00}:{1:00}:{2:00}' -f [int]$span.TotalHours, $span.Minutes, $span.Seconds
}

# =============================================================================
# 6. Helper logica audio
# =============================================================================

function Get-CurrentVolumeFloat {
    $raw = Get-AudioDevice -RecordingVolume -ErrorAction Stop
    if ($raw -is [string] -and $raw.EndsWith('%')) {
        return [float]($raw.TrimEnd('%').Trim())
    }
    if ($raw -is [float] -or $raw -is [int]) { return [float]$raw }
    throw "Formato volume non riconosciuto: $raw"
}

function Initialize-Meter {
    if ($null -ne $script:State.Meter) {
        try { $script:State.Meter.Dispose() } catch { }
        $script:State.Meter = $null
    }
    try {
        $script:State.Meter = New-Object MicFixer.Meter
        # Keep-alive opt-in: senza -NoPeak attiviamo la sessione WASAPI cosi'
        # GetPeakValue ritorna campioni reali anche in assenza di altri client.
        if (-not $NoPeak -and $null -ne $script:State.Meter) {
            try { [void]$script:State.Meter.EnableKeepAlive() } catch { }
        }
    } catch {
        $script:State.Meter = $null
    }
}

function Update-Peak {
    # Modalita' -NoPeak: peak meter completamente disattivato.
    # Sentinel -1 indica al renderer di mostrare lo stato "off".
    if ($NoPeak) {
        $script:State.PeakValue = -1.0
        return
    }
    if ($null -eq $script:State.Meter) {
        $now = if ($null -ne $script:Sw) { $script:Sw.ElapsedMilliseconds } else { 0 }
        # Throttle: dopo un fallimento aspetta MeterRetryDelayMs prima di ritentare,
        # cosi' un device scollegato non genera 10 New-Object al secondo.
        if ($script:State.MeterFailedAtMs -gt 0 -and
            ($now - $script:State.MeterFailedAtMs) -lt $script:State.MeterRetryDelayMs) {
            $script:State.PeakValue = 0
            return
        }
        Initialize-Meter
        if ($null -eq $script:State.Meter) {
            $script:State.MeterFailedAtMs = $now
            $script:State.PeakValue = 0
            return
        }
        $script:State.MeterFailedAtMs = 0
    }
    try {
        $p = $script:State.Meter.GetPeak()
        $script:State.PeakValue = [float]($p * 100.0)
    } catch {
        try { $script:State.Meter.Dispose() } catch { }
        $script:State.Meter = $null
        $script:State.MeterFailedAtMs = if ($null -ne $script:Sw) { $script:Sw.ElapsedMilliseconds } else { 0 }
        $script:State.PeakValue = 0
    }
}

# =============================================================================
# 7. Helper log
# =============================================================================

function Get-AudioCulprits {
    # Strategia preferita: enumerazione delle session di cattura attive sul mic.
    # Una session ACTIVE (state=1) e' un processo che HA aperto la pipeline audio
    # sul nostro device di registrazione: il colpevole concreto, non un sospetto.
    # Fallback: whitelist di app audio note in esecuzione, se l'enumerazione
    # restituisce zero (es. meter non disponibile).
    try {
        if ($null -ne $script:State.Meter) {
            try {
                $sessions = $script:State.Meter.GetCaptureSessions()
                # Escludi noi stessi: la keep-alive WASAPI ci registra come
                # session attiva sul mic, ma non siamo il colpevole reale.
                $active = @($sessions | Where-Object {
                    $_.State -eq 1 -and -not $_.IsSystemSounds -and $_.ProcessId -ne $PID
                })
                if ($active.Count -gt 0) {
                    return @(
                        $active | ForEach-Object { '{0} (PID {1})' -f $_.ProcessName, $_.ProcessId } |
                        Select-Object -First 5
                    )
                }
            } catch { }
        }
        # Fallback whitelist
        $running = Get-Process -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty ProcessName -Unique |
            ForEach-Object { $_.ToLower() }
        $found = $running | Where-Object { $AudioApps -contains $_ } | Select-Object -First 5
        if (-not $found) { return @() }
        return @($found | ForEach-Object { "$_ (whitelist)" })
    } catch { return @() }
}

function Add-LogEntry {
    param(
        [ValidateSet('AVVIO','CORREZIONE','ERRORE','STOP','INFO')]
        [string]$Type,
        [string]$Message
    )
    $now = Get-Date
    $entry = [pscustomobject]@{ Time = $now; Type = $Type; Message = $Message }
    $script:State.LogEntries.Enqueue($entry)
    # Cap dinamico: almeno 50, ma se la finestra mostra piu' righe ne teniamo
    # in coda quanto basta per popolare interamente la log box (con margine).
    $cap = [math]::Max(50, $script:State.LogVisibleCount * 2)
    while ($script:State.LogEntries.Count -gt $cap) { [void]$script:State.LogEntries.Dequeue() }
    $marker = switch ($Type) {
        'AVVIO'      { '[+]' }
        'CORREZIONE' { '[!]' }
        'ERRORE'     { '[X]' }
        'STOP'       { '[.]' }
        default      { '[i]' }
    }
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1} {2,-10} {3}' -f $now, $marker, $Type, $Message
    try { Add-Content -Path $script:State.LogPath -Value $line -Encoding UTF8 -ErrorAction Stop } catch { }
    Set-RegionDirty 'LogBox'
}

# =============================================================================
# 8. Audio check (stessa logica dell'originale + log + colpevole)
# =============================================================================

function Invoke-AudioCheck {
    try {
        $vol = Get-CurrentVolumeFloat
        if (-not $script:State.MicrophoneName) {
            $mic = Get-AudioDevice -Recording -ErrorAction Stop
            if ($null -eq $mic) { throw 'Nessun microfono predefinito trovato.' }
            $script:State.MicrophoneName = $mic.Name
            Set-RegionDirty 'Header'
        }
        $script:State.LastVolume    = $script:State.CurrentVolume
        $script:State.CurrentVolume = $vol
        $script:State.History.Enqueue($vol)
        while ($script:State.History.Count -gt $script:State.SparklineLength) {
            [void]$script:State.History.Dequeue()
        }
        if ($vol -ne $script:State.TargetVolume) {
            $previousVol = $vol
            $foreground  = [MicFixer.Foreground]::Get()
            $culprits    = Get-AudioCulprits
            $culpritStr  = if ($culprits.Count -gt 0) { ($culprits -join ', ') } else { 'nessuna session attiva' }
            Set-AudioDevice -RecordingVolume $script:State.TargetVolume -ErrorAction Stop | Out-Null
            $script:State.CorrectionCount++
            $script:State.LastCorrectionTime = Get-Date
            $script:State.PulseRemaining     = $script:State.PulseFrames
            $script:State.StableCycles       = 0
            $msg = ('{0:N0}% {1} {2:N0}% | foreground: {3} | session sul mic: {4}' -f $previousVol, $Arrow, $script:State.TargetVolume, $foreground, $culpritStr)
            Add-LogEntry -Type 'CORREZIONE' -Message $msg
        } else {
            $script:State.StableCycles++
        }
        $script:State.CycleCount++
        $script:State.CurrentInterval = if ($script:State.StableCycles -ge $script:State.MaxStableCycles) {
            [int][math]::Round($script:State.BaseIntervalSec * $script:State.DynMultiplier)
        } else { $script:State.BaseIntervalSec }
        $script:State.LastError = $null
        Set-RegionDirty @('Bar','Sparkline','Stats')
    } catch {
        $script:State.LastError = $_.Exception.Message
        Add-LogEntry -Type 'ERRORE' -Message $script:State.LastError
        $script:State.MicrophoneName = $null
        $script:State.CurrentInterval = 10
        Set-RegionDirty 'Stats'
    }
}

# =============================================================================
# 9. Renderer composti
# =============================================================================

function Invoke-FullRedraw {
    if ($script:State.UseAnsi) { [Console]::Write("$Esc[2J$Esc[H") } else { Clear-Host }
    $iw     = $script:InnerWidth
    $top    = $Bx.TL + ($Bx.H * $iw) + $Bx.TR
    $sep    = $Bx.LT + ($Bx.H * $iw) + $Bx.RT
    $bottom = $Bx.BL + ($Bx.H * $iw) + $Bx.BR
    $empty  = $Bx.V  + (' '   * $iw) + $Bx.V
    $r      = $script:State.Rows
    Write-At $r.TopBorder    0 $top
    Write-At $r.SepHeader    0 $sep
    Write-At $r.SepBars      0 $sep
    Write-At $r.SepStats     0 $sep
    Write-At $r.SepLog       0 $sep
    Write-At $r.BottomBorder 0 $bottom
    foreach ($row in $r.EmptyTop, $r.EmptyMid1, $r.EmptyMid2) { Write-At $row 0 $empty }
    Set-RegionDirty @('Header','Bar','PeakBar','Sparkline','Stats','LogBox','Footer')
}

function Render-Header {
    $up      = Format-Uptime $script:State.StartTime
    $sp      = Get-SpinnerFrame
    $micName = if ($script:State.MicrophoneName) { $script:State.MicrophoneName } else { '<rilevamento...>' }
    if ($micName.Length -gt 25) { $micName = $micName.Substring(0, 24) + $Ellipsis }
    $modeTag = if ($NoPeak) { ' [STABLE]' } else { '' }
    $content = ' MantieniVolume UI v3.0{0}    Up {1}   {2}  Mic: {3}' -f $modeTag, $up, $sp, $micName
    Write-At $script:State.Rows.Header 0 ($Bx.V + (Pad-Line $content $script:InnerWidth) + $Bx.V)
}

function Render-VolumeBar {
    $bar = New-VolumeBar -value $script:State.CurrentVolume -width $script:BarWidth -pulsing ($script:State.PulseRemaining -gt 0)
    $pct = '{0,3:N0}%' -f $script:State.CurrentVolume
    $content = '  Volume :  [{0}]  {1}' -f $bar, $pct
    Write-At $script:State.Rows.VolumeBar 0 ($Bx.V + (Pad-Line $content $script:InnerWidth) + $Bx.V)
}

function Render-PeakBar {
    if ($script:State.PeakValue -lt 0) {
        # Sentinel -1 = peak meter disattivato (-NoPeak): bar grigia + label "off"
        $bar = if ($script:State.UseAnsi) {
            "$Esc[90m" + ($BlockDim * $script:BarWidth) + "$Esc[0m"
        } else { ($BlockDim * $script:BarWidth) }
        $label = ' off'
    } else {
        $bar   = New-PeakBar -value $script:State.PeakValue -width $script:BarWidth
        $label = '{0,3:N0}%' -f $script:State.PeakValue
    }
    $content = '  Peak   :  [{0}]  {1}' -f $bar, $label
    Write-At $script:State.Rows.PeakBar 0 ($Bx.V + (Pad-Line $content $script:InnerWidth) + $Bx.V)
}

function Render-Sparkline {
    $samples = @($script:State.History.ToArray())
    $spark   = New-Sparkline -samples $samples -width $script:SparkWidth
    $cnt     = $samples.Count
    $label   = '   {0,3} samp' -f $cnt
    $content = '  Trend  :  {0}{1}' -f $spark, $label
    Write-At $script:State.Rows.Sparkline 0 ($Bx.V + (Pad-Line $content $script:InnerWidth) + $Bx.V)
}

function Render-Stats {
    $lastEvt = if ($script:State.LastCorrectionTime) {
        $script:State.LastCorrectionTime.ToString('HH:mm:ss')
    } else { '--:--:--' }
    $remainingMs = if ($script:State.NextAudioCheckMs -gt 0) {
        [math]::Max(0, $script:State.NextAudioCheckMs - $script:Sw.ElapsedMilliseconds)
    } else { 0 }
    $next  = '{0,4:N1}s' -f ($remainingMs / 1000.0)
    $sp    = Get-SpinnerFrame
    $line1 = '  Cicli stabili : {0,-9} Correzioni  : {1}' -f $script:State.StableCycles, $script:State.CorrectionCount
    $line2 = '  Ultimo evento : {0,-9} Prossimo    : in {1}   {2}' -f $lastEvt, $next, $sp
    $line3 = '  Intervallo    : {0,-9} Target      : {1:N0}%' -f ("$($script:State.CurrentInterval)s"), $script:State.TargetVolume
    $iw = $script:InnerWidth
    Write-At $script:State.Rows.Stats1 0 ($Bx.V + (Pad-Line $line1 $iw) + $Bx.V)
    Write-At $script:State.Rows.Stats2 0 ($Bx.V + (Pad-Line $line2 $iw) + $Bx.V)
    Write-At $script:State.Rows.Stats3 0 ($Bx.V + (Pad-Line $line3 $iw) + $Bx.V)
}

function Render-LogBox {
    $iw        = $script:InnerWidth
    $logHeader = '  Log eventi  ' + $Arrow + '  ' + $script:State.LogPath
    Write-At $script:State.Rows.LogHeader 0 ($Bx.V + (Pad-Line $logHeader $iw) + $Bx.V)

    $entries = @($script:State.LogEntries.ToArray())
    $count   = $entries.Count
    $shown   = @()
    if ($count -gt 0) {
        $start = [math]::Max(0, $count - $script:State.LogVisibleCount)
        $shown = @($entries[$start..($count - 1)])
    }
    $startRow = $script:State.Rows.LogStart
    for ($i = 0; $i -lt $script:State.LogVisibleCount; $i++) {
        $rowAbs = $startRow + $i
        if ($i -lt $shown.Count) {
            $e = $shown[$i]
            $marker = switch ($e.Type) {
                'AVVIO'      { "$Esc[96m[+]$Esc[0m" }
                'CORREZIONE' { "$Esc[93m[!]$Esc[0m" }
                'ERRORE'     { "$Esc[91m[X]$Esc[0m" }
                'STOP'       { "$Esc[96m[.]$Esc[0m" }
                default      { "$Esc[37m[i]$Esc[0m" }
            }
            $time = $e.Time.ToString('HH:mm:ss')
            $rawLine = '   {0} {1} {2}' -f $time, $marker, $e.Message
            Write-At $rowAbs 0 ($Bx.V + (Pad-Line $rawLine $iw) + $Bx.V)
        } else {
            Write-At $rowAbs 0 ($Bx.V + (' ' * $iw) + $Bx.V)
        }
    }
}

function Render-Footer {
    $content = '  CPU {0,5:N2}%   RAM {1,6:N1} MB   PID {2,-6}            Ctrl+C per uscire' -f $script:State.Cpu, $script:State.RamMb, $PID
    Write-At $script:State.Rows.Footer 0 ($Bx.V + (Pad-Line $content $script:InnerWidth) + $Bx.V)
}

# =============================================================================
# 10. Resource sampler + Tick UI
# =============================================================================

function Update-ResourceStats {
    $p = Get-Process -Id $PID -ErrorAction SilentlyContinue
    if ($null -ne $p) {
        $script:State.RamMb = [math]::Round($p.WorkingSet64 / 1MB, 1)
        $elapsed = ((Get-Date) - $p.StartTime).TotalSeconds
        if ($elapsed -gt 0 -and $null -ne $p.CPU) {
            $script:State.Cpu = [math]::Round(($p.CPU / $elapsed) * 100, 2)
        }
    }
}

function Invoke-UiTick {
    $script:State.SpinnerIndex++
    Set-RegionDirty @('Header','Stats')

    if ($script:State.PulseRemaining -gt 0) {
        $script:State.PulseRemaining--
        Set-RegionDirty 'Bar'
    }

    Update-Peak
    Set-RegionDirty 'PeakBar'

    $now = $script:Sw.ElapsedMilliseconds
    if ($now - $script:State.LastResourceCheckMs -ge 10000) {
        Update-ResourceStats
        $script:State.LastResourceCheckMs = $now
        Set-RegionDirty 'Footer'
    }

    $w = & { try { [Console]::WindowWidth }  catch { $script:State.WindowWidth } }
    $h = & { try { [Console]::WindowHeight } catch { $script:State.WindowHeight } }
    if (($w -ne $script:State.WindowWidth -or $h -ne $script:State.WindowHeight) -and
        $w -ge $MinBoxWidth -and $h -ge $MinBoxHeight) {
        Update-Layout
        Invoke-FullRedraw
    }

    foreach ($r in @($script:State.DirtyRegions)) {
        switch ($r) {
            'Header'    { Render-Header }
            'Bar'       { Render-VolumeBar }
            'PeakBar'   { Render-PeakBar }
            'Sparkline' { Render-Sparkline }
            'Stats'     { Render-Stats }
            'LogBox'    { Render-LogBox }
            'Footer'    { Render-Footer }
        }
    }
    $script:State.DirtyRegions.Clear()
}

# =============================================================================
# 11. Suite di test integrata (eseguita con -Test)
# =============================================================================

function Invoke-TestSuite {
    $script:passCount = 0
    $script:failCount = 0

    function Test-Case {
        param([string]$Name, [scriptblock]$Action)
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        try {
            $info = & $Action
            $sw.Stop()
            $script:passCount++
            Write-Host ('  [PASS] {0,-55} {1,5}ms' -f $Name, $sw.ElapsedMilliseconds) -ForegroundColor Green
            if ($info) { Write-Host ('         {0}' -f $info) -ForegroundColor Gray }
        } catch {
            $sw.Stop()
            $script:failCount++
            Write-Host ('  [FAIL] {0,-55} {1,5}ms' -f $Name, $sw.ElapsedMilliseconds) -ForegroundColor Red
            Write-Host ('         {0}' -f $_.Exception.Message) -ForegroundColor Red
        }
    }

    Write-Host ''
    Write-Host '=== MantieniVolume - Test Suite ===' -ForegroundColor Cyan
    Write-Host ''
    Write-Host '[1] Ambiente' -ForegroundColor Cyan
    Test-Case 'Modulo AudioDeviceCmdlets installato' {
        $m = Get-Module -ListAvailable AudioDeviceCmdlets
        if (-not $m) { throw 'modulo non installato (Install-Module -Name AudioDeviceCmdlets -Scope CurrentUser)' }
        "v$($m[0].Version)"
    }
    Test-Case 'Console UTF-8 attiva' {
        if ([Console]::OutputEncoding.CodePage -ne 65001) { throw "codepage $([Console]::OutputEncoding.CodePage), atteso 65001" }
        'OK'
    }
    Test-Case 'C# MicFixer.* tipi caricati' {
        $found = [System.AppDomain]::CurrentDomain.GetAssemblies() |
            ForEach-Object { try { $_.GetType('MicFixer.Meter', $false) } catch { $null } } |
            Where-Object { $_ } | Select-Object -First 1
        if ($null -eq $found) { throw 'MicFixer.Meter non trovato' }
        'caricato in ' + $found.Assembly.GetName().Name
    }

    Write-Host ''
    Write-Host '[2] Funzionalita native (Core Audio + Win32)' -ForegroundColor Cyan
    Test-Case 'Peak meter live' {
        $m = New-Object MicFixer.Meter
        $p = $m.GetPeak()
        $m.Dispose()
        if ($p -lt 0 -or $p -gt 1) { throw "peak fuori range: $p" }
        'peak: {0:N3}' -f $p
    }
    Test-Case 'Foreground process detection' {
        $f = [MicFixer.Foreground]::Get()
        if (-not $f) { throw 'output vuoto' }
        $f
    }
    Test-Case 'Session enumeration sul mic' {
        $m = New-Object MicFixer.Meter
        $sessions = $m.GetCaptureSessions()
        $m.Dispose()
        if ($null -eq $sessions) { throw 'array null' }
        $active = @($sessions | Where-Object { $_.State -eq 1 -and -not $_.IsSystemSounds })
        $info = "totali: $($sessions.Count), attive: $($active.Count)"
        foreach ($s in $sessions | Select-Object -First 5) {
            $stateLabel = switch ($s.State) { 0 {'Inactive'} 1 {'ACTIVE  '} 2 {'Expired '} default {'?       '} }
            $info += "`n         - $stateLabel  PID $($s.ProcessId.ToString().PadRight(6)) $($s.ProcessName)"
        }
        $info
    }
    Test-Case 'Coexistence: Get-AudioDevice -> Meter -> Get-AudioDevice' {
        # Replica il flusso reale del boot: prima warm-up del modulo, poi Meter.
        # Verifica che dopo aver usato la Meter, AudioDeviceCmdlets continui a funzionare.
        $vol1 = Get-AudioDevice -RecordingVolume -ErrorAction Stop
        $m = New-Object MicFixer.Meter
        [void]$m.GetPeak()
        $m.Dispose()
        $vol2 = Get-AudioDevice -RecordingVolume -ErrorAction Stop
        if (-not $vol2) { throw 'Get-AudioDevice fallito dopo l''uso della Meter' }
        "vol pre/post Meter: $vol1 / $vol2"
    }

    Write-Host ''
    Write-Host '[3] Strutture circolari (no leak)' -ForegroundColor Cyan
    Test-Case 'Queue<float> history (1000 push, max 55)' {
        $q = New-Object 'System.Collections.Generic.Queue[float]'
        for ($i = 0; $i -lt 1000; $i++) {
            $q.Enqueue([float]($i % 100))
            while ($q.Count -gt 55) { [void]$q.Dequeue() }
        }
        if ($q.Count -ne 55) { throw "size finale $($q.Count), atteso 55" }
        "size finale: $($q.Count)"
    }
    Test-Case 'Queue<object> log (1000 push, max 50)' {
        $q = New-Object 'System.Collections.Generic.Queue[object]'
        for ($i = 0; $i -lt 1000; $i++) {
            $q.Enqueue([pscustomobject]@{ I = $i })
            while ($q.Count -gt 50) { [void]$q.Dequeue() }
        }
        if ($q.Count -ne 50) { throw "size finale $($q.Count), atteso 50" }
        "size finale: $($q.Count)"
    }
    Test-Case 'HashSet[string] dirty regions (clear)' {
        $h = New-Object 'System.Collections.Generic.HashSet[string]'
        for ($i = 0; $i -lt 1000; $i++) {
            [void]$h.Add('Bar'); [void]$h.Add('Stats'); $h.Clear()
        }
        if ($h.Count -ne 0) { throw "size finale $($h.Count)" }
        'no leak'
    }

    Write-Host ''
    Write-Host '[4] Profilo memoria + CPU (1000 tick simulati)' -ForegroundColor Cyan
    Test-Case 'Memory delta + ms/tick' {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
        $before = [GC]::GetTotalMemory($true)
        $hist = New-Object 'System.Collections.Generic.Queue[float]'
        $logQ = New-Object 'System.Collections.Generic.Queue[object]'
        $dirty = New-Object 'System.Collections.Generic.HashSet[string]'
        $sb = New-Object System.Text.StringBuilder
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        for ($i = 0; $i -lt 1000; $i++) {
            $hist.Enqueue([float]($i % 100))
            while ($hist.Count -gt 55) { [void]$hist.Dequeue() }
            [void]$sb.Clear()
            for ($k = 0; $k -lt $hist.Count; $k++) { [void]$sb.Append([char]0x2588) }
            [void]$dirty.Add('Spinner'); [void]$dirty.Add('Stats'); $dirty.Clear()
            if ($i % 25 -eq 0) {
                $logQ.Enqueue([pscustomobject]@{ Time = Get-Date; Message = "evento $i" })
                while ($logQ.Count -gt 50) { [void]$logQ.Dequeue() }
            }
        }
        $sw.Stop()
        [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
        $after = [GC]::GetTotalMemory($true)
        $deltaMB = ($after - $before) / 1MB
        $msPerTick = $sw.ElapsedMilliseconds / 1000.0
        if ($deltaMB -gt 5) { throw ('delta {0:N2} MB > 5 MB' -f $deltaMB) }
        if ($msPerTick -gt 1.0) { throw ('ms/tick {0:N3} > 1' -f $msPerTick) }
        'delta: {0:N2} MB | ms/tick: {1:N3}' -f $deltaMB, $msPerTick
    }

    Write-Host ''
    Write-Host '[5] Funzioni di rendering' -ForegroundColor Cyan
    Test-Case 'Strip-Ansi rimuove sequenze SGR' {
        $s = Strip-Ansi ("$Esc[91mciao$Esc[0m mondo$Esc[2K")
        if ($s -ne 'ciao mondo') { throw "atteso 'ciao mondo', avuto '$s'" }
        "input 23 -> output $($s.Length)"
    }
    Test-Case 'Pad-Line padding e troncatura' {
        $padded = Pad-Line 'abc' 10
        if ((Strip-Ansi $padded).Length -ne 10) { throw "size $($padded.Length), atteso 10" }
        $truncated = Pad-Line ('x' * 100) 10
        if ((Strip-Ansi $truncated).Length -gt 10) { throw "non troncato: size $((Strip-Ansi $truncated).Length)" }
        'padding+troncatura OK'
    }
    Test-Case 'New-VolumeBar bound check (-50, 200)' {
        $b1 = New-VolumeBar -value -50 -width 20 -pulsing $false
        $b2 = New-VolumeBar -value 200 -width 20 -pulsing $false
        $s1 = Strip-Ansi $b1; $s2 = Strip-Ansi $b2
        if ($s1.Length -ne 20 -or $s2.Length -ne 20) { throw "lunghezze $($s1.Length)/$($s2.Length), atteso 20/20" }
        'clamp OK'
    }
    Test-Case 'Update-Layout coerente (bar/spark/rows)' {
        Update-Layout
        if ($script:BoxWidth   -lt $MinBoxWidth)  { throw "BoxWidth $($script:BoxWidth) < $MinBoxWidth" }
        if ($script:BarWidth   -lt 30)            { throw "BarWidth troppo piccola: $($script:BarWidth)" }
        if ($script:SparkWidth -lt 30)            { throw "SparkWidth troppo piccola: $($script:SparkWidth)" }
        if ($script:State.LogVisibleCount -lt 5)  { throw "LogVisibleCount < 5" }
        $r = $script:State.Rows
        if ($r.BottomBorder -ne $r.Footer + 1)            { throw "Footer/BottomBorder non coerenti" }
        if ($r.SepLog -ne $r.LogStart + $script:State.LogVisibleCount) { throw "SepLog non coerente" }
        if ($r.LogStart -ne 15)                            { throw "LogStart fissa a 15 attesa, e' $($r.LogStart)" }
        'box={0} bar={1} spark={2} log={3} rows[0..{4}]' -f `
            $script:BoxWidth, $script:BarWidth, $script:SparkWidth, $script:State.LogVisibleCount, $r.BottomBorder
    }

    Write-Host ''
    Write-Host '=== Riepilogo ===' -ForegroundColor Cyan
    $total = $script:passCount + $script:failCount
    $color = if ($script:failCount -eq 0) { 'Green' } else { 'Red' }
    Write-Host ('Test: {0} totali | {1} pass | {2} fail' -f $total, $script:passCount, $script:failCount) -ForegroundColor $color
    return ($script:failCount -eq 0)
}

if ($Test) {
    $ok = Invoke-TestSuite
    if (-not $ok) { exit 1 }
    exit 0
}

# =============================================================================
# 12. Boot + main loop
# =============================================================================

if ([Console]::WindowWidth -lt $MinBoxWidth) {
    Write-Host ('Finestra troppo stretta: servono almeno {0} colonne (attuale: {1}).' -f $MinBoxWidth, [Console]::WindowWidth) -ForegroundColor Yellow
    Write-Host 'Allarga la finestra e riavvia.' -ForegroundColor Yellow
    return
}
if ([Console]::WindowHeight -lt $MinBoxHeight) {
    Write-Host ('Finestra troppo bassa: servono almeno {0} righe (attuale: {1}).' -f $MinBoxHeight, [Console]::WindowHeight) -ForegroundColor Yellow
    Write-Host 'Allarga la finestra e riavvia.' -ForegroundColor Yellow
    return
}

[Console]::Title = 'MantieniVolume UI'
Hide-Cursor

# Calcola il layout in base alle dimensioni iniziali del terminale.
# Verra' ricalcolato automaticamente ad ogni resize (vedi Invoke-UiTick).
Update-Layout

# IMPORTANTE: warm-up di AudioDeviceCmdlets PRIMA di Initialize-Meter.
# La nostra Meter usa Type.GetTypeFromCLSID + Activator.CreateInstance,
# che istanzia un System.__ComObject generico per il CLSID di
# MMDeviceEnumerator. Se chiamato per primo, il CLR cacha il mapping
# "CLSID -> System.__ComObject" e poi AudioDeviceCmdlets riceve a sua
# volta un System.__ComObject invece del suo CoreAudioApi._MMDeviceEnumerator
# tipato, fallendo nei propri cast interni. Forzare prima Get-AudioDevice
# fa sì che il modulo registri il proprio RCW tipato per quel CLSID.
try {
    $mic = Get-AudioDevice -Recording -ErrorAction Stop
    if ($null -ne $mic) { $script:State.MicrophoneName = $mic.Name }
} catch { }

Initialize-Meter

$startMicLabel = if ($script:State.MicrophoneName) { $script:State.MicrophoneName } else { '<sconosciuto>' }
Add-LogEntry -Type 'AVVIO' -Message ('Microfono: {0} | Target: {1:N0}% | Intervallo base: {2}s' -f $startMicLabel, $script:State.TargetVolume, $script:State.BaseIntervalSec)

Invoke-FullRedraw

$script:Sw = [System.Diagnostics.Stopwatch]::StartNew()
$nextTickMs = 0

try {
    while ($true) {
        $now = $script:Sw.ElapsedMilliseconds
        if ($now -ge $script:State.NextAudioCheckMs) {
            Invoke-AudioCheck
            $script:State.NextAudioCheckMs = $script:Sw.ElapsedMilliseconds + ($script:State.CurrentInterval * 1000)
        }
        if ($now -ge $nextTickMs) {
            Invoke-UiTick
            $nextTickMs = $script:Sw.ElapsedMilliseconds + $script:State.UiTickMs
        }
        $sleep = [math]::Min($nextTickMs, $script:State.NextAudioCheckMs) - $script:Sw.ElapsedMilliseconds
        if ($sleep -gt 5) { Start-Sleep -Milliseconds ([int]$sleep) }
    }
}
finally {
    Add-LogEntry -Type 'STOP' -Message ('Cicli totali: {0} | Correzioni: {1} | Uptime: {2}' -f $script:State.CycleCount, $script:State.CorrectionCount, (Format-Uptime $script:State.StartTime))
    if ($null -ne $script:State.Meter) { try { $script:State.Meter.Dispose() } catch { } }
    Show-Cursor
    if ($script:State.UseAnsi) {
        [Console]::Write(('{0}[{1};1H{0}[0m' -f $Esc, $script:State.WindowHeight))
    } else {
        $row = [math]::Min($script:State.WindowHeight - 1, 23)
        try { [Console]::SetCursorPosition(0, $row) } catch { }
    }
    Write-Host ''
    Write-Host ('Script terminato. Cicli: {0} | Correzioni: {1} | Log: {2}' -f $script:State.CycleCount, $script:State.CorrectionCount, $script:State.LogPath) -ForegroundColor Yellow
}
