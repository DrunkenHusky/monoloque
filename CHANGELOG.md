# Änderungen

## 0.6.1

- Whisper Medium transkribiert alle Diktate und Dateiimporte. Bei einem fehlenden Modell führt Monoloque vor der Aufnahme zur Modelleinrichtung.
- Das Panel zeigt erkannte Abschnitte schon während der Aufnahme und scrollt zum neuesten Text. Übersetzungen und Schreibaktionen folgen nach dem Stoppen.
- Die AMD-NPU hat Vorrang. Der Diktatstatus meldet das verwendete Gerät und Hinweise, falls der AMD-Encoder oder die XRT-Laufzeit fehlt.
- Ein Klick auf die Windows-Update-Benachrichtigung startet das Update direkt, sobald Monoloque für eine Installation bereit ist.

## 0.6.0

- Das Sofort-Diktat setzt Text am Cursor in Word Desktop ein. In Excel und Word korrigiert Monoloque den zuvor eingefügten Text, solange das Diktatziel und die betreffende Stelle passen.
- In weiteren unterstützten Textfeldern tippt die virtuelle Windows-Tastatur fertige Abschnitte. Wechselt das Eingabefeld, bleibt der Abschnitt im Verlauf. Die Tastatur gibt keine Befehle zum Absenden oder Löschen ein.
- Schreibaktionen wie **E-Mail** verwenden auf Ryzen AI eine gründlichere Spracherkennung mit mehr Erkennungskandidaten. Whisper Medium bleibt eine wählbare Option. Die Standardvorlage übernimmt Namen und Zahlungsangaben eng aus dem Diktat. Das Original kannst du weiterhin kopieren.
- Monoloque versucht zuerst die verfügbaren NPU-Modelle, dann GPU-Modelle und zuletzt die CPU. Bei der AMD-Whisper-Variante beschleunigt die NPU den Encoder. Der Decoder läuft auf der CPU. Bestehende CPU-Einstellungen für Schreibaktionen und Übersetzung bleiben gespeichert.

## 0.5.0

- Monoloque sucht beim Start und danach täglich nach stabilen Updates. Du kannst die automatische Suche unter **Einstellungen → Panel** ausschalten oder im Infobereich manuell suchen.
- Nach deiner Bestätigung lädt Monoloque den passenden Windows-Installer herunter, prüft seine SHA-256-Summe und startet nach der Installation neu.
- Beim ersten sichtbaren Start nach einem Versionswechsel zeigt Monoloque einmalig die **Neuerungen**. Du kannst sie später im Menü im Infobereich erneut öffnen.
- Diktat, Übersetzung und deine LLM-Einstellungen bleiben lokal. Der separate Update-Helfer fragt die öffentliche Versionsliste auf GitHub ab.

## 0.4.2

- Beim Stoppen lässt sich das Sofort-Diktat bereits während der Aufbereitung abbrechen. Wiederhergestellte Sofort-Diktate bleiben im Verlauf. Ältere Aufnahmen ohne gespeicherten Modus werden beim Wiederholen ebenfalls nur im Verlauf abgelegt.
- Excel bindet das fokussierte Arbeitsblatt als Diktatziel. Der Verlauf behält die Auswahl, wenn ein weiteres Diktat fertig wird.
- Wiederherstellbare Importe bleiben auch bei einer vorübergehend nicht verfügbaren Quelle gespeichert. Die Einstellungen behalten ein getrenntes Mikrofon und lassen sich bei einem belegten, unveränderten Kürzel speichern.
- AMD-Downloads haben auch während der Dateiübertragung ein Zeitlimit. Die Einrichtung kann eine verfügbare lokale Modellvariante verwenden, wenn die andere ausfällt.
- Die lokale Schnittstelle bleibt nach einem fehlgeschlagenen Aufruf verfügbar. Der Installer behält die Firewallsperre für verbleibende Programmdateien bei.

## 0.4.1

