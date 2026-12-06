<#
  Vydá novou verzi PDF Editoru na GitHub.
  Použití:   .\release.ps1 -Version 1.4.0 -Notes "Opravena chyba při ukládání."
  Potřebuje: .NET SDK, git a GitHub CLI (gh) přihlášené k účtu, který vlastní úložiště.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Notes
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Verze musí být ve tvaru 1.2.3" }
# vadí jen spuštěná kopie ze složky tohoto projektu (nainstalovaná aplikace může klidně běžet)
if (Get-Process PdfEditor -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$PSScriptRoot\*" }) { throw "Zavřete nejdřív PDF Editor spuštěný ze složky projektu." }

# 1) číslo verze do všech míst
$utf8 = New-Object System.Text.UTF8Encoding $false
$files = @{
    'PdfEditor\PdfEditor.csproj' = '<Version>[^<]*</Version>', "<Version>$Version</Version>"
    'Setup\Setup.csproj'         = '<Version>[^<]*</Version>', "<Version>$Version</Version>"
    'Shared\InstallInfo.cs'      = 'Version = "[^"]*"', "Version = `"$Version`""
}
foreach ($f in $files.Keys) {
    $path = Join-Path $PSScriptRoot $f
    $text = [IO.File]::ReadAllText($path) -replace $files[$f][0], $files[$f][1]
    [IO.File]::WriteAllText($path, $text, $utf8)
}

# 2) sestavení aplikace a instalátoru
if (Test-Path Aplikace) { Remove-Item Aplikace -Recurse -Force }
dotnet publish PdfEditor\PdfEditor.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o Aplikace
if ($LASTEXITCODE -ne 0) { throw "Sestavení aplikace selhalo." }
dotnet build Setup\Setup.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "Sestavení instalátoru selhalo." }

$dist = Join-Path $PSScriptRoot 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null
Copy-Item Aplikace\PdfEditor.exe $dist
Copy-Item Setup\bin\Release\net48\PDF-Editor-Instalace.exe $dist

# 3) kontrolní součty (aplikace podle nich ověřuje stažené aktualizace)
$sums = Get-ChildItem $dist -Filter *.exe | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
}
[IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), ($sums -join "`n") + "`n", $utf8)

# 4) uložit kód a vydat verzi
# git a gh píšou běžná hlášení do stderr – Windows PowerShell by je bral jako chyby, proto kontrolujeme jen návratové kódy
$ErrorActionPreference = 'Continue'
git add -A 2>$null
git commit -m "Verze $Version" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Uložení změn (commit) selhalo." }
git tag "v$Version"
if ($LASTEXITCODE -ne 0) { throw "Vytvoření značky v$Version selhalo." }
git push origin HEAD --tags 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Nahrání kódu na GitHub selhalo." }
gh release create "v$Version" "$dist\PDF-Editor-Instalace.exe" "$dist\PdfEditor.exe" "$dist\SHA256SUMS.txt" `
    --title "PDF Editor $Version" --notes $Notes
if ($LASTEXITCODE -ne 0) { throw "Vytvoření vydání na GitHubu selhalo." }

Write-Host "Hotovo: verze $Version je venku. Aplikace ji uživatelům nabídne při příštím spuštění." -ForegroundColor Green
