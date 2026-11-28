Monoloque 0.3.0 für Windows 11 ab 24H2

- Auf AMD Ryzen AI bitte nach dem Upgrade unter **Einstellungen → Aufnahme → Lokale Modelle vorbereiten** die zusätzlichen Whisper-Dateien laden. Anschließend prüft ein kurzes Offline-Testdiktat den auf diesem PC tatsächlich verwendeten Beschleuniger.
- Der AMD-Pfad bevorzugt den NPU-Encoder mit CPU-Decoder. Als Ausweichweg steht Vulkan für die GPU bereit. Nach der Erkennung zeigt das Panel den verwendeten Pfad.
- Fragen bleiben beim Glätten Diktat. Monoloque entfernt Fülllaute direkt im Text und lädt das Textmodell nur für eine gewählte Übersetzung. Nach dem Diktat werden die Modelle freigegeben.
- Das schwebende Panel ist jetzt 288 statt 432 Anzeigeeinheiten breit. Aufnahmepegel, Verarbeitung, Verlauf und Tastenkürzel bleiben zugänglich.
- Die unsignierten x64- und ARM64-Installer haben jeweils eine SHA-256-Prüfsumme. Für einen Ryzen-PC ist x64 die passende Datei.
