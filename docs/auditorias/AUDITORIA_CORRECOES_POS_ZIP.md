# Correções após a revisão do `SmartHidro_Revit2026.zip` (2026-11-27)

Base: GitHub `f9ed8a3` + o trabalho local contido no ZIP (11 arquivos de `BahrHidro.Revit` alterados e 2 serviços novos,
ainda não versionados). Validação: `dotnet build -c Release` (0 erros, 0 avisos) e `dotnet test -c Release` (266 testes).
**Não houve execução dentro do Revit.**

## 1. O ZIP enviado não era o pacote instalável
174 entradas, todas **código-fonte**; nenhuma DLL (`BahrHidro.Revit.dll`, `AtualizarSmartHidro.exe` ausentes). Os caminhos usavam
**barra invertida** (gerado pelo PowerShell/Explorer) e o arquivo incluía `*.bak`, `*.user` e um `SmartHidro_Projeto.zip` aninhado.
O pacote correto sai de `empacotar_zip.sh`/`release.yml` (DLLs em `bin/`, `BahrHidro.addin` e `AtualizarSmartHidro.exe`).

## 2. Defeitos corrigidos
| # | Gravidade | Defeito | Correção |
|---|---|---|---|
| 1 | Crítico | `OfficeProfileManager` e `OfficeProfileService` gravavam o **mesmo** `office_profile.json` com esquemas diferentes: Gerar Traçado 3D zerava a aba Configurações e salvar as Configurações apagava o tipo de tubo preferido | Preferências em arquivo próprio (`tracado_preferencias.json`), migração do formato antigo, gravação atômica, 11 testes. Classes movidas para `BahrHidro.Presentation` (sem WPF; mesmo namespace `BahrHidro.UI`) |
| 2 | Alto | **Instalador baixava a release do repositório antigo** (`SmartHidro.Installer/Program.cs:17` = `ChefeIndio/BAHRHIDRO`) antes de usar os binários do pacote | `ChefeIndio/SmartHidro-V2` |
| 3 | Alto | `RevitAutoRouter.GetTemplateOptions` (consulta ao abrir a janela) chamava `ObterOuPrepararPipeType`, que importa tipos de tubo e grava regras de roteamento: **o modelo era alterado ao abrir o plugin** | consulta volta a ser somente leitura; o tipo é preparado ao traçar |
| 4 | Alto | Biblioteca `.rvt` reaberta a cada chamada quando a importação não gerava tipo pronto | no máximo 1 tentativa por documento e biblioteca, com aviso |
| 5 | Médio | A troca do tipo de tubo escolhido pelo usuário só aparecia no log | também vai ao relatório da operação (4 pontos) |
| 6 | Médio | 8 `catch {}` silenciosos no `PipeRoutingProfileService`, 2 no serviço de vistas e 2 no `PipeFittingAutoConnector` | passam a registrar a exceção no relatório e no log |
| 7 | Médio | `GitHubUpdateService` e o texto da UI apontavam para `BAHRHIDRO` | `SmartHidro-V2` (e pastas candidatas) |
| 8 | Médio | `instalar_revit.ps1` instalava em Revit **2024** um binário `net8.0-windows`, que o Revit 2024 não carrega | apenas 2025 e 2026 |
| 9 | Médio | `Floor3DAndRiserContinuityService.CreatePerFloor3DViews` criava vistas novas a cada execução (`(1)`, `(2)`…) | reaproveita a vista do plugin e atualiza a caixa de corte |
| 10 | Baixo | Higiene (regra 4 do `CLAUDE.md`): `*.bak` ×3 e `SmartHidro_Projeto.zip` (927 KB) versionados | removidos do índice; `*.bak` no `.gitignore` |

## 3. Otimizações (comportamento preservado)
- `PrioridadeExibicao`: o JSON de perfis era relido do disco **para cada tipo de tubo**; agora é lido uma vez por consulta.
- `ResolveLevelIdForZ`: uma coleta de níveis **por segmento de prumada**; agora usa os níveis já carregados.
- Abrir a janela deixa de importar tipos/gravar regras e de varrer `Bibliotecas\*.rvt`.

## 4. Não alterado (decisão ou validação pendente)
- **Parede geminada** (`paresEspelhados`, tê bilateral): a ordem das operações está correta (o tê é criado antes de a ligação
  ao aparelho tentar usar o mesmo conector). Os *stubs* terminam 8 cm além do ponto da parede, então **não se ligam** aos
  conectores dos aparelhos; precisa de validação no Revit.
- Motores inalcançáveis, 2 listas de tanques comerciais e Revit 2024/`net48`: ver `docs/DIAGNOSTICO_DUPLICIDADES.md`.
- **Catálogo de joelhos**: ainda não implementado; o `PipeRoutingProfileService` só prepara as Preferências de Roteamento.
- Os arquivos do trabalho local têm fim de linha misto (CRLF antigo + LF dos trechos novos); o `.gitattributes` normaliza no commit.
