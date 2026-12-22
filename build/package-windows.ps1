<#
.SYNOPSIS
    Baut das Windows-Programm: RechnungsWerk mit .NET-Laufzeit, Prüfdienst und Java in einem Ordner und daraus das
    Installationsprogramm RechnungsWerk-Setup-<Version>.exe.

.DESCRIPTION
    Braucht das .NET SDK und – für das Installationsprogramm – Inno Setup 6. Validator, Konfiguration und Java-Laufzeit
    kommen aus den offiziellen Veröffentlichungen und werden per SHA-256 geprüft. Was geladen wurde, bleibt in
    artifacts\cache liegen und wird beim nächsten Bau wiederverwendet.

    Bricht ab, wenn zu einem NuGet-Paket eine Sicherheitslücke bekannt ist oder wenn es .NET oder Java schon in einer
    neueren Fassung gibt.

    Ergebnis: artifacts\windows\app (Programmordner) und artifacts\RechnungsWerk-Setup-<Version>.exe.

.PARAMETER SkipInstaller
    Nur den Programmordner bauen, kein Installationsprogramm.

.PARAMETER Dotnet
    Pfad zu dotnet, wenn es nicht im Suchpfad liegt.

.PARAMETER InnoSetup
    Pfad zu ISCC.exe, wenn Inno Setup nicht am üblichen Ort installiert ist.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build\package-windows.ps1
#>
[CmdletBinding()]
param(
    [switch] $SkipInstaller,
    [string] $Dotnet = 'dotnet',
    [string] $InnoSetup
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Für ein Update: Adresse und Prüfsumme anpassen (die Prüfsumme steht in der jeweiligen Veröffentlichung).
# Validator und Konfiguration sind dieselben wie in docker/validator/Dockerfile – ein Test vergleicht beide Stellen.
$Downloads = @{
    Validator     = @{
        Url    = 'https://github.com/itplr-kosit/validator/releases/download/v1.6.3/validator-1.6.3-standalone.jar'
        Sha256 = '799e64befca97d4080e03608c80b85dd5a5ecc5f4ae4f35d1116ec2855b9a7c9'
    }
    Configuration = @{
        Url    = 'https://github.com/itplr-kosit/validator-configuration-xrechnung/releases/download/v2026-08-31/xrechnung-3.0.2-validator-configuration-2026-08-31.zip'
        Sha256 = '2530cd107c414511c5d0462ec10f886910395abfca820db82e83d70bf01221a8'
    }
    Java          = @{
        Url    = 'https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/OpenJDK21U-jre_x64_windows_hotspot_21.0.13.1_2.zip'
        Sha256 = 'e15ee1e54a5a3b38027a09cedfa87bc3348d7dd3ce50866dd3d9671d7fffc6c1'
    }
}

$Root = Split-Path -Parent $PSScriptRoot
$Artifacts = Join-Path $Root 'artifacts'
$Cache = Join-Path $Artifacts 'cache'
$App = Join-Path $Artifacts 'windows\app'
$Licenses = Join-Path $App 'Lizenzen'

function Invoke-Checked([string] $What, [scriptblock] $Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$What ist fehlgeschlagen (Code $LASTEXITCODE)."
    }
}

# Lädt eine Datei in den Zwischenspeicher und gibt sie nur zurück, wenn ihre Prüfsumme stimmt.
function Get-VerifiedFile([hashtable] $Download) {
    $name = [Uri]::UnescapeDataString(([Uri] $Download.Url).Segments[-1])
    $file = Join-Path $Cache $name
    if (-not (Test-Path $file) -or (Get-FileHash $file -Algorithm SHA256).Hash -ne $Download.Sha256) {
        Write-Host "Lade $($Download.Url)"
        $partial = "$file.teil"
        Invoke-WebRequest -Uri $Download.Url -OutFile $partial -UseBasicParsing
        Move-Item $partial $file -Force
    }

    $actual = (Get-FileHash $file -Algorithm SHA256).Hash
    if ($actual -ne $Download.Sha256) {
        Remove-Item $file -Force
        throw "Die Prüfsumme von $name stimmt nicht (erwartet $($Download.Sha256), bekommen $($actual.ToLowerInvariant())). Die Datei wurde verworfen."
    }

    return $file
}