- Das Sofort-Diktat beendet den Mikrofonzugriff beim Verwerfen sofort. Die abschließende Verarbeitung lässt sich abbrechen und aus der gespeicherten Aufnahme erneut starten.
- Beim Zurückwechseln in eine unveränderte Excel-Zelle ergänzt Monoloque auch später erkannte Abschnitte. Der Verlauf behält die Reihenfolge des gesprochenen Texts bei.
- Die Modellvorbereitung berücksichtigt gespeicherte Diktate. Übernommener Kontext und Zielsprache bleiben auch bei einer Wiederherstellung so eingestellt, wie sie für die Aufnahme ausgewählt wurden.
- Die App prüft die lokalen Modelldateien vor dem Laden. Beim Ausfall eines AMD-Beschleunigers versucht sie die nächste lokal eingerichtete und geschützte Variante.
- Ein belegtes Tastenkürzel lässt die übrigen Kürzel verfügbar. Aus reinen Fülllauten entsteht kein Diktat aus Satzzeichen.

## 0.4.0

- Das 252 Anzeigeeinheiten breite Panel nutzt Windows-11-Steuerelemente, ein Mikrofonsymbol mit Tastaturhinweis und ein Stoppsymbol während der Aufnahme.
- Sofort-Diktat schreibt abschnittsweise in unterstützte Textfelder und Excel-Zellen. Der Verlauf enthält das gesamte Diktat.
- Neue Zeilen und Absätze lassen sich sprechen. Eigene Schreibaktionen, ein E-Mail-Modus und persönliche Stilvorgaben sind lokal konfigurierbar.
- Die App prüft die benötigten Modelle vor Aufnahme und Import. Deutsch nach Deutsch überspringt die Übersetzung auch bei automatisch erkanntem Deutsch.
- Auf Ryzen AI ist Whisper Medium optional. Für Schreibaktionen und Übersetzungen stehen kompatible Foundry-Beschleuniger und ein lokaler Vulkan-Ausweichweg zur Verfügung. CPU-Nutzung für diese Textaufgaben ist dort standardmäßig deaktiviert.

## 0.3.0

- AMD Ryzen AI auf x64 erhält einen lokalen Whisper-NPU-Encoder und Vulkan als GPU-Ausweichweg. Das x64-Setup richtet für beide Prozesse ausgehende Firewallsperren ein.
- Fülllaute werden regelbasiert entfernt. Die Aufnahme lädt kein Modell im Hintergrund. Nach der Verarbeitung gibt die App die Modelle frei.
- Das verschiebbare Panel ist 288 Anzeigeeinheiten breit, mit einer kompakten, scrollbar lesbaren Vorschau.

## 0.2.0

- Diktieren, Glätten und Übersetzen laufen ausschließlich lokal. Modellinstallationen erfolgen über ein separates Hilfsprogramm. Der Installer richtet die Netzwerksperre für den Diktierprozess ein.
- Schlüssel des früheren Onlinediensts werden beim Upgrade aus dem lokalen Profil entfernt. Neue Mikrofonaufnahmen, Entwürfe und Einstellungen sind im Windows-Benutzerprofil verschlüsselt.
- Die Verarbeitung längerer Aufnahmen benötigt jeweils nur einen temporären Audioabschnitt. Der Verlauf, die Screenshot-Verarbeitung und die lokale Automationsschnittstelle haben zusätzliche Datenschutzprüfungen erhalten.
- Der Release-Workflow prüft die installierte App mit echter Spracherkennung und Übersetzung bei gesperrtem Netzwerk.

## 0.1.0

- Native Windows-App für x64 und ARM64 mit schwebendem Panel, globalen Tastenkürzeln und lokalem Diktat.
- Live-Aufnahmepegel, Fortschrittsanzeige, Medienimport, Screenshot- und Zwischenablagekontext.
- Lokales Glätten und Übersetzen, wiederaufnehmbare Diktate, aufrufbarer Verlauf und lokale Automationsschnittstelle.
- Automatisch erstellte, versionierte Windows-Installer mit SHA-256-Prüfsummen.
