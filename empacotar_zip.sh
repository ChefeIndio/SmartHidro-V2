#!/usr/bin/env bash
set -euo pipefail

dotnet test -c Release
dotnet build BahrHidro.Revit/BahrHidro.Revit.csproj -c Release -p:UseAppHost=false -p:DebugType=none -p:DebugSymbols=false -o dist/bin
dotnet publish SmartHidro.Installer/SmartHidro.Installer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:TrimMode=full -p:EnableCompressionInSingleFile=true -p:InvariantGlobalization=true -p:DebugType=none -p:DebugSymbols=false -o dist/exe

rm -rf dist/pacote SmartHidro_Revit2026.zip
mkdir -p dist/pacote/bin

# Copia apenas artefatos de runtime do Revit (exclui .pdb, .runtimeconfig.json, apphosts e .deps.json auxiliares)
cp dist/bin/*.dll dist/pacote/bin/
[ -f dist/bin/BahrHidro.Revit.deps.json ] && cp dist/bin/BahrHidro.Revit.deps.json dist/pacote/bin/
cp BahrHidro.Revit/BahrHidro.addin dist/pacote/
cp dist/exe/AtualizarSmartHidro.exe dist/pacote/

# Garantia obrigatória das DLLs e ausência de artefatos de depuração
for req in BahrHidro.Revit.dll BahrHidro.Core.dll BahrHidro.Presentation.dll BahrHidro.UI.dll; do
    if [ ! -f "dist/pacote/bin/$req" ]; then
        echo "ERRO: Dependência obrigatória ausente: $req" >&2
        exit 1
    fi
done

if find dist/pacote -type f \( -name "*.pdb" -o -name "*.runtimeconfig.json" -o -name "BahrHidro.UI" -o -name "BahrHidro.UI.exe" \) | grep -q .; then
    echo "ERRO: Artefatos de depuração ou executáveis indevidos encontrados em dist/pacote" >&2
    exit 1
fi

python3 - << 'PY'
import os, zipfile
with zipfile.ZipFile("SmartHidro_Revit2026.zip", "w", zipfile.ZIP_DEFLATED) as zf:
    for root, _, files in os.walk("dist/pacote"):
        for file in sorted(files):
            full = os.path.join(root, file)
            zf.write(full, os.path.relpath(full, "dist/pacote").replace(os.sep, "/"))
PY

# SHA-256 do pacote (o AtualizarSmartHidro.exe confere este hash antes de instalar um download)
sha256sum SmartHidro_Revit2026.zip > SmartHidro_Revit2026.zip.sha256

rm -rf dist
echo "✅ Pacote gerado: $(pwd)/SmartHidro_Revit2026.zip"