# .NET und Java stecken fest im Programm, Windows Update hält sie dort nicht aktuell. Ein Bau mit einem alten SDK lieferte
# deshalb bekannte Sicherheitslücken aus, ohne dass es auffällt: NuGet warnt nur vor Paketen, nicht vor der Laufzeit.
function Assert-LatestDotnet([string] $Shipped) {
    $channel = $Shipped -replace '^(\d+\.\d+)\..*$', '$1'
    $latest = (Invoke-RestMethod "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json").'latest-runtime'
    if ($Shipped -ne $latest) {
        throw "Im Programm steckt .NET $Shipped, aktuell ist $latest. Bitte zuerst das .NET SDK aktualisieren: https://dotnet.microsoft.com/download"
    }
}

function Assert-LatestJava([string] $Shipped) {
    $major = $Shipped -replace '^(\d+)\..*$', '$1'
    $latest = @(Invoke-RestMethod "https://api.adoptium.net/v3/assets/latest/$major/hotspot?architecture=x64&image_type=jre&os=windows&vendor=eclipse")[0].release_name
    if ("jdk-$Shipped" -ne $latest) {
        throw "Im Programm steckt Java $Shipped, aktuell ist $latest. Bitte Adresse und Prüfsumme oben in diesem Skript anpassen."
    }
}

function Expand-Zip([string] $Zip, [string] $Target) {
    if (Test-Path $Target) {
        Remove-Item $Target -Recurse -Force
    }

    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Target)
}

function Read-ZipEntry([string] $Zip, [string] $Entry, [string] $Target) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $found = $archive.GetEntry($Entry)
        if ($null -eq $found) {
            throw "$Entry fehlt in $Zip."
        }

        [IO.Compression.ZipFileExtensions]::ExtractToFile($found, $Target, $true)
    }
    finally {
        $archive.Dispose()
    }
}

# Startet das gebaute Programm einmal mit leerem Datenordner und holt alles ab, was die erste Seite im Browser braucht.
# Dass es läuft und antwortet, reicht nicht: Fehlt das Skript der Oberfläche, bleiben die Seiten leer.
function Test-Program([string] $Program, [string] $Data) {
    $bytes = [IO.File]::ReadAllBytes($Program)
    if ([BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 0x5C) -ne 2) {
        throw "$Program würde eine Konsole öffnen – die Einstellung in RechnungsWerk.Web.csproj greift nicht mehr."
    }

    if (Test-Path $Data) {
        Remove-Item $Data -Recurse -Force
    }

    $process = Start-Process $Program -PassThru -ArgumentList '--Desktop:Window', 'false', '--Desktop:OpenBrowser', 'false', '--Data:Path', "`"$Data`""
    try {
        $portFile = Join-Path $Data 'desktop.json'
        $deadline = (Get-Date).AddSeconds(60)
        while (-not (Test-Path $portFile)) {
            if ($process.HasExited -or (Get-Date) -gt $deadline) {
                throw 'Das gebaute Programm ist nicht gestartet.'
            }

            Start-Sleep -Milliseconds 200
        }

        $address = "http://localhost:$((Get-Content $portFile -Raw | ConvertFrom-Json).Port)/"
        $page = (Invoke-WebRequest $address -UseBasicParsing).Content
        $files = @([regex]::Matches($page, '<(?:script|link)\b[^>]*?\b(?:src|href)="([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        if (-not ($files -like '*blazor.web*')) {
            throw 'Die Startseite bindet das Skript der Oberfläche nicht ein.'
        }

        foreach ($file in $files) {
            try {
                Invoke-WebRequest "$address$file" -UseBasicParsing | Out-Null
            }
            catch {
                throw "Dem gebauten Programm fehlt ${file}: $($_.Exception.Message)"
            }
        }

        Write-Host "Kurzprobe: Startseite und $($files.Count) Dateien kommen an."
    }
    finally {
        if (-not $process.HasExited) {
            Start-Process $Program -Wait -ArgumentList '--beenden', '--Desktop:Window', 'false', '--Data:Path', "`"$Data`""
            if (-not $process.WaitForExit(15000)) {
                $process.Kill()
            }
        }

        Remove-Item $Data -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-NuspecValue([xml] $Nuspec, [string] $Name) {
    $node = $Nuspec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='$Name']")
    if ($null -eq $node) {
        return $null
    }

    return $node.InnerText.Trim()
}

