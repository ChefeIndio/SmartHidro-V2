<#
.SYNOPSIS
    Compila, testa e instala o plugin Smart Hidro (BahrHidro.Revit) para Autodesk Revit 2025 e 2026 (net8.0; o Revit 2024 roda .NET Framework 4.8 e nao carrega este binario).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
Push-Location $repoRoot

try {
    Write-Host "============================================================" -ForegroundColor DarkYellow
    Write-Host "   SMART HIDRO BIM - INSTALADOR LOCAL PARA REVIT" -ForegroundColor DarkYellow
    Write-Host "============================================================" -ForegroundColor DarkYellow

    # 1) Verificar se o Revit.exe está aberto e abortar com aviso claro
    $revitProcesses = Get-Process -Name "Revit" -ErrorAction SilentlyContinue
    if ($revitProcesses) {
        Write-Host ""
        Write-Host "[ERRO] O Autodesk Revit (Revit.exe) está aberto no momento (PID: $($revitProcesses.Id -join ', '))." -ForegroundColor Red
        Write-Host "       Feche todas as janelas do Revit antes de executar a instalação para evitar bloqueio das DLLs." -ForegroundColor Red
        exit 1
    }

    # 2) Executar testes e compilar BahrHidro.Revit em Release
    Write-Host "`n[1/3] Executando testes (dotnet test -c Release)..." -ForegroundColor Cyan
    & dotnet test -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Falha nos testes (dotnet test -c Release). Instalação abortada."
    }

    Write-Host "`n[2/3] Compilando BahrHidro.Revit (Release)..." -ForegroundColor Cyan
    $revitCsproj = Join-Path $repoRoot "BahrHidro.Revit\BahrHidro.Revit.csproj"
    & dotnet build $revitCsproj -c Release -p:UseAppHost=false -p:DebugType=none -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) {
        throw "Falha na compilação do BahrHidro.Revit. Instalação abortada."
    }

    $releaseOutBase = Join-Path $repoRoot "BahrHidro.Revit\bin\Release"
    $buildOutDir = Get-ChildItem -Path $releaseOutBase -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $buildOutDir) {
        throw "Pasta de saída Release não encontrada em: $releaseOutBase"
    }

    $requiredDlls = @(
        "BahrHidro.Revit.dll",
        "BahrHidro.Core.dll",
        "BahrHidro.Presentation.dll",
        "BahrHidro.UI.dll"
    )
    foreach ($dll in $requiredDlls) {
        $dllPath = Join-Path $buildOutDir.FullName $dll
        if (-not (Test-Path $dllPath)) {
            throw "Dependência obrigatória não encontrada na saída do build: $dllPath"
        }
    }

    $addinTemplatePath = Join-Path $repoRoot "BahrHidro.Revit\BahrHidro.addin"
    if (-not (Test-Path $addinTemplatePath)) {
        throw "Arquivo manifesto BahrHidro.addin não encontrado em: $addinTemplatePath"
    }

    # 3) Instalar nas versões do Revit encontradas (2025, 2026)
    Write-Host "`n[3/3] Copiando DLLs e configurando manifesto BahrHidro.addin..." -ForegroundColor Cyan
    $addinsRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins"
    $programFilesAutodesk = Join-Path $env:ProgramFiles "Autodesk"
    $years = @("2025", "2026")
    $installedYears = @()

    foreach ($year in $years) {
        $yearAddinsDir = Join-Path $addinsRoot $year
        $revitProgramDir = Join-Path $programFilesAutodesk "Revit $year"

        if (-not ((Test-Path $yearAddinsDir) -or (Test-Path $revitProgramDir))) {
            continue
        }

        New-Item -ItemType Directory -Path $yearAddinsDir -Force | Out-Null

        # Remove manifesto legado SmartHidro.addin para evitar carregamento duplicado no Revit
        $legacyAddin = Join-Path $yearAddinsDir "SmartHidro.addin"
        if (Test-Path $legacyAddin) {
            Remove-Item $legacyAddin -Force
            Write-Host "  [Revit $year] Removido manifesto anterior conflitante: $legacyAddin" -ForegroundColor Yellow
        }

        $targetPluginDir = Join-Path $yearAddinsDir "BahrHidro"
        if (Test-Path $targetPluginDir) {
            Remove-Item $targetPluginDir -Recurse -Force
        }
        New-Item -ItemType Directory -Path $targetPluginDir -Force | Out-Null

        # Copia todas as DLLs e deps.json do BahrHidro.Revit, ignorando .pdb, .runtimeconfig.json e apphosts
        $filesToCopy = Get-ChildItem -Path $buildOutDir.FullName -File | Where-Object {
            $_.Extension -eq ".dll" -or
            $_.Name -eq "BahrHidro.Revit.deps.json"
        }
        foreach ($file in $filesToCopy) {
            Copy-Item -Path $file.FullName -Destination (Join-Path $targetPluginDir $file.Name) -Force
        }

        # Atualiza o <Assembly> no BahrHidro.addin para apontar para BahrHidro\BahrHidro.Revit.dll
        [xml]$addinXml = Get-Content -Path $addinTemplatePath -Raw -Encoding UTF8
        $installedRevitDll = Join-Path $targetPluginDir "BahrHidro.Revit.dll"
        $addinXml.RevitAddIns.AddIn.Assembly = $installedRevitDll

        $targetAddinPath = Join-Path $yearAddinsDir "BahrHidro.addin"
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        $xmlWriterSettings = New-Object System.Xml.XmlWriterSettings
        $xmlWriterSettings.Indent = $true
        $xmlWriterSettings.Encoding = $utf8NoBom
        $writer = [System.Xml.XmlWriter]::Create($targetAddinPath, $xmlWriterSettings)
        try {
            $addinXml.Save($writer)
        }
        finally {
            $writer.Dispose()
        }

        Write-Host "  [Revit $year] Instalado com sucesso:" -ForegroundColor Green
        Write-Host "    - DLLs     : $targetPluginDir ($($filesToCopy.Count) arquivos)"
        Write-Host "    - Manifesto: $targetAddinPath -> $installedRevitDll"
        $installedYears += $year
    }

    if ($installedYears.Count -eq 0) {
        Write-Host "[AVISO] Nenhuma pasta do Revit (2025 ou 2026) foi encontrada em '$addinsRoot' ou '$programFilesAutodesk'." -ForegroundColor Yellow
        exit 1
    }

    Write-Host "`n✅ Instalação concluída para Revit: $($installedYears -join ', ')." -ForegroundColor Green
}
catch {
    Write-Host "`n[ERRO] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
