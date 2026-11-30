# Monoloque

<p align="center">
  <img src="docs/images/monoloque.webp" width="100%" alt="Monoloque. Deine Stimme als Text. Diktieren und übersetzen auf Windows."/>
</p>

**Monoloque ist ein schwebendes Diktat-Panel für Windows.** Starte die Aufnahme aus deiner aktuellen App, sprich und füge das fertige Diktat mit **Strg+V** ein. Du kannst Screenshots und kopierten Kontext anhängen, Füllwörter entfernen und den Text vor dem Einfügen übersetzen.

[Windows-Installer herunterladen](https://github.com/DrunkenHusky/monoloque/releases/latest) · [Automatische Builds und Prüfungen](https://github.com/DrunkenHusky/monoloque/actions/workflows/windows.yml)

## Loslegen

1. Lade den passenden Installer herunter. **x64** ist für Intel- und AMD-PCs, **ARM64** für Windows-PCs mit ARM-Prozessor. Monoloque benötigt Windows 11 ab Version 24H2. Die Installer sind unsigniert. Die zugehörigen SHA-256-Prüfsummen stehen beim Release. Bei der Installation fragt Windows nach Administratorrechten, um ausgehende Verbindungen für die Diktierprozesse zu sperren. Die App selbst läuft mit deinem Windows-Konto.
2. Öffne Monoloque und gehe für die Einrichtung zu **Einstellungen → Aufnahme → Lokale Modelle vorbereiten**. Dabei lädt ein separates Hilfsprogramm die Modelle und passenden Hardwarekomponenten herunter. Danach kannst du die Internetverbindung trennen.
3. Drücke **Strg+Alt+Leertaste**, erteile die Freigaben und sprich. Beim erneuten Drücken beginnt die Transkription. Das Ergebnis bleibt im Panel und kann auf Wunsch automatisch in die Zwischenablage.

| Standardkürzel | Aktion |
| --- | --- |
| **Strg+Alt+Leertaste** | Aufnahme starten oder stoppen |
| **Strg+Alt+F10** | Bildschirm unter dem Mauszeiger während der Aufnahme anhängen |
| **Strg+Alt+V** | Monoloque-Zwischenablageverlauf öffnen oder schließen |
| **Enter** | Im Panel starten, stoppen oder ein gespeichertes Diktat erneut versuchen |
| **Esc** | Aktuelle Aufnahme verwerfen, laufende Verarbeitung abbrechen oder Panel ausblenden |

Alle drei globalen Kürzel sind unter **Einstellungen → Panel** änderbar. Drücke im Eingabefeld die gewünschte Kombination, oder leere das Feld mit **Entf**. Zum Verschieben ziehst du die Titelleiste. **Im Vordergrund** ist standardmäßig aktiv und lässt sich abschalten. Ein Doppelklick auf die Titelleiste minimiert das Panel in den Infobereich, solange keine Aufnahme läuft. Windows-Start, Eingangsgerät, Töne, Aufnahmelimit und Farbschema lassen sich einstellen.

## Updates und Neuerungen

Wenn du Version 0.4.2 oder älter nutzt, installiere einmal die aktuelle Version über den passenden Installer. Danach sucht Monoloque beim Start und einmal täglich nach einem stabilen Update. Die automatische Suche lässt sich unter **Einstellungen → Panel** ausschalten. Über das Monoloque-Symbol im Infobereich kannst du jederzeit **Nach Updates suchen** wählen. [Windows-Installer](https://github.com/DrunkenHusky/monoloque/releases/latest)

Ein Klick auf die Update-Benachrichtigung startet die Installation direkt. Über das Menü kannst du die Installation weiterhin bestätigen. Während einer Aufnahme oder Verarbeitung wartet Monoloque auf einen neuen Aufruf. Ein separates Hilfsprogramm lädt den passenden Windows-Installer von GitHub und prüft seine SHA-256-Summe. Monoloque schliesst sich für die Installation und startet danach wieder. Beim ersten sichtbaren Start einer neuen Version zeigt Monoloque die mitgelieferten Versionshinweise. Unter **Neuerungen** im Menü kannst du sie erneut öffnen.

## Monoloque im Einsatz

<p>
  <img src="docs/images/aufnahme-motiv.webp" width="49%" alt="Der Aufnahmepegel ist sichtbar. Ein Screenshot und ein kopierter Link sind ans Diktat angehängt."/>
  <img src="docs/images/verlauf-motiv.webp" width="49%" alt="Der Zwischenablageverlauf lässt sich mit Strg+Alt+V öffnen."/>
</p>

Die Screenshots zeigen Monoloque 0.4 unter Windows mit Beispieldaten. Das Panel ist 252 Anzeigeeinheiten breit. Das Mikrofonsymbol startet die Aufnahme, das Stoppsymbol beendet sie.

| Aufnahme | Verarbeitung | Fertiges Diktat |
| --- | --- | --- |
| [![Live-Pegel und Aufnahmedauer](docs/images/aufnahme.png)](docs/images/aufnahme.png) | [![Fortschrittsanzeige bei der Spracherkennung](docs/images/verarbeitung.png)](docs/images/verarbeitung.png) | [![Fertiges Diktat mit Kopierfunktion](docs/images/diktat.png)](docs/images/diktat.png) |

[Zwischenablageverlauf ansehen](docs/images/verlauf.png)

## Diktatmodus wählen

Öffne das Menü oben links im Panel.

| Modus | So verwendest du ihn |
| --- | --- |
| **Nur diktieren** | Gesprochene Fragen bleiben Fragen. Wähle Deutsch als Eingabesprache, wenn du regelmäßig Deutsch sprichst. Bei automatischer Erkennung überspringt Monoloque die Übersetzung, sobald die erkannte Sprache der Zielsprache entspricht. |
| **E-Mail** | Diktiere Empfänger, Anlass und gewünschte Aussage. Die lokale Schreibaktion formuliert daraus einen Entwurf. Du kannst das Original im Panel kopieren. |
| **Eigene Schreibaktion** | Unter **Einstellungen → Schreiben** hinterlegst du Namen, Aufgabenbeschreibung und deinen persönlichen Schreibstil, etwa „Schweizer Rechtschreibung, kurze Sätze, Anrede mit Sie“. Wähle die Aktion vor dem Diktieren im Panel. |
| **Sofort-Diktat** | Wähle eine Excel-Zelle oder setze den Cursor in Word Desktop oder in ein unterstütztes Textfeld und starte mit **Strg+Alt+Leertaste**. Während du sprichst, erscheint eine erste Fassung, die Monoloque mit weiterem Audio korrigiert. Beim Zellwechsel gehört der nächste Abschnitt zur neuen Zelle. Der Verlauf enthält das gesamte Diktat. |

Sofort-Diktat unterstützt Word und Excel Desktop sowie Windows-Textfelder, die ihre Cursorposition über Windows UI Automation zugänglich machen. In weiteren beschreibbaren Feldern tippt die virtuelle Tastatur nach einer Sprechpause oder einem kurzen Abschnitt den erkannten Text an die bestätigte Position. Dort bleiben bereits getippte Abschnitte stehen. Gesprochene Zeilenumbrüche erscheinen im Tastaturmodus als Leerzeichen, damit kein Tastendruck zum Absenden entsteht. Eigene Änderungen beenden die Korrektur am bisherigen Ziel. Kennwortfelder und schreibgeschützte Ziele sind ausgeschlossen. Excel-Formeln, verbundene Zellen und numerische Zellwerte bleiben geschützt. Wenn das Ziel nicht mehr passt, findest du die Abschrift im Verlauf.

Mit aktivierten Sprachbefehlen beginnt **„neue Zeile“** eine neue Zeile und **„neuer Absatz“** einen Absatz. Die Fülllautentfernung lässt sich separat einschalten. Schreibstil und Aktionsprompt gelten für die ausgewählte Schreibaktion.

## Was Monoloque kann

- **Aufnehmen und transkribieren.** Der Live-Pegel zeigt eingehenden Ton. Bei längeren Aufnahmen und importierten Dateien arbeitet sich Monoloque in kurzen Abschnitten durch das Audio. Audios und Videos lassen sich ins Panel ziehen oder über den Dateiauswahldialog öffnen. Wähle Medien auf einem lokalen Laufwerk außerhalb registrierter Synchronisationsordner. Unterstützte Formate hängen von den Windows-Mediencodecs ab. Fehlgeschlagene Diktate kannst du aus dem Panel erneut versuchen, auch nach einem Neustart.
- **Diktat glätten und übersetzen.** Optional entfernt Monoloque Fülllaute wie „äh“, „ähh“ und „ähm“ direkt aus dem erkannten Text. Unmittelbare Wiederholungen wie „ich, ich“ lassen sich damit ebenfalls bereinigen. Satzzeichen stammen aus der Spracherkennung. Übersetzung erfolgt anschließend lokal in die eingestellte Zielsprache. Ein Klick auf die Zielsprache im Panel überspringt sie für das jeweilige Diktat. Nach einer Übersetzung steht im Panel auch **Originaldiktat kopieren** zur Verfügung. Bei einem Fehler bleibt dir der Text in der Originalsprache erhalten.
- **Kontext anhängen.** Die Kamera fügt den Bildschirm unter dem Mauszeiger als PNG an. Der Text enthält die Dateipfade und kann eine eigene Notiz enthalten. Nach dem Diktat kannst du die Screenshots als Dateiliste in die Zwischenablage kopieren. Optional sammelt die App während der Aufnahme Windows-Screenshots sowie kopierte Texte, Links oder Dateipfade.
- **Frühere Diktate wiederfinden.** Der Verlauf enthält die letzten zehn fertigen Diktate der laufenden Sitzung. Öffne ihn mit **Strg+Alt+V** und kopiere einen Eintrag erneut per Enter oder Doppelklick.
- **Weitere Apps anbinden.** Die lokale Schnittstelle bietet die Aktionen `start`, `stop`, `screenshot` und `send`. Ein lokaler Desktop-Flow kann das fertige Diktat als JSON abholen. Im Panel kannst du es als lokale Datei speichern.

## Lokale Modelle und Freigaben

**Whisper Medium** transkribiert Diktate, Sofort-Diktate und Audio- oder Videoimporte. Das Modell erkennt die Eingabesprache aus dem Ton. Das Panel zeigt erkannte Abschnitte während der Aufnahme und scrollt zum aktuellen Text. Schreibaktionen und Übersetzungen laufen nach der Aufnahme mit **Qwen2.5-1.5B-Instruct**. Vor Mikrofonstart und Dateiimport prüft Monoloque die für den Modus benötigten lokalen Modelle. Wähle nach dem Update bei Bedarf **Einstellungen → Aufnahme → Lokale Modelle vorbereiten**. Das Sprachmodell ist rund 539 MB groß. Ein bereits eingerichtetes Medium-Modell kann weiterverwendet werden. [Whisper](https://github.com/openai/whisper) · [Qwen](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct)

**Beschleunigung.** Auf Ryzen AI unter Windows x64 versucht Monoloque zuerst den AMD-NPU-Encoder (rund 359 MB zusätzlich). Der Decoder läuft bei diesem Pfad auf der CPU. Der nächste Sprachpfad ist auf x64 Vulkan und danach CPU. Der ARM64-Sprachpfad verwendet den nativen CPU-Decoder. Nach der Modelleinrichtung zeigt eine Testaufnahme das Gerät und die Dauer. Den vollständigen Diktatstatus und einen möglichen AMD-Hinweis siehst du, wenn du den Mauszeiger darüber hältst. Für Schreibaktionen und Übersetzung bevorzugt Monoloque kompatible Foundry-NPU- und GPU-Modelle sowie auf Ryzen AI das lokale Qwen-Modell für Vulkan. Den CPU-Ausweichweg für Textaufgaben kannst du unter **Einstellungen → Aufnahme** steuern. [AMD-Sprachmodell](https://huggingface.co/amd/whisper-medium-onnx-npu) · [Windows-Laufzeit](https://github.com/lemonade-sdk/whisper.cpp-rocm/releases/tag/v1.8.4) · [AMD-Treiber](https://ryzenai.docs.amd.com/en/latest/inst.html)

- Monoloque fragt vor der Nutzung des Mikrofons, der Bildschirmaufnahme und dem automatischen Kopieren nach. Das Lesen kopierter Inhalte ist getrennt und optional. In den Einstellungen kannst du die Freigaben ändern. Die Windows-Einstellung **Desktop-Apps den Zugriff auf das Mikrofon erlauben** muss aktiv sein. [Windows-Mikrofonberechtigungen](https://support.microsoft.com/en-us/windows/privacy/turn-on-app-permissions-for-your-microphone-in-windows)
- **Netzwerk.** Die Windows-Firewall sperrt ausgehende Verbindungen für den Diktierprozess. Monoloque prüft die Sperre vor der Inferenz. Die Modelleinrichtung nutzt `Monoloque.ModelSetup.exe`. Für Updates ruft `Monoloque.Update.exe` Versionsinformationen und Installationsdateien von GitHub ab. Mikrofonaufnahmen, Transkripte, Notizen und Bilder werden in der App verarbeitet. Auf verwalteten PCs müssen die Firewallprofile aktiv sein und die Geräterichtlinie die anwendungsspezifische Sperre zulassen.
- **Lokaler Speicher.** Fertige Texte und übernommene Zwischenablageinhalte bleiben im Arbeitsspeicher der Sitzung. Unfertige Mikrofonaufnahmen, Einstellungen und Wiederherstellungsdaten liegen geschützt im lokalen Windows-Profil. Für Whisper entsteht jeweils ein kurzer unverschlüsselter WAV-Abschnitt. Monoloque räumt ihn nach der Verarbeitung und verbliebene Arbeitsdateien beim nächsten Start auf. Eigene Screenshots sind PNG-Dateien und werden bei aktivierter Bereinigung nach sieben Tagen aus dem konfigurierten Ordner entfernt.
- **Bewusste Weitergabe.** Du entscheidest über Kopieren und JSON-Export. Monoloque kennzeichnet eigene Kopien für den Ausschluss vom Windows-Zwischenablageverlauf und der Cloud-Synchronisation. Andere Programme in deiner Windows-Sitzung können Inhalte der Systemzwischenablage lesen. In einer Remotedesktop-Sitzung sperrt Monoloque seinen Zwischenablagezugriff, da Windows Inhalte an den verbundenen Rechner weiterleiten kann. Mit deaktiviertem automatischem Kopieren bleibt das Ergebnis im Panel, bis du es selbst kopierst oder exportierst.

Die Modelldateien und der private Datenspeicher liegen unter `%LOCALAPPDATA%\Monoloque`. Wenn du nach einer Deinstallation alle lokalen Daten entfernen möchtest, kannst du diesen Ordner und die von dir gewählten Screenshot- und Exportdateien löschen.

## Power Automate und Skripte

Aktiviere **Einstellungen → Automation → Lokale Schnittstelle**, während Monoloque läuft. Verwende im Desktop-Flow die Aktion zum Ausführen einer Anwendung und ergänze `--action start`, `--action stop`, `--action screenshot` oder `--action send` als Argumente. Mikrofon und Screenshots brauchen vorher die jeweilige Freigabe in Monoloque. `stop` stößt die Verarbeitung an. `send` steht nach Abschluss des Diktats zur Verfügung.

Bei aktivierter Schnittstelle können Prozesse desselben Windows-Benutzers in derselben Sitzung mit `send` das ausgewählte Diktat abrufen. Die Antwort enthält Text, Notiz, übernommenen Kontext und Screenshot-Pfade. Ohne `--output` schreibt die CLI das JSON auf die Standardausgabe. Mit `--output` speichert sie es als unverschlüsselte lokale Datei.

```powershell
$app = "$env:LOCALAPPDATA\Programs\Monoloque\Monoloque.exe"
Start-Process $app -ArgumentList '--action stop' -Wait
# Wenn das Diktat fertig ist
$ziel = Join-Path $env:LOCALAPPDATA 'Monoloque\diktat.json'
Start-Process $app -ArgumentList "--action send --output `"$ziel`"" -Wait
```

## Builds und Versionen

Der [Windows-Workflow](.github/workflows/windows.yml) baut bei Pushes auf `main` und für Pull Requests separate Installer für x64 und ARM64. Er installiert und prüft die App jeweils auf einem Windows-Runner der passenden Architektur. Ein Tag wie `v0.4.0`, der zur Version in [Directory.Build.props](Directory.Build.props) passt, veröffentlicht beide geprüften Installer mit SHA-256-Prüfsummen als Release. Zwischenstände erscheinen mit `-ci.<Lauf>.<Versuch>` als Workflow-Artefakte.

```powershell
dotnet restore Monoloque.sln --locked-mode
dotnet build Monoloque.sln --no-restore -c Release
dotnet publish src/Monoloque/Monoloque.csproj -c Release -r win-x64 --self-contained true
```

Der zusätzliche Modelltest läuft bei Release-Tags automatisch. Er richtet die Modelle über das Hilfsprogramm ein, startet die installierte App neu und prüft mit gesperrtem Netzwerk Spracheingabe und Übersetzung. Im Laufprotokoll stehen Gerät und Laufzeiten. Versionsänderungen stehen in [CHANGELOG.md](CHANGELOG.md).