Add-Type -AssemblyName System.IO.Compression.FileSystem

[xml] $props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
$Version = $props.Project.PropertyGroup.Version
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Die Version in Directory.Build.props ist nicht lesbar: '$Version'."
}

$javaVersion = [regex]::Match([Uri]::UnescapeDataString($Downloads.Java.Url), 'jdk-([\d.+]+)/').Groups[1].Value

Write-Host "RechnungsWerk $Version für Windows"
Assert-LatestJava $javaVersion
New-Item -ItemType Directory -Force -Path $Cache | Out-Null
if (Test-Path $App) {
    Remove-Item $App -Recurse -Force
}

# --- Programm mit eigener .NET-Laufzeit ---
# Die letzten beiden Angaben: Pakete neu auflösen und bekannte Sicherheitslücken (NU1901 bis NU1904) als Fehler werten –
# sonst sind sie nur Warnungen (Directory.Build.props).
Invoke-Checked 'dotnet publish' {
    & $Dotnet publish (Join-Path $Root 'src\RechnungsWerk.Web\RechnungsWerk.Web.csproj') --configuration Release --runtime win-x64 `
        --self-contained true -p:RechnungsWerkDesktop=true -p:DebugType=none -p:DebugSymbols=false --output $App --nologo --verbosity quiet `
        -p:RestoreForce=true -p:WarningsNotAsErrors=
}

$deps = Get-Content (Join-Path $App 'RechnungsWerk.Web.deps.json') -Raw | ConvertFrom-Json
$runtimes = @($deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'runtimepack' })
if ($runtimes.Count -ne 2) {
    throw "Im Programm sollten zwei Laufzeiten stecken (.NET und ASP.NET Core), gefunden: $($runtimes.Name -join ', ')"
}

$runtimes | ForEach-Object { Assert-LatestDotnet (($_.Name -split '/')[1]) }

Rename-Item (Join-Path $App 'RechnungsWerk.Web.exe') 'RechnungsWerk.exe'
# Nur für den Betrieb hinter IIS bzw. für die Entwicklung – gehört nicht ins Windows-Programm.
Remove-Item (Join-Path $App 'web.config'), (Join-Path $App 'appsettings.Development.json') -Force -ErrorAction SilentlyContinue

# --- Prüfdienst: Validator, Konfiguration, Java ---
$validator = Join-Path $App 'validator'
New-Item -ItemType Directory -Force -Path $validator | Out-Null
$jar = Get-VerifiedFile $Downloads.Validator
Copy-Item $jar (Join-Path $validator 'validator.jar')
Expand-Zip (Get-VerifiedFile $Downloads.Configuration) (Join-Path $validator 'configuration')
if (-not (Test-Path (Join-Path $validator 'configuration\scenarios.xml'))) {
    throw 'In der Validator-Konfiguration fehlt scenarios.xml.'
}

# Das Java-Archiv enthält genau einen Ordner; er wird zu validator\jre.
$unpacked = Join-Path $Artifacts 'windows\jre-entpackt'
Expand-Zip (Get-VerifiedFile $Downloads.Java) $unpacked
$jreFolders = @(Get-ChildItem $unpacked -Directory)
if ($jreFolders.Count -ne 1 -or -not (Test-Path (Join-Path $jreFolders[0].FullName 'bin\java.exe'))) {
    throw 'Das Java-Archiv hat nicht den erwarteten Aufbau.'
}

