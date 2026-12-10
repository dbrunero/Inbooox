# Inbooox per Windows

Versione Windows di Inbooox: app nativa .NET 10 / WPF con il tema Fluent di Windows 11 (chiaro o scuro come il sistema).
Ha le stesse funzioni della versione Mac: posta IMAP/SMTP, Gmail via API e account demo, cestino, spazi, regole,
firme anche in HTML con immagini (per esempio il logo), messaggi in HTML a scelta,
ricevute e priorità, calendario, contatti, archivio con backup, ripristino e archiviazione della posta vecchia.

## Installare

Dopo aver [compilato l'installer](#compilare), esegui `dist/Inbooox-Setup-<versione>.exe`. Si installa per tutti gli utenti in `C:\Program Files\Dieghino\Inbooox`
(Windows chiede il permesso di amministratore), con collegamenti nel menu Start e sul desktop. Se trova una versione
precedente installata per il solo utente (`%LOCALAPPDATA%\Programs\Inbooox`), la toglie: posta, account e archivi restano.
Si disinstalla da Impostazioni › App, come le altre app.

I file `.eml` si aprono con Inbooox da "Apri con" (o scegliendolo come app predefinita), oppure dall'app con Ctrl+O.

L'installer non è firmato digitalmente: al primo avvio Windows SmartScreen mostra un avviso.
Per proseguire: **Ulteriori informazioni › Esegui comunque**.

## Dove stanno i dati

- `%APPDATA%\Inbooox`: account, database locale, impostazioni, password cifrate con DPAPI (`secrets.dat`).
- `%APPDATA%\Inbooox\Backups`: archivio predefinito, sostituibile con qualsiasi cartella o disco esterno.
- `%LOCALAPPDATA%\Inbooox\errori.log`: registro degli errori, utile se qualcosa non funziona.

Disinstallando l'app questi dati restano: si cancellano a mano solo se lo si desidera.

## Archivi condivisi con il Mac

L'archivio ha lo stesso formato della versione Mac. Una cartella di backup creata sul Mac si collega su Windows
(Archivio › … › Collega o crea un archivio) e viceversa: snapshot, ricerca e ripristino funzionano da entrambe le parti.

## Compilare

Da macOS o Linux, con .NET 10 SDK e NSIS (`brew install makensis`):

```bash
./build-windows.sh
```

Esegue i test del core, pubblica l'app per Windows x64 con .NET incluso e crea l'installer in `dist/`.
Su Windows ARM (per esempio una macchina virtuale su Mac con Apple Silicon) la versione x64 funziona tramite emulazione.

## Struttura

- `src/Inbooox.Core`: modelli, posta (MailKit), Gmail, archivio dati SQLite, backup e ripristino. Nessuna dipendenza da Windows.
- `src/Inbooox.App`: interfaccia WPF, scritta in C# così che il compilatore ne controlli ogni parte.
- `tests/Inbooox.Core.Tests`: test del core, compresa la compatibilità degli archivi con la versione Mac.
- `installer/inbooox.nsi`: script dell'installer.
