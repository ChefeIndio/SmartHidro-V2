$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (Get-Process -Name "Revit" -ErrorAction SilentlyContinue) {
    Write-Host "[AVISO] Feche o Revit 2026 antes de instalar." -ForegroundColor Yellow
    exit 1
}

# 1. Remove instalacoes antigas/duplicadas (evita erro de painel ja existente)
$LocaisAntigos = @(
    (Join-Path $env:APPDATA "Autodesk\Revit\Addins\2026"),
    "C:\ProgramData\Autodesk\Revit\Addins\2026"
)
foreach ($pasta in $LocaisAntigos) {
    if (Test-Path $pasta) {
        Get-ChildItem -Path $pasta -Filter "*.addin" -ErrorAction SilentlyContinue | Where-Object {
            $_.Name -match "BahrHidro|SmartHidro" -or (Select-String -Path $_.FullName -Pattern "BahrHidro|SmartHidro" -Quiet)
        } | ForEach-Object {
            Remove-Item $_.FullName -Force
            Write-Host "[LIMPEZA] Removido: $($_.FullName)" -ForegroundColor DarkYellow
        }
    }
}

$Bundles = @(
    "C:\ProgramData\Autodesk\ApplicationPlugins\SmartHidro.bundle",
    "C:\ProgramData\Autodesk\ApplicationPlugins\BahrHidro.bundle",
    (Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\SmartHidro.bundle"),
    (Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\BahrHidro.bundle")
)
foreach ($b in $Bundles) {
    if (Test-Path $b) {
        Remove-Item $b -Recurse -Force
        Write-Host "[LIMPEZA] Bundle removido: $b" -ForegroundColor DarkYellow
    }
}

# 2. Compila o projeto do Revit
Write-Host "Compilando SmartHidro (Release)..." -ForegroundColor Cyan
dotnet build ".\BahrHidro.Revit\BahrHidro.Revit.csproj" -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Host "[ERRO] Falha na compilacao." -ForegroundColor Red
    exit 1
}

# 3. Copia DLLs para a pasta de Addins do Revit 2026
$DllOrigem = Get-ChildItem -Path ".\BahrHidro.Revit\bin\Release" -Filter "BahrHidro.Revit.dll" -Recurse |
             Sort-Object LastWriteTime -Descending |
             Select-Object -First 1

if (-not $DllOrigem) {
    Write-Host "[ERRO] BahrHidro.Revit.dll nao encontrada." -ForegroundColor Red
    exit 1
}

$PastaAddins2026 = Join-Path $env:APPDATA "Autodesk\Revit\Addins\2026"
$PastaDestino = Join-Path $PastaAddins2026 "SmartHidro"
if (Test-Path $PastaDestino) { Remove-Item $PastaDestino -Recurse -Force }
New-Item -ItemType Directory -Path $PastaDestino -Force | Out-Null
Copy-Item -Path "$($DllOrigem.DirectoryName)\*" -Destination $PastaDestino -Recurse -Force

# 3b. Bibliotecas de fabricante (Familias\<Sistema> - <Fabricante>\*.rvt): garante a copia para o destino do add-in
$FamiliasOrigem = Join-Path $PSScriptRoot "Familias"
if (Test-Path $FamiliasOrigem) {
    $FamiliasDestino = Join-Path $PastaDestino "Familias"
    New-Item -ItemType Directory -Path $FamiliasDestino -Force | Out-Null
    Copy-Item -Path "$FamiliasOrigem\*" -Destination $FamiliasDestino -Recurse -Force
    Write-Host "Familias copiadas para: $FamiliasDestino" -ForegroundColor Gray
} else {
    Write-Host "[AVISO] Pasta 'Familias' nao encontrada na raiz do repositorio; 'Carregar Biblioteca' ficara sem opcoes." -ForegroundColor Yellow
}

# 4. Grava o BahrHidro.addin com caminho em texto puro ([string])
[xml]$XmlAddin = Get-Content -Path ".\BahrHidro.Revit\BahrHidro.addin" -Raw -Encoding UTF8
$CaminhoDll = [string](Join-Path $PastaDestino "BahrHidro.Revit.dll")
foreach ($addIn in @($XmlAddin.RevitAddIns.AddIn)) {
    $addIn.Assembly = $CaminhoDll
}

$AddinDestino = Join-Path $PastaAddins2026 "BahrHidro.addin"
$XmlAddin.Save($AddinDestino)

Write-Host "`n[SUCESSO] SmartHidro instalado no Revit 2026!" -ForegroundColor Green
Write-Host "DLL: $CaminhoDll" -ForegroundColor Gray