Move-Item $jreFolders[0].FullName (Join-Path $validator 'jre')
Remove-Item $unpacked -Recurse -Force

# --- Lizenzen ---
New-Item -ItemType Directory -Force -Path $Licenses | Out-Null
Copy-Item (Join-Path $Root 'LICENSE') (Join-Path $App 'LICENSE.txt')
Copy-Item (Join-Path $Root 'src\RechnungsWerk.Core\Pdf\Fonts\OFL.txt') (Join-Path $Licenses 'Liberation-Sans-OFL.txt')
Copy-Item (Join-Path $PSScriptRoot 'licenses\MIT.txt') (Join-Path $Licenses 'MIT.txt')
Read-ZipEntry $jar 'LICENSE.validator' (Join-Path $Licenses 'Apache-2.0.txt')
Read-ZipEntry $jar 'META-INF/NOTICE' (Join-Path $Licenses 'KoSIT-Validator-NOTICE.txt')

$packages = (& $Dotnet nuget locals global-packages --list) -replace '^[^:]+:\s*', ''
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('Mitgelieferte Software anderer Anbieter')
$lines.Add('=======================================')
$lines.Add('')
$lines.Add("RechnungsWerk $Version steht unter der GNU Affero General Public License v3.0 (LICENSE.txt im Programmordner).")
$lines.Add('Diese Datei nennt die Bausteine anderer Anbieter im Windows-Programm, jeweils mit Urheber und Lizenz.')
$lines.Add('Die Lizenztexte liegen in diesem Ordner.')
$lines.Add('')

# Nach Namen geordnet; die .NET-Laufzeit steht dabei unter ihrem eigenen Namen, nicht unter „runtimepack“.
foreach ($library in ($deps.libraries.PSObject.Properties | Sort-Object { $_.Name -replace '^runtimepack\.', '' })) {
    $id, $libraryVersion = $library.Name.Split('/')
    if ($library.Value.type -eq 'runtimepack') {
        # .NET-Laufzeit und ASP.NET Core: Lizenz und Hinweise liegen im jeweiligen Paket.
        $packId = $id -replace '^runtimepack\.', ''
        $pack = Join-Path $packages "$($packId.ToLowerInvariant())\$libraryVersion"
        $short = if ($packId -like '*AspNetCore*') { 'aspnetcore' } else { 'dotnet' }
        Copy-Item (Join-Path $pack 'LICENSE.txt') (Join-Path $Licenses "$short-LICENSE.txt")
        Copy-Item (Join-Path $pack 'THIRD-PARTY-NOTICES.txt') (Join-Path $Licenses "$short-THIRD-PARTY-NOTICES.txt")
        $lines.Add("$packId $libraryVersion")
        $lines.Add('  © Microsoft Corporation')
        $lines.Add("  Lizenz: MIT ($short-LICENSE.txt), enthaltene Bestandteile: $short-THIRD-PARTY-NOTICES.txt")
        $lines.Add('  https://dotnet.microsoft.com')
        $lines.Add('')
        continue
    }

    if ($library.Value.type -ne 'package') {
        continue
    }

    $nuspecFile = Join-Path $packages "$($id.ToLowerInvariant())\$libraryVersion\$($id.ToLowerInvariant()).nuspec"
    if (-not (Test-Path $nuspecFile)) {
        throw "Zu $($library.Name) fehlt die Paketbeschreibung ($nuspecFile) – die Lizenz lässt sich nicht nennen."
    }

    [xml] $nuspec = Get-Content $nuspecFile -Raw -Encoding UTF8
    $license = Get-NuspecValue $nuspec 'license'
    if (-not $license) {
        $license = Get-NuspecValue $nuspec 'licenseUrl'
    }

    if ($license -notin @('MIT', 'Apache-2.0')) {
        # Eine neue Abhängigkeit mit anderer Lizenz soll nicht unbemerkt ins Paket rutschen.
        throw "$($library.Name) hat die Lizenz '$license'. Bitte prüfen und den Lizenztext unter build\licenses ergänzen."
    }

    $owner = (@((Get-NuspecValue $nuspec 'authors'), (Get-NuspecValue $nuspec 'copyright')) | Where-Object { $_ }) -join ' – '
    $lines.Add("$id $libraryVersion")
    $lines.Add("  $owner")
    $lines.Add("  Lizenz: $license ($license.txt)")
    $projectUrl = Get-NuspecValue $nuspec 'projectUrl'
    if ($projectUrl) {
        $lines.Add("  $projectUrl")
    }

    $lines.Add('')
}

