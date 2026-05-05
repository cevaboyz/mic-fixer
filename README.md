# MantieniVolume — Mic Auto-Fix

Script PowerShell con TUI animata che mantiene il volume del microfono di Windows fissato a un livello scelto, contrastando le app (Discord, Teams, Zoom, Skype, Chrome…) che lo abbassano automaticamente. Identifica il processo colpevole tramite enumerazione delle session audio attive sul device.

![status: works on my machine](https://img.shields.io/badge/status-works%20on%20my%20machine-brightgreen)

## Cosa fa

- Controlla periodicamente il volume del microfono predefinito.
- Se cala sotto il target (default `100%`), lo riporta su.
- Per ogni correzione scrive nel log: timestamp, volume prima/dopo, finestra in foreground, processi con sessione di cattura attiva sul mic (il vero "colpevole").
- TUI live con barra volume, **peak meter** in tempo reale, sparkline del trend, contatori, ultimi 5+ eventi a colori, footer con uso CPU/RAM.
- Layout adattivo: massimizza la finestra e tutto scala (bar, sparkline, log box).

## Requisiti

- Windows 10 1809+ o Windows 11
- PowerShell 5.1 (preinstallato)
- Connessione internet **al primo avvio** (per scaricare il modulo `AudioDeviceCmdlets` da PowerShell Gallery, scope utente, niente admin)

Nessun privilegio amministrativo richiesto. Il volume del microfono è una impostazione per-utente.

## Uso

1. Scarica/clona il repo.
2. Doppio click su **`AvviaScript.bat`**.
3. Al primo avvio appare "Setup iniziale": installa automaticamente il modulo PowerShell `AudioDeviceCmdlets`. Dura pochi secondi.
4. Si apre la TUI. Lasciala in background, minimizzata se vuoi. `Ctrl+C` per chiudere.

## Opzioni

Da una shell PowerShell nella cartella dello script:

```powershell
# Volume target diverso (es. 80% invece di 100%)
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -TargetVolume 80

# Intervallo di polling diverso (default 5s)
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -BaseIntervalSeconds 3

# Modalita' "max stabilita'": niente sessione WASAPI, niente peak meter
# (utile su PC molto vecchi o se preferisci zero footprint audio)
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -NoPeak

# Suite di test diagnostici (15 verifiche, ~1 secondo)
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -Test

# Log su path personalizzato
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -LogPath "C:\path\to\mic.log"
```

## Anatomia della TUI

```
+----------------------------------------------------------------------+
| MantieniVolume UI v3.0    Up 00:12:34   ⠹  Mic: Microphone (Realtek) |
+----------------------------------------------------------------------+
|                                                                      |
|  Volume :  [██████████████████████████████████████████]  100%        |
|  Peak   :  [████████████░░░░░░░░░░░░░░░░░░░░░░░░░░░░░]   28%        |
|                                                                      |
|  Trend  :  ▁▂▂▃▅▆▇█▆▅▄▃▂▁▂▃▅▇█▇▅▃▂▁▁▂▃▄▅▆▇█████████   55 samp       |
|                                                                      |
+----------------------------------------------------------------------+
|  Cicli stabili : 12        Correzioni  : 3                           |
|  Ultimo evento : 14:32:07  Prossimo    : in 3.2s   ⠼                 |
|  Intervallo    : 7.5s      Target      : 100%                        |
+----------------------------------------------------------------------+
|  Log eventi  ->  C:\path\MantieniVolume.log                          |
|   14:30:00 [+] AVVIO Microphone (Realtek) | Target 100%              |
|   14:32:07 [!] CORREZIONE 40% -> 100% | session sul mic: discord     |
|   14:33:12 [!] CORREZIONE 65% -> 100% | session sul mic: chrome      |
+----------------------------------------------------------------------+
|  CPU 0.42%   RAM 78.3 MB   PID 12345         Ctrl+C per uscire       |
+----------------------------------------------------------------------+
```

- **Volume bar**: verde ≥95, giallo 60–94, rosso <60. Pulsa quando avviene una correzione.
- **Peak bar**: livello audio reale del segnale entrante. Richiede una sessione WASAPI attiva — lo script ne apre una propria con la keep-alive (disabilitabile con `-NoPeak`).
- **Trend**: sparkline degli ultimi N campioni del volume di sistema (gradiente verde, 1 carattere = 1 sample = ~5 secondi).
- **Log eventi**: scritti su file `MantieniVolume.log` nella stessa cartella; le ultime righe sono visibili nella TUI.

## Identificazione del colpevole

Quando il volume cala, lo script registra:

1. **Foreground**: processo con la finestra attiva nel momento esatto del calo (Win32 `GetForegroundWindow` + `GetWindowThreadProcessId`).
2. **Session attive sul mic**: enumerazione delle session di cattura sul device tramite `IAudioSessionManager2 → IAudioSessionEnumerator → IAudioSessionControl2::GetProcessId`. Una session `Active` significa "questo processo sta usando il microfono in questo istante" — quasi sempre è proprio lui che ha abbassato il volume.

Esempio di riga di log:
```
2026-05-05 14:32:07 [!] CORREZIONE 40% -> 100% | foreground: Discord (PID 8231) | session sul mic: discord (PID 8231), chrome (PID 5402)
```

## Test

```powershell
powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -Test
```

Esegue 15 verifiche: ambiente, compilazione C# inline, peak meter live, foreground detection, session enumeration, coexistence con `AudioDeviceCmdlets`, code circolari (no leak), profilo CPU/memoria su 1000 tick simulati, funzioni di rendering, layout adattivo. Stampa un riepilogo `pass/fail`.

## Risorse

A regime (TUI 10 fps, audio check 5s, peak 10 Hz):
- **CPU**: ~1–3% media (più alto durante il pulse della correzione)
- **RAM**: ~80–130 MB (dominata dal runtime PowerShell)
- **Memoria delta su 1000 tick simulati**: 0.21 MB
- **Tempo medio per tick UI**: 0.025–0.045 ms

Con `-NoPeak`: meno chiamate COM, footprint audio nullo da parte nostra.

## Risoluzione problemi

**"Finestra troppo stretta/bassa"**  
Allarga il terminale. Servono almeno 78 colonne × 23 righe.

**Caratteri `?` o quadrati al posto di `█ ▁ ⠹`**  
Il font della console non supporta Block Elements / Braille. Usa Windows Terminal con Cascadia Mono (default su Win11) o Consolas.

**"Unable to cast object of type ..."**  
Bug di interazione con AudioDeviceCmdlets. Già gestito con il warm-up di `Get-AudioDevice` prima di `Initialize-Meter`. Se ricapita: apri una issue.

**Peak meter sempre a 0%**  
Significa che la keep-alive WASAPI non è partita. Senza di essa, il peak è 0 finché nessun'altra app sta catturando dal mic. Verifica con `-Test` che il test "Peak meter live" mostri un valore > 0.

**`Install-Module` fallisce al primo avvio**  
Probabilmente firewall/proxy. Installa manualmente da una shell PowerShell elevata o no:
```powershell
Install-Module -Name AudioDeviceCmdlets -Scope CurrentUser
```

## Avvio automatico al login (opzionale)

Premi `Win+R`, scrivi `shell:startup`, dai OK. Trascina dentro un collegamento al file `AvviaScript.bat`. Da ora in avanti il mic-fixer parte all'accesso utente.

## File del progetto

| File | Cosa contiene |
|---|---|
| `MantieniVolume.ps1` | Script principale: TUI + logica + bootstrap modulo + suite di test |
| `AvviaScript.bat` | Launcher cliccabile (UTF-8 + ExecutionPolicy Bypass + NoProfile) |
| `MantieniVolume.log` | Log generato a runtime (escluso dal repo via `.gitignore`) |

## Licenza

MIT — fai quello che vuoi. Il modulo `AudioDeviceCmdlets` (di [@frgnca](https://github.com/frgnca/AudioDeviceCmdlets)) è anch'esso MIT.
