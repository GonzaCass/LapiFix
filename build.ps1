# Compila la interfaz, el portable y el instalador. Deja todo en dist/.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content LapiFix.csproj -Raw)).Project.PropertyGroup.Version
Push-Location web; npm run build; Pop-Location
if ($LASTEXITCODE) { throw 'Falló la interfaz.' }
dotnet publish LapiFix.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o bin/portable
if ($LASTEXITCODE) { throw 'Falló la compilación.' }
New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item bin/portable/LapiFix.exe "dist/LapiFix-$version-portable-windows-x64.exe" -Force
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Falta Inno Setup 6.' }
& $iscc /Q "/DMyAppVersion=$version" installer/lapifix.iss
if ($LASTEXITCODE) { throw 'Falló el instalador.' }
