# PDF Editor

Jednoduchý editor PDF pro Windows, který funguje bez internetu.

- slučování PDF, vkládání obrázků (JPG/PNG) a prázdných stránek
- změna pořadí stránek přetažením, otáčení, mazání (Delete / Backspace), Ctrl+Z
- komprese (mírná / střední / silná / maximální) s náhledem velikosti před uložením
- podpisy (nakreslené nebo z fotky), čísla stránek
- rozdělení PDF, export stránek do JPG/PNG
- rozpoznání textu (OCR) přes Windows – čeština i angličtina
- automatické aktualizace z této stránky

## Instalace

Stáhněte **PDF-Editor-Instalace.exe** z [nejnovějšího vydání](../../releases/latest) a spusťte ho.
Windows může ukázat varování „Neznámý vydavatel“ – klikněte na *Další informace → Přesto spustit*.

Požadavky: 64bitové Windows 10 (verze 2004 a novější) nebo Windows 11.

## Vydání nové verze

```powershell
.\release.ps1 -Version 1.4.0 -Notes "Co je nového"
```

Skript sestaví aplikaci i instalátor, spočítá kontrolní součty, nahraje kód a vytvoří vydání na GitHubu.
Nainstalované aplikace novou verzi nabídnou při příštím spuštění.

## Struktura

- `PdfEditor/` – aplikace (.NET, WPF)
- `Setup/` – instalátor (.NET Framework 4.8, obsahuje aplikaci)
- `Shared/` – společný kód (cesty instalace)
