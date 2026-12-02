# AGENTS.md — Regras do Projeto SmartHidro BIM (BahrHidro)

Este arquivo define a arquitetura, normas técnicas, restrições críticas e critérios obrigatórios de validação para qualquer agente ou desenvolvedor atuando neste repositório.

## 1. Arquitetura do Projeto

- **`BahrHidro.Core`**: Regras de cálculo hidráulico, térmico, sanitário, pluvial e de tratamento de esgoto, tabelas normativas, catálogo de tubulações e geração de memoriais/planilhas. Sem dependência de WPF ou Revit API.
- **`BahrHidro.Presentation`**: Camada MVVM (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`, ViewModels e interfaces de serviço como `IDialogService` e `IArquivoService`) em **`net8.0` puro, SEM dependência de WPF**. Deve permanecer 100% testável no CI.
- **`BahrHidro.Revit`**: Add-in para Autodesk Revit (`net8.0-windows`, `Nice3point.Revit.Api.*` 2026), implementação de `IRevitBimBridge`, traçado automático, extração de rede e detalhamento 3D.
- **`BahrHidro.UI`**: Interface WPF (`MainWindow`, janelas auxiliares e implementações WPF dos serviços como `DialogServiceWpf`).
- **`BahrHidro.Tests`**: Suíte oficial de testes automatizados (xUnit em `net8.0`).
- **`SmartHidro.Installer`**: Instalador/atualizador (`AtualizarSmartHidro.exe`) e scripts de empacotamento/instalação (`empacotar_zip.sh`, `instalar_revit.ps1`).

## 2. Normas Técnicas Aplicáveis

Utilizar sempre as versões vigentes adotadas pelo projeto:
- **ABNT NBR 5626:2020** — Sistemas prediais de água fria e água quente.
- **ABNT NBR 8160** — Sistemas prediais de esgoto sanitário.
- **ABNT NBR 10844** — Instalações prediais de águas pluviais.
- **ABNT NBR 15569** — Sistema de aquecimento solar de água em circuito direto.
- **ABNT NBR 17076** — Projeto de sistema de tratamento de esgoto de menor porte.

**Regra sobre a NBR 7198:** Não usar `NBR 7198` (cancelada) em textos exibidos ao usuário, memoriais ou novas mensagens; preservar apenas expressões/regex de leitura para compatibilidade com carimbos antigos já existentes em modelos Revit.

## 3. Restrições Críticas

1. **Licenciamento e RSA:** Nunca alterar `BahrHidro.UI/LicenseService.cs`, `LicenseActivationWindow` ou a lógica criptográfica RSA de licenciamento sem solicitação explícita.
2. **Validação de entradas na UI/ViewModels:** Nunca assumir valores padrão silenciosos quando campos numéricos na interface estiverem em branco ou inválidos; validar explicitamente e exibir mensagem de erro clara ao usuário.
3. **Thread principal do Revit:** Nunca chamar a API do Revit fora da thread principal (`ExternalEvent`). Toda ação disparada a partir da UI ou fluxo assíncrono deve passar pelo `RevitExternalEventRunner`.
4. **Higiene de versionamento:** Nunca versionar artefatos de build (`bin/`, `obj/`, `.vs/`), arquivos locais de usuário (`*.user`, `*.pubxml.user`), pacotes (`*.zip`, `*.patch`, `*.bundle`) ou chaves privadas (`*.pem`, `bahrhidro_chave_mestra/`).
5. **Empacotamento Release:** O pacote de distribuição para o Revit deve incluir `BahrHidro.Presentation.dll` e todas as DLLs de https://gemini.google.com/notebooks/createruntime de `BahrHidro.Revit`, excluindo arquivos `.pdb`, `.runtimeconfig.json` e apphosts (`BahrHidro.UI` / `BahrHidro.UI.exe`).

## 4. Validação Obrigatória

Antes de concluir qualquer tarefa, executar obrigatoriamente na raiz da solução e garantir que tudo passe sem erros:

```powershell
dotnet build -c Release
dotnet test -c Release
```
