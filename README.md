# Monoloque

<p align="center">
  <img src="docs/images/monoloque.webp" width="100%" alt="Monoloque. Deine Stimme als Text. Diktieren und übersetzen auf Windows."/>
</p>

**Monoloque ist ein schwebendes Diktat-Panel für Windows.** Starte die Aufnahme aus deiner aktuellen App, sprich und füge das fertige Diktat mit **Strg+V** ein. Du kannst Screenshots und kopierten Kontext anhängen, Füllwörter entfernen und den Text vor dem Einfügen übersetzen.

[Windows-Installer herunterladen](https://github.com/DrunkenHusky/monoloque/releases/latest) · [Automatische Builds und Prüfungen](https://github.com/DrunkenHusky/monoloque/actions/workflows/windows.yml)

## Loslegen

1. Lade den passenden Installer herunter. **x64** ist für Intel- und AMD-PCs, **ARM64** für Windows-PCs mit ARM-Prozessor. Monoloque benötigt Windows 11 ab Version 24H2. Die Installer sind unsigniert. Die zugehörigen SHA-256-Prüfsummen stehen beim Release.
2. Öffne Monoloque und gehe für die Einrichtung zu **Einstellungen → Aufnahme → Lokale Modelle vorbereiten**. Für Modelle und passende Ausführungskomponenten steht dort der Downloadfortschritt. Diktieren, Glätten und Übersetzen laufen danach lokal.
3. Drücke **Strg+Alt+Leertaste**, erteile die Freigaben und sprich. Beim erneuten Drücken beginnt die Transkription. Das Ergebnis bleibt im Panel und kann auf Wunsch automatisch in die Zwischenablage.

| Standardkürzel | Aktion |
| --- | --- |
| **Strg+Alt+Leertaste** | Aufnahme starten oder stoppen |
| **Strg+Alt+F10** | Bildschirm unter dem Mauszeiger während der Aufnahme anhängen |
| **Strg+Alt+V** | Monoloque-Zwischenablageverlauf öffnen oder schließen |
| **Enter** | Im Panel starten, stoppen oder ein gespeichertes Diktat erneut versuchen |
| **Esc** | Aktuelle Aufnahme verwerfen, laufende Verarbeitung abbrechen oder Panel ausblenden |

Alle drei globalen Kürzel sind unter **Einstellungen → Panel** änderbar. Drücke im Eingabefeld die gewünschte Kombination, oder leere das Feld mit **Entf**. Zum Verschieben ziehst du die Titelleiste. **Im Vordergrund** ist standardmäßig aktiv und lässt sich abschalten. Ein Doppelklick auf die Titelleiste minimiert das Panel in den Infobereich, solange keine Aufnahme läuft. Windows-Start, Eingangsgerät, Töne, Aufnahmelimit und Farbschema lassen sich einstellen.

## Monoloque im Einsatz

<p>
  <img src="docs/images/aufnahme-motiv.webp" width="49%" alt="Der Aufnahmepegel ist sichtbar. Ein Screenshot und ein kopierter Link sind ans Diktat angehängt."/>
  <img src="docs/images/verlauf-motiv.webp" width="49%" alt="Der Zwischenablageverlauf lässt sich mit Strg+Alt+V öffnen."/>
</p>

Die Aufnahmen zeigen die Windows-App mit Beispieldaten.

| Aufnahme | Verarbeitung | Fertiges Diktat |
| --- | --- | --- |
| [![Live-Pegel und Aufnahmedauer](docs/images/aufnahme.png)](docs/images/aufnahme.png) | [![Fortschrittsanzeige beim Glätten](docs/images/verarbeitung.png)](docs/images/verarbeitung.png) | [![Fertiges Diktat mit Kopierfunktion](docs/images/diktat.png)](docs/images/diktat.png) |

[Zwischenablageverlauf ansehen](docs/images/verlauf.png)

## Was Monoloque kann

- **Aufnehmen und transkribieren.** Der Live-Pegel zeigt eingehenden Ton. Bei längeren Aufnahmen und importierten Dateien arbeitet sich Monoloque in kurzen Abschnitten durch das Audio. Audios und Videos lassen sich ins Panel ziehen oder über den Dateiauswahldialog öffnen. Unterstützte Formate hängen von den Windows-Mediencodecs ab. Fehlgeschlagene Diktate kannst du aus dem Panel erneut versuchen, auch nach einem Neustart.
- **Diktat glätten und übersetzen.** Optional entfernt Monoloque Füllwörter wie „äh“, „ähh“ und „ähm“, glättet Wiederholungen und setzt Satzzeichen und Absätze. Übersetzung erfolgt anschließend lokal in die eingestellte Zielsprache. Ein Klick auf die Zielsprache im Panel überspringt sie für das jeweilige Diktat. Bei einem Fehler bleibt dir der Text in der Originalsprache erhalten.
- **Kontext anhängen.** Die Kamera fügt den Bildschirm unter dem Mauszeiger als PNG an. Der Text enthält die Dateipfade und kann eine eigene Notiz enthalten. Nach dem Diktat kannst du die Screenshots als Dateiliste in die Zwischenablage kopieren. Optional sammelt die App während der Aufnahme Windows-Screenshots sowie kopierte Texte, Links oder Dateipfade.
- **Frühere Diktate wiederfinden.** Der Verlauf enthält die letzten zehn fertigen Diktate der laufenden Sitzung. Öffne ihn mit **Strg+Alt+V** und kopiere einen Eintrag erneut per Enter oder Doppelklick.
- **Weitere Apps anbinden.** Die lokale Schnittstelle bietet die Aktionen `start`, `stop`, `screenshot` und `send`. Optional erhält ein gewähltes Windows-Programm die Zwischenablage nach erfolgreichem Kopieren oder ein Diktat als JSON beim manuellen Senden.

## Lokale Modelle und Freigaben

**Whisper Small** erkennt Sprache. **Qwen2.5-1.5B-Instruct** glättet und übersetzt. Das Panel zeigt das jeweils verwendete Gerät an. Monoloque bevorzugt kompatible **NPU-Varianten**, verwendet danach **GPU-Varianten** und nutzt die CPU als letzte Rückfallstufe. Welche Varianten verfügbar sind, hängt vom Modell, der Windows-Version und dem installierten Treiber ab. [Whisper](https://github.com/openai/whisper) · [Qwen](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct) · [Windows ML und Treiber](https://learn.microsoft.com/windows/ai/new-windows-ml/supported-execution-providers)

- Monoloque fragt vor der Nutzung des Mikrofons, der Bildschirmaufnahme und dem automatischen Kopieren nach. Das Lesen kopierter Inhalte ist getrennt und optional. In den Einstellungen kannst du die Freigaben ändern. Die Windows-Einstellung **Desktop-Apps den Zugriff auf das Mikrofon erlauben** muss aktiv sein. [Windows-Mikrofonberechtigungen](https://support.microsoft.com/en-us/windows/privacy/turn-on-app-permissions-for-your-microphone-in-windows)
- Bei lokaler Verarbeitung bleiben Audio, Transkripte und Screenshots auf deinem PC. Beim Einrichten lädt Microsofts Laufzeit Modelle und passende Komponenten. Monoloque deaktiviert optionale Laufzeitdiagnostik, soweit die Laufzeit das unterstützt. Die Laufzeit kann bei bestehender Verbindung weiterhin technische Ereignisse an Microsoft senden. [Foundry Local](https://github.com/microsoft/Foundry-Local)
- Der optionale Modus **GPT Transcribe** benötigt deine ausdrückliche Zustimmung und einen eigenen OpenAI-API-Schlüssel. Der Schlüssel liegt mit Windows DPAPI verschlüsselt im Benutzerprofil. Nur Audio geht für diese Option an OpenAI. Wenn die Antwort ausbleibt oder fehlschlägt, versucht Monoloque die lokale Erkennung. Die Cloud-Nutzung wird von OpenAI separat berechnet.
- Die App hält fertige Texte im Arbeitsspeicher. Sie bewahrt unvollendete Mikrofonaufnahmen für einen erneuten Versuch auf und löscht sie nach erfolgreicher Verarbeitung oder beim Verwerfen. Eigene Screenshots werden standardmäßig nach sieben Tagen aus dem gewählten Ordner bereinigt. Dateien beim Import bleiben am ursprünglichen Ort. Monoloque überspringt geschützte Einträge bekannter Passwortmanager und markiert eigene Kopien zur Ausnahme aus dem Windows-Cloudverlauf.

## Power Automate und Skripte

Aktiviere **Einstellungen → Automation → Lokale Schnittstelle**, während Monoloque läuft. Verwende im Desktop-Flow die Aktion zum Ausführen einer Anwendung und ergänze `--action start`, `--action stop`, `--action screenshot` oder `--action send` als Argumente. Mikrofon und Screenshots brauchen vorher die jeweilige Freigabe in Monoloque. `stop` stößt die Verarbeitung an. `send` steht nach Abschluss des Diktats zur Verfügung.

Ein fertiges Diktat kann per JSON an ein gewähltes Programm übergeben oder als Datei abgeholt werden. Der Versand enthält Text, Notiz, kopierten Kontext und Screenshot-Pfade. Übergebene Dateien und Texte können vom empfangenden Programm weiterverarbeitet werden.

```powershell
$app = "$env:LOCALAPPDATA\Programs\Monoloque\Monoloque.exe"
Start-Process $app -ArgumentList '--action stop' -Wait
# Wenn das Diktat fertig ist
Start-Process $app -ArgumentList '--action send --output "C:\Temp\diktat.json"' -Wait
```

## Builds und Versionen

Der [Windows-Workflow](.github/workflows/windows.yml) baut bei Pushes auf `main` und für Pull Requests separate Installer für x64 und ARM64. Auf dem x64-Windows-Runner installiert und prüft er die App. Ein Tag wie `v0.1.0`, der zur Version in [Directory.Build.props](Directory.Build.props) passt, veröffentlicht beide geprüften Installer mit SHA-256-Prüfsummen als Release. Zwischenstände erscheinen mit `-ci.<Lauf>.<Versuch>` als Workflow-Artefakte.

```powershell
dotnet restore Monoloque.sln --locked-mode
dotnet build Monoloque.sln --no-restore -c Release
dotnet publish src/Monoloque/Monoloque.csproj -c Release -r win-x64 --self-contained true
```

Im Workflow lässt sich zusätzlich ein Test mit einer echten Sprachdatei und lokaler Übersetzung starten. Er läuft bei Release-Tags automatisch. Versionsänderungen stehen in [CHANGELOG.md](CHANGELOG.md).
