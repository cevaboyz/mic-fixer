# MicFixer 6

Apri **MicFixer.exe** con un doppio clic. Non richiede installazione, Internet, privilegi amministrativi o un SDK. Usa .NET Framework e Core Audio di Windows. `AvviaScript.bat` apre la stessa interfaccia e, se manca l'eseguibile, lo compila dai sorgenti inclusi.

Al primo avvio protegge i microfoni predefiniti di Windows al 100%. Se i ruoli Windows puntano allo stesso microfono, viene controllato una sola volta. Il mute rimane invariato. La X arresta il programma; **Background** lo mantiene nell'area di notifica. Aprire nuovamente l'eseguibile riporta la finestra in primo piano. Chiudi la versione precedente prima di avviare questa: condividono il blocco di istanza singola.

## Novità

- **Preferenze salvate:** microfono e target applicati, effetti, vista compatta e dimensione della finestra normale. Si conservano in `%LOCALAPPDATA%\MicFixer\preferences-v6.ini`. Le modifiche a microfono/target diventano attive e persistenti solo con **Applica**. Un microfono salvato ma scollegato viene atteso, senza passare arbitrariamente a un altro.
- **Pausa temporizzata:** il menu accanto a Pausa offre 1, 5, 15 e 30 minuti, con conto alla rovescia e ripresa automatica anche in background. Il timer usa il tempo monotono. La pausa semplice dura fino a Riprendi o alla chiusura. Le pause non si conservano al riavvio.
- **Vista compatta:** mostra livello, stato, dispositivo e comandi. **Espandi** ripristina il pannello eventi. Una finestra normale poco alta usa automaticamente una scheda più bassa. A schermo intero il contenuto resta centrato con larghezza limitata.
- **Filtri eventi:** Tutti, Volume (cali/correzioni/indizi), Avvisi (errori e risorse). Conserva gli ultimi 120 eventi della sessione, anche in background e nella vista compatta.
- **Esporta CSV:** salva soltanto gli eventi del filtro corrente in un file scelto dall'utente, con data, tipo e dettaglio. UTF-8, separatore punto e virgola; i campi che potrebbero diventare formule vengono neutralizzati. I dati possono includere nomi dei processi e PID.
- **Scorciatoie:** Ctrl+P pausa/riprendi, Ctrl+M compatta/completa, Ctrl+E esporta.

## Consumi e affidabilità

La protezione usa notifiche Core Audio e un watchdog di 5 secondi, con riconnessione progressiva. Le scritture sono distanziate di almeno 250 ms per dispositivo; non scrive se il volume è già corretto. Non registra né analizza l'audio.

L'interfaccia controlla gli aggiornamenti al massimo due volte al secondo; il pannello grafico viene ridisegnato solo quando cambiano i dati. La lista eventi viene aggiornata una sola volta per ciclo, e resta sospesa quando la finestra è nascosta o compatta. Il grafico conserva 60 campioni, normalmente uno ogni 5 secondi; gli eventi di calo possono aggiungere campioni intermedi. L'illustrazione ASCII è memorizzata in una bitmap e non ha animazioni continue.

CPU oltre il 5% di **un singolo core** per tre campioni consecutivi, oppure memoria privata oltre 128 MiB, attivano il risparmio: interfaccia più lenta, correzioni distanziate di un secondo e ricerca dei processi sospesa. Il recupero richiede sei campioni sani. Sono soglie adattive, non limiti rigidi del sistema operativo. In background il timer UI scende a 0,5 Hz; la protezione audio continua sul proprio thread. Il conto alla rovescia in background può essere recepito al successivo tick, circa due secondi dopo la scadenza.

I log sono in `%LOCALAPPDATA%\MicFixer\MantieniVolume.log`, con rotazione a 1 MiB e tre copie precedenti (circa 4 MiB complessivi). Le code di lavoro hanno dimensioni limitate; in caso di saturazione il log segnala gli eventi persi. Le preferenze si salvano con sostituzione atomica; un file invalido viene ignorato con un avviso. Un errore del log o del salvataggio non interrompe la protezione.

## Indizi sui processi

Al calo viene effettuata una ricerca delle sessioni attive sul microfono e del processo in primo piano: massimo una ricerca ogni 5 secondi, 64 sessioni esaminate e 8 processi elencati. La ricerca avviene su un thread separato, con budget temporale morbido di 200 ms nel ciclo di enumerazione. Una chiamata COM bloccata dal driver non può essere interrotta dal budget.

**Questi dati non dimostrano chi ha modificato il volume.** Core Audio non comunica il PID dell'autore della modifica del livello dell'endpoint. Un'app che usa il microfono, o che si trova in primo piano, può essere estranea al calo. Nessun processo viene chiuso, bloccato o modificato. Doppio clic su una riga per il dettaglio completo.

## Sorgenti e verifica

Compilazione offline con Windows PowerShell 5.1:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-Tests.ps1
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\tests\Test-Desktop.ps1
powershell.exe -NoProfile -MTA -ExecutionPolicy Bypass -File .\tests\Test-Windows.ps1
```

Il test Windows è in sola lettura e richiede un microfono attivo e MicFixer chiuso. Le API delle sessioni audio possono non essere disponibili da una sandbox. I test di logica usano hardware simulato. `--demo` apre dati simulati, `--observe` osserva senza correzioni; entrambe le modalità non leggono né salvano le preferenze personali. `--quit-after=10` chiude dopo dieci secondi, `--log=percorso` cambia la destinazione del log. Il launcher PowerShell rimane disponibile per gli usi a console; le funzioni di interfaccia e le preferenze descritte qui riguardano l'eseguibile.

Tema ispirato a [andreacastagna.info](https://www.andreacastagna.info/). I font sono incorporati nell'eseguibile e privati del processo, senza installazione in Windows. Vedi [THIRD_PARTY.md](THIRD_PARTY.md) per font e licenze.
