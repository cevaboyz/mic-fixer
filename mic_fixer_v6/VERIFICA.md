# Verifica di MicFixer 6

- Compilazione offline con Windows PowerShell 5.1 e compilatore .NET Framework, trattando gli avvisi come errori.
- **45 test di logica superati:** 34 sul controllo audio e 11 su preferenze, scrittura atomica, corruzione del file, pause, misura CPU, buffer, filtri e CSV.
- **Quattro controlli desktop superati:** font incorporati, rilascio finestra/menu tray/writer, Dispose ripetuto e Dispose ripetuto del writer. Questi controlli non avviano un worker audio.
- Integrazione Core Audio in sola lettura: enumerazione e selezione dei microfoni, lettura volume/mute, notifiche, API delle sessioni audio, arresto e istanza singola. Nessuna scrittura del volume o del mute.
- Verifica manuale dell'interfaccia in vista normale, massimizzata e compatta; riavvio con preferenze salvate, pausa temporizzata, ripresa automatica in background, ripristino della stessa istanza, menu dei dispositivi, filtri ed esportazione CSV.
- CSV esportato dall'interfaccia e riletto per verificare che contenesse solo gli eventi filtrati. L'esportazione e i log reali della prova non sono inclusi nel repository.
- Chiusura della finestra verificata ripetutamente senza il precedente errore di riferimento nullo.

## Consumi osservati

In un campione di circa 15 secondi, il processo GUI in background ha utilizzato circa **0,6% di un core e 57 MiB di memoria privata**. Sono misure di una singola macchina, non limiti garantiti. Avvio, interazioni e automazione dell'interfaccia possono generare picchi maggiori; è stato verificato l'intervento e il recupero del risparmio adattivo.

## Limiti

Non è stata eseguita una matrice completa di driver, versioni di Windows, fattori DPI o sessioni di molti giorni. Disconnessioni, errori dei driver e riavvio del backend sono coperti da test simulati. Durante la prova delle API delle sessioni non erano presenti sessioni attive, quindi non è stata validata un'attribuzione a un'app reale. La selezione Esci direttamente dal menu tray non è stata esercitata via automazione: usa lo stesso percorso di chiusura verificato sulla finestra.

Gli indizi sui processi restano correlazioni temporali, non prove di responsabilità.
