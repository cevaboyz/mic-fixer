# MicFixer 6

Un piccolo tool per Windows che mantiene il livello del microfono al valore scelto, normalmente **100%**. Interfaccia nativa, funzionamento offline, mute preservato e consumi controllati.

## Screenshot

Cattura reale dell'app in modalità demo: dispositivi, processi ed eventi mostrati sono simulati.

**Vista completa**

![MicFixer 6: vista completa con livello, grafico ed eventi simulati](docs/screenshots/micfixer-completa.png)

## Avvio rapido

1. [Scarica il progetto](https://github.com/cevaboyz/mic-fixer/archive/refs/heads/main.zip) ed estrai lo ZIP.
2. Apri **mic_fixer_v6/MicFixer.exe**, oppure fai doppio clic su **AvviaScript.bat** nella cartella principale.
3. Scegli microfono e target, quindi premi **Applica**. Il primo avvio protegge i microfoni predefiniti Windows al 100%.

[Scarica direttamente MicFixer.exe](https://github.com/cevaboyz/mic-fixer/raw/refs/heads/main/mic_fixer_v6/MicFixer.exe) · [Guida completa](mic_fixer_v6/README.md) · [Verifiche](mic_fixer_v6/VERIFICA.md)

Non richiede Internet, installazione, privilegi amministrativi o SDK. Usa Windows PowerShell 5.1 per la compilazione e .NET Framework per l'eseguibile. La X arresta il programma; **Background** lo mantiene nell'area di notifica.

## Funzioni

- Notifiche Core Audio, watchdog e riconnessione automatica.
- Vista completa o compatta, grafico del livello ed effetti ASCII disattivabili.
- Preferenze salvate per microfono, target, effetti e vista.
- Pausa semplice o temporizzata, con ripresa automatica anche in background.
- Eventi filtrabili ed esportabili in CSV.
- Indizi sui processi che usavano il microfono vicino a un calo.
- Aggiornamenti grafici limitati, code e storico a dimensione fissa, log con rotazione e risparmio adattivo.

**Gli indizi sui processi non identificano con certezza il responsabile del calo.** Windows non fornisce il PID dell'autore di una modifica al livello dell'endpoint. MicFixer non registra audio e non chiude o modifica altri processi.

## Sorgenti e test

La versione corrente si trova in **mic_fixer_v6/**. Gli script PowerShell nella cartella principale appartengono alla vecchia versione e restano per consultazione; il launcher principale apre la v6.

Da Windows PowerShell, nella cartella mic_fixer_v6, esegui Build.ps1 per compilare, tests/Run-Tests.ps1 per i test di logica e tests/Test-Desktop.ps1 per le regressioni della finestra. La guida completa riporta i comandi esatti.

45 test di logica e quattro controlli desktop superati. Il test separato tests/Test-Windows.ps1 richiede un microfono reale, opera in sola lettura e va eseguito con MicFixer chiuso. Dettagli e limiti in [VERIFICA.md](mic_fixer_v6/VERIFICA.md).

## Privacy e licenze

L'app non effettua richieste di rete. Log ed esportazioni possono contenere nomi dei dispositivi, processi, PID e orari: restano sul computer e sono esclusi dal versionamento, insieme alle preferenze personali. Le esportazioni non vengono inviate automaticamente.

Codice con licenza [MIT](LICENSE). I font incorporati sono distribuiti con licenza SIL OFL: [attribuzioni e licenze](mic_fixer_v6/THIRD_PARTY.md). Tema ispirato a [andreacastagna.info](https://www.andreacastagna.info/).
