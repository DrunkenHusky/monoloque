# Änderungen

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
