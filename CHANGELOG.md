# Änderungen

## 0.1.1

- Diktieren, Glätten und Übersetzen laufen ausschließlich lokal. Modellinstallationen erfolgen über ein separates Hilfsprogramm. Der Installer richtet die Netzwerksperre für den Diktierprozess ein.
- Schlüssel des früheren Onlinediensts werden beim Upgrade aus dem lokalen Profil entfernt. Neue Mikrofonaufnahmen, Entwürfe und Einstellungen sind im Windows-Benutzerprofil verschlüsselt.
- Die Verarbeitung längerer Aufnahmen benötigt jeweils nur einen temporären Audioabschnitt. Der Verlauf, die Screenshot-Verarbeitung und die lokale Automationsschnittstelle haben zusätzliche Datenschutzprüfungen erhalten.
- Der Release-Workflow prüft die installierte App mit echter Spracherkennung und Übersetzung bei gesperrtem Netzwerk.

## 0.1.0

- Native Windows-App für x64 und ARM64 mit schwebendem Panel, globalen Tastenkürzeln und lokalem Diktat.
- Live-Aufnahmepegel, Fortschrittsanzeige, Medienimport, Screenshot- und Zwischenablagekontext.
- Lokales Glätten und Übersetzen, wiederaufnehmbare Diktate, aufrufbarer Verlauf und lokale Automationsschnittstelle.
- Automatisch erstellte, versionierte Windows-Installer mit SHA-256-Prüfsummen.