$validatorVersion = [regex]::Match($Downloads.Validator.Url, 'validator-([\d.]+)-standalone').Groups[1].Value
$configurationName = [IO.Path]::GetFileNameWithoutExtension(([Uri] $Downloads.Configuration.Url).Segments[-1])
$lines.AddRange([string[]] @(
        'SQLite (in e_sqlite3.dll)',
        '  Gemeinfrei (Public Domain)',
        '  https://www.sqlite.org/copyright.html',
        '',
        "KoSIT-Validator $validatorVersion (validator\validator.jar)",
        '  © Koordinierungsstelle für IT-Standards (KoSIT)',
        '  Lizenz: Apache-2.0 (Apache-2.0.txt), enthaltene Bestandteile: KoSIT-Validator-NOTICE.txt',
        '  https://github.com/itplr-kosit/validator',
        '',
        "Validator-Konfiguration XRechnung: $configurationName (validator\configuration)",
        '  © Koordinierungsstelle für IT-Standards (KoSIT)',
        '  Lizenz laut Projektseite: Apache-2.0. Enthält Regeln und Schemata von CEN, OASIS (UBL 2.1) und UN/CEFACT;',
        '  die Quellen nennt validator\configuration\README.md.',
        '  https://github.com/itplr-kosit/validator-configuration-xrechnung',
        '',
        "Eclipse Temurin $javaVersion – Java-Laufzeit für den Prüfdienst (validator\jre)",
        '  GNU General Public License v2 mit Classpath Exception; Lizenztexte in validator\jre\legal',
        '  https://adoptium.net',
        '',
        'Schrift Liberation Sans (in den erzeugten PDF-Rechnungen)',
        '  SIL Open Font License 1.1 (Liberation-Sans-OFL.txt)',
        '  https://github.com/liberationfonts/liberation-fonts',
        ''
    ))
[IO.File]::WriteAllLines((Join-Path $Licenses 'Drittanbieter.txt'), $lines, (New-Object System.Text.UTF8Encoding $true))

$size = (Get-ChildItem $App -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Programmordner: {0} ({1:N0} MB)" -f $App, ($size / 1MB))
Test-Program (Join-Path $App 'RechnungsWerk.exe') (Join-Path $Artifacts 'windows\probe')

if ($SkipInstaller) {
    return
}

# --- Installationsprogramm ---
if (-not $InnoSetup) {
    $InnoSetup = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $InnoSetup -or -not (Test-Path $InnoSetup)) {
    throw 'Inno Setup 6 wurde nicht gefunden (https://jrsoftware.org/isinfo.php). Mit -InnoSetup lässt sich der Pfad zu ISCC.exe angeben.'
}

Invoke-Checked 'Inno Setup' {
    & $InnoSetup "/DAppVersion=$Version" "/DSourceDir=$App" "/DOutputDir=$Artifacts" /Q (Join-Path $Root 'installer\rechnungswerk.iss')
}

$setup = Join-Path $Artifacts "RechnungsWerk-Setup-$Version.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$setup.sha256", "$hash  RechnungsWerk-Setup-$Version.exe`n", (New-Object System.Text.UTF8Encoding $false))
Write-Host ("Installationsprogramm: {0} ({1:N0} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
Write-Host "SHA-256: $hash"
