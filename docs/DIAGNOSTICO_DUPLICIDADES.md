# Diagnóstico de duplicidades, código morto, acoplamento a WPF e compatibilidade com Revit 2024

Base analisada: `b3069b4` (*Aplica patch pos_teste*), 2026-11-27.
**Nenhum código foi alterado.** Este arquivo é a única mudança da tarefa.

Convenções: "produção" = tudo fora de `BahrHidro.Tests`. "Alcançável" = há caminho a partir de um ponto de entrada
real (XAML, construtor de `MainWindow`, Ribbon/`.addin`). Linhas citadas como `arquivo:linha` valem para a base acima.
A seção 6 descreve o método e os limites da análise.

---

## 0. Resumo dos achados

| # | Severidade | Achado | Seção |
|---|---|---|---|
| 1 | **Crítico** | `OfficeProfileManager` e `OfficeProfileService` gravam **o mesmo arquivo** com esquemas diferentes: usar um apaga os dados do outro (reproduzido) | 1.3 |
| 2 | Alto | Dois cálculos de reservatório com números diferentes alimentam dois memoriais diferentes (HTML/XLSX × DOCX); Hospital 300 × 250 L/dia | 1.2 |
| 3 | Alto | 2.723 linhas de `BahrHidro.Revit` sem acionamento a partir da UI/Ribbon; 22 handlers órfãos; 27 métodos (465 linhas) inalcançáveis em `MainWindow.xaml.cs` | 2 |
| 4 | Alto | Parte das correções anteriores (C6, C11 parte 2, E6, C5 parcial) está em código inalcançável | 2.6 |
| 5 | Médio | `TratamentoEsgotoCalculator` (legado): sem chamador de produção, estado estático, fórmulas divergentes da versão nova e painel XAML órfão | 1.1 |
| 6 | Médio | `GitHubUpdateService` aponta para o repositório antigo `ChefeIndio/BAHRHIDRO` | 3 |
| 7 | Médio | `instalar_revit.ps1` instala em Revit 2024 um binário `net8.0-windows`, que o Revit 2024 não carrega | 4 |
| 8 | Médio | O projeto não compila para `net48`/Revit 2024: Core com 120 erros (76 no código original) | 4 |
| 9 | Baixo | Helpers duplicados, 2 listas de tanques comerciais divergentes, 10 chamadas com valor padrão silencioso | 1.2, 2.5 |

---

## 1. Sobreposição de calculadoras e serviços

### 1.1 `TratamentoEsgotoCalculator` × `SewageTreatmentAndGreaseTrapCalculator`

Arquivos: `BahrHidro.Core/Sanitary/TratamentoEsgotoCalculator.cs` (233 linhas, **legado**) e
`BahrHidro.Core/Hydraulic/SewageTreatment/SewageTreatmentAndGreaseTrapCalculator.cs` (616 linhas, **novo**).

**Quem chama (produção):**

| Classe | Chamadores de produção | Testes |
|---|---|---|
| Legado `TratamentoEsgotoCalculator.Calcular` | **nenhum** | `SumidouroLencolFreaticoTests.cs:77,91,106` |
| Legado — campos estáticos `UltimoResultadoExportacao`/`UltimoInputExportacao` (`:68-69`, preenchidos em `:189-190`) | lidos por `UnifiedExecutiveMemorialDocxGenerator.cs:237-238` | — |
| Novo `SewageTreatmentAndGreaseTrapCalculator.Calculate` | `TratamentoEsgotoViewModel.cs:151` (e, via resultado, `UnifiedExecutiveMemorialDocxGenerator.cs:213-234`, `RevitParametricEquipmentPlacer.cs:75`, `IRevitBimBridge.cs:233`) | `TratamentoIndividualTests`, `Nbr17076Tests` |

Consequência: como ninguém em produção chama `Calcular`, os campos estáticos ficam sempre `null` e o bloco do memorial
`UnifiedExecutiveMemorialDocxGenerator.cs:236-258` (capítulo "NBR 7229 / NBR 13969") **nunca é gerado**. O legado ainda
depende do novo: `TratamentoEsgotoCalculator.cs:108` chama `SewageTreatmentAndGreaseTrapCalculator.TempoDetencaoFiltroAnaerobio`.

**Comparação linha a linha (mesmo modo legado NBR 7229/13969):**

| Item | Legado | Novo | Efeito |
|---|---|---|---|
| Tabela C/Lf por tipologia | `:194-206` (6 padrões) | `:201-211` (7 tipologias) e `Nbr17076Parametros.Tabela1` (24) | 3 cópias da tabela; legado sem Hotel/Fábrica |
| Período de detenção T | `:208-217` | `:217-226` e `Nbr17076Parametros.PeriodoDetencaoTanque` | 3 cópias idênticas (1.500…9.000 L/dia) |
| Taxa de lodo K | `:219-231` (matriz) | `:235-240` (switch) e `Nbr17076Parametros.TaxaAcumulacaoLodo` (**0 usos**) | 3 cópias; a do catálogo nunca é usada |
| Volume do tanque | `:84-85` → `Math.Max(1250, Ceiling(V/250)*250)` | `:246` → `Math.Max(1250, Math.Round(V,0))` | **resultados diferentes** para a mesma entrada |
| Volume do filtro | `:110-111` → arredonda para cima em 250 L | `:271` → `Math.Round` | idem |
| Geometria do tanque | cilíndrica **e** prismática (`:89-104`) | só cilíndrica (`:254-261`) | prismática só no legado |
| Coef. de infiltração Ci | número digitado, padrão 60, piso 10 (`:21,75`) | ensaio de percolação (Tabela A.1) ou perfil de solo 65/40/25/10 (`:285-305`) | critérios diferentes |
| Ø mínimo do sumidouro | 0,90 m (`:76`) | 1,10 m legado / 1,00 m NBR 17076 (`:309-310`) | diverge |
| Arredondamento da altura | 0,1 m (`:121`) | 0,01 m (`:376`) | diverge |
| Verificação do lençol | `:127-148` (duplica a regra) | `:319-324` | mesma fórmula `min(3,20; lençol−1,50−entrada−0,30)` em dois lugares |
| Lençol não informado | aceita e só avisa (`:159-160`) | exige (erro) | comportamento oposto |
| Caixa de gordura | ausente | presente (`:~120-177`) | só no novo |
| Modo NBR 17076, vários tanques, memorial | ausente | presente | só no novo |
| Estado global mutável | `:68-69` | pura | legado não é *thread-safe* |

**Exemplo numérico (5 pessoas, residência padrão médio, 18 °C, limpeza anual):**
tanque: legado **2.000 L** × novo (modo legado) **1.975 L**; filtro: legado **1.250 L** × novo **1.040 L**.

**Painel XAML duplicado.** `MainWindow.xaml` ~L1560-1597 tem um formulário completo (6 entradas: `TxtEsgotoContribuintes`,
`CmbEsgotoPadrao`, `CmbEsgotoIntervaloLimpeza`, `TxtEsgotoTemperatura`, `CmbEsgotoSoloCi`, `TxtEsgotoDiametroSumidouro`) e
um resultado (`TratamentoEsgotoResultadoText`, `:1595`) que **não têm nenhuma referência em código escrito à mão** (as únicas
estão em `obj/*.g.cs`, gerado). O botão desse painel (`BtnCalcularTratamentoEsgoto`, `:1591`) é ligado em código ao
`TratamentoEsgotoViewModel` (`MainWindow.xaml.cs:118`), que lê os campos do **outro** painel (`SewageTreatmentResultText`,
`:1821`). Ou seja, o usuário que preencher o painel antigo não terá os valores usados nem verá o resultado ali.
`CalcularCaixaGordura_Click` (`MainWindow.xaml.cs:2671-2730`, 60 linhas) é uma terceira tabela de caixa de gordura
(CGP 18 L, CGS 31 L…), inalcançável.

### 1.2 `ReservoirCalculator` + `PumpCalculator` × `ReservoirAndPumpingCalculator`

Localização real: `PumpCalculator` está em `BahrHidro.Core/Hydraulic/Network/PumpCalculator.cs` (não em `Reservoirs/`).

**Quem chama (produção):**

| Classe | Chamador | Alimenta |
|---|---|---|
| `ReservoirCalculator.Calculate` (69 linhas) | `MainWindow.xaml.cs:874` (`CalcularCaixa_Click`, `:847`) | `_snapshot.Reservoir` → `ComprehensiveMemorialGenerator` (HTML/XLSX: `:194-199`, `:280-288`, `:407`, `:459`) |
| `ReservoirAndPumpingCalculator.Calculate` (343 linhas) | `MainWindow.xaml.cs:3612` (`CalcularReservatoriosBombas_Click`, `:3572`) | `_lastReservoirResult` → memorial **DOCX** (`UnifiedExecutiveMemorialDocxGenerator.cs:20`) e `PlaceReservoirsIn3D` |
| `PumpCalculator.Calculate` (59 linhas) | `MainWindow.xaml.cs:750` (`RecalcularBomba_Click`) e `:2525` (dentro de método **inalcançável**) | `s.Pump` → `ComprehensiveMemorialGenerator` (`:209-210`) |

Testes: só `ReservoirAndPumpingCalculator` tem teste (`MelhoriasEngenhariaTests.cs`).

**Consumo per capita (L/pessoa·dia):**

| Tipologia | `ReservoirCalculator:41-47` | `ReservoirAndPumpingCalculator:109-117` |
|---|---|---|
| Residência / Unifamiliar | 150 | 150 |
| Apartamento / Multifamiliar | 200 | 200 |
| Escritório | 50 | 50 |
| Hotel | 250 | 250 |
| **Hospital** | **300** | **250** |
| Escola | 50 | 50 (`EscolaExternato`); `EscolaHospital` obsoleto = 250 |

**Outras diferenças:**

| Item | `ReservoirCalculator` | `ReservoirAndPumpingCalculator` |
|---|---|---|
| Reserva de incêndio | somada ao total e **dividida** pelo percentual (`:54,58-59`) | **toda no reservatório superior** (`:125`) |
| Dias de reserva | ≥ 1, sem teto (`:33`) | limitado a 1–5 (`:101`) |
| Volume comercial | não calcula; a UI usa `SugerirCapacidadeComercialCaixa` (`MainWindow.xaml.cs:840`, lista `{310,500,750,1000,1500,2000,2500,3000,5000,10000}`) | `CommercialTankSizes` (`:88-91`, `{500…50000}`) |
| Bomba | não tem | recalque completo: Bresse (`:137`), Hazen-Williams (`:185-186`), AMT geométrica+perdas (`:194`), NPSH (`:197-199`), folga de motor (`:206`) |

**Exemplo (Hospital, 40 leitos, 2 dias, RTI 6.000 L, 40% superior):** antigo — inferior **18.000 L**, superior **12.000 L**;
novo — inferior **12.000 L**, superior **14.000 L**. Para 300 L necessários, a UI sugere 310 L e o Core, 500 L.

**`PumpCalculator` × bomba do `ReservoirAndPumpingCalculator`:** a potência é algebricamente a mesma
(`PumpCalculator:47` = `Q[L/s]·AMT/(75·η)`; `ReservoirAndPumpingCalculator:203` = `1000·Q[m³/s]·AMT/(75·η)`), mas a **AMT é
outra coisa**: no `PumpCalculator` é o déficit de pressão do pior nó (`:44`, pressurizador da rede) e a vazão é a maior
vazão de trecho (`:39`); no outro é o recalque cisterna→superior. O `PumpCalculator` não aplica folga de motor nem seleção
comercial. Rendimento: 0,60 fixo (`:20`) × 35–85% informado (`:202`).

**Valores padrão silenciosos** (contra a regra 2 do `CLAUDE.md`): `CalcularReservatoriosBombas_Click` usa
`ParseResDouble/ParseResInt` com *fallback* (definidos em `MainWindow.xaml.cs:3557,3566`) em 10 chamadas
(`:3600-3611`, ex.: reserva de incêndio inválida vira 6.000 L).

**Seis enums de tipologia para o mesmo conceito:** `PadraoOcupacaoEsgoto`, `BuildingHotWaterTypology`, `BuildingProfile`,
`SewageBuildingTypology`, `BuildingCategory`, `ReservoirBuildingTypology`.

### 1.3 `OfficeProfileManager` × `OfficeProfileService` — **perda de dados**

| | `OfficeProfileManager.cs` (54 linhas) | `OfficeProfileService.cs` (84 linhas) |
|---|---|---|
| Tipo de dados | `OfficeProfileSettings` (7 campos: tipo de tubo/sistema preferidos, cotas, margem, desvio de steel frame, registros automáticos) | `OfficeProfileConfig` (13 campos: nome, 5 alturas, 3 parâmetros de furação LSF, velocidade, pressão, vara de tubo) |
| Arquivo | `%APPDATA%\BahrHidro\office_profile.json` (`:20-24`) | **o mesmo** `office_profile.json` (`:33-43`) |
| Leitura | opções padrão (`:33`) | `PropertyNameCaseInsensitive` (`:27-31`) |
| Erros de gravação | engolidos (`:38,51`) | propagados (`:63-67`) |
| Chamadores | `MainWindow.xaml.cs:1531` e `:1748-1755` (`ExecutarTracado3D_Click`) | `MainWindow.xaml.cs:2009-2120` (aba Configurações) e `RevitLsfFabricationManager.cs:32` |

**Reproduzido** (cópia dos dois arquivos num projeto temporário, `APPDATA` isolado):

1. Salvar as Configurações (Service): `ProfileName='Escritório do Frederico'`, chuveiro 2,00 m, vMax 2,5 m/s, Pmín 2,0 m.c.a.
2. Clicar em **Gerar Traçado 3D** (Manager grava): ao recarregar a aba, `ProfileName` volta ao padrão, chuveiro **2,10**,
   vMax **3,0**, Pmín **1,0**. O arquivo passa a conter só os 7 campos do Manager.
3. O inverso também ocorre: salvar as Configurações apaga `PreferredPipeTypeName` e volta `DefaultTopOffsetMeters` a 2,60.

**Consumo real dos campos de `OfficeProfileConfig`:** só `MaxFuroAlmaPercent`, `FolgaFuroMm` e `DistanciaMinimaGuiaCm` são
usados (`RevitLsfFabricationManager.cs:33-35,98`). As 5 alturas, `PressaoMinimaDinamicaMca`, `ComprimentoVaraTuboM`,
`ProfileName` e `VelocidadeMaximaMs` são apenas gravados e exibidos pela UI (a ocorrência de `VelocidadeMaximaMs` em
`HydraulicNetworkDesigner.cs` é uma propriedade homônima de `CriteriosRedeAgua`, outra classe). As alturas, em
particular, duplicam `CatalogoAparelhosAguaFria` e não têm efeito.

---

## 2. Motores BIM em `BahrHidro.Revit`

### 2.1 O que realmente aciona o quê

- **Ribbon:** um único botão (`BahrHidroApp.cs:27-35` → `MainCommand`). O `.addin` registra só a `Application`.
- **Botões da UI → ponte → motor ativos:**

| Botão/handler (XAML) | `IRevitBimBridge` | Motor |
|---|---|---|
| `ExecutarTracado3D_Click` | `ExecuteAutomaticPipeRouting` | `RevitAutoRouter.ExecuteRouting` (`:172`) → as 5 disciplinas do combo (`ColdWater`, `HotWater`, `SanitarySewer`, `Ventilation`, `StormDrainage`) |
| `DetectarPontosTracado_Click` / carga inicial (`MainWindow.xaml.cs:136,1512,1646`) | `DetectRoutingPointsFromModel`, `GetRoutingTemplateOptions` | `RevitAutoRouter.DetectAllPoints` (`:52`), `GetTemplateOptions` (`:22`) |
| `AdicionarPontoManualDwg_Click` | `PickManualRoutingPoint` | `RevitAutoRouter.PickManualPoint` (`:115`) |
| `DimensionarEsgoto3DRevit_Click` | `CalculateAndApplySewer3D` | `RevitSewer3DProcessor.CalculateAndApplySewer3D` (`:42`) |
| `GerarEsquemaVertical_Click` | `GenerateVerticalRiserSchematic` | `RevitSewer3DProcessor.GenerateVerticalRiserSchematic` (`:352`) |

### 2.2 Status por arquivo

| Arquivo | Linhas | Status | Evidência |
|---|---|---|---|
| `RevitAutoRouter.cs` | 2.482 | **Ativo** | tabela 2.1; método `GetSystemTagFromPipe` (`:2460`) **sem nenhuma referência** |
| `RevitSewer3DProcessor.cs` | 953 | **Ativo** | tabela 2.1 |
| `SmartHydraulicRoutingEngine.cs` | 945 | **Inalcançável** | `GenerateOrthogonalLsfNetwork`/`GenerateColdWaterOnly`/`GenerateHotWaterOnly` só via `RevitBimBridge.cs:693,704,715`, chamados por `ExecutarSequenciaCompletaAfAqEsgoto_Click`, `ExecutarSomenteAguaFria_Click`, `ExecutarSomenteAguaQuente_Click` (`MainWindow.xaml.cs:2394-2430`), **todos órfãos**; `GeneratePressurizedWaterOnly` só por `GenerateWaterSystemCommand` (sem registro) |
| `SanitarySewerRoutingEngine.cs` | 570 | **Inalcançável** | `GenerateSanitaryNetworkOnly` só via `RevitBimBridge.cs:726` ← `ExecutarSomenteEsgoto_Click` (órfão) e `GenerateSanitarySystemCommand` (sem registro); usa 5 helpers públicos de `SmartHydraulicRoutingEngine` (`:35-78`), que só têm esse chamador |
| `TracadoAutomaticoRevitService.cs` | 643 | **Inalcançável** | `GerarTracado3DCallback` só é invocado em `BtnIrTracado3D_Click` (`MainWindow.xaml.cs:291-335`, órfão); `DetectarAguaFriaCallback` **nunca é invocado** (só atribuído em `:62`) |
| `TracadoEsgotoRevitService.cs` | 251 | **Inalcançável** | `GerarTracadoEsgoto3DCallback` só em `GerarTracadoEsgoto3D_Click` (`MainWindow.xaml.cs:4444`, órfão) |

Os dois serviços inalcançáveis ainda são inicializados na partida (`BahrHidroApp.cs:11,13`), criando `ExternalEvent`s que ninguém dispara.

### 2.3 `IExternalCommand` sem registro (nem Ribbon, nem `.addin`, nem `PostCommand`)

`GenerateWaterSystemCommand` (52 linhas), `GenerateSanitarySystemCommand` (52), `QuickVisualAuditCommand`,
`QuickLsfPunchingCommand`, `QuickExecutiveSheetsCommand` (79, juntos), `OpenBahrHidroLogsCommand` (39), `TagTubosCommand` (92):
**0 referências** fora da própria declaração. Somando os motores da seção 2.2: **2.723 linhas** sem acionamento.

### 2.4 Código morto na UI

**22 handlers órfãos** (declarados e sem referência em XAML nem em código), de 135 analisados:
`BtnIrTracado3D_Click`, `BtnCarregarPadraoInicio_Click`, `ExecutarSequenciaCompletaAfAqEsgoto_Click`,
`ExecutarSomenteAguaFria_Click`, `ExecutarSomenteAguaQuente_Click`, `ExecutarSomenteEsgoto_Click`, `AbrirVista3DAguaFria_Click`,
`AbrirVista3DAguaQuente_Click`, `AbrirVista3DEsgoto_Click`, `AbrirVista3DCompleta_Click`, `AbrirSecaoGeral_Click`,
`AbrirMemoriaisCsv_Click`, `BtnIrCaixaGordura_Click`, `BtnIrBomba_Click`, `CalcularCaixaGordura_Click`,
`GerarDocumentacao3DAbnt_Click`, `BtnIrVistas3D_Click`, `NavClash3D_Selected`, `ChkUnifAmbas_Changed`,
`ChkDetFinoTudo_Changed`, `GerarTracadoEsgoto3D_Click` (todos em `MainWindow.xaml.cs`) e `InserirItemCatalogoNoRevit_Click`
(`PipeCatalogWindow.xaml.cs:187`).

**Alcançabilidade por chamadas** (raízes: XAML, construtor, outros `.cs` da UI): dos 158 métodos de `MainWindow.xaml.cs`,
130 são alcançáveis e **27 não são (465 linhas)**. Além dos handlers acima: `AtualizarParecerTecnicoEEncadearAguaFria`
(`:2495-2550`), `ExecutarExportacaoMemoriaisAsync` (`:2572-2626`), `VerificarPressaoEstaticaMaximaVrp` (`:2884-2917`),
`GerarTodosMemoriaisIsoladoNoRevit` (`:2628-2645`), `BuildCurrentEngineeringSnapshot` (`:2552-2565`), `AbrirVistaLiveAsync`
(`:2461-2473`).

### 2.5 Duplicação de helpers privados

`RemoverAcentos` declarado em 6 arquivos de `BahrHidro.Revit` (`RevitAutoRouter`, `RevitBimBridge`, `RevitClashAndSheetGenerator`,
`RevitMultilevelRiserManager`, `RevitNetworkExtractor`, `RevitSpatialCache`), embora `SistemaHidraulicoClassifier.RemoverAcentos`
(Core, público) exista; `Normalize` em 3 arquivos; `GetClosestConnector`, `SetPipeDiameter` e `SetPipeComment` copiados em
`RevitMultilevelRiserManager.cs`; `ResolveNearestLevelId` em `SmartHydraulicRoutingEngine` e `SanitarySewerRoutingEngine`.

### 2.6 Impacto nas entregas anteriores desta conversa

Pela alcançabilidade estática acima:

| Correção anterior | Onde ficou | Situação |
|---|---|---|
| C6 — limpeza segura que preserva aparelhos | `PipeNetworkHelper.PurgePreviousBahrHidroElements` | **sem chamador alcançável**: só `SmartHydraulicRoutingEngine.cs:143` e `SanitarySewerRoutingEngine.cs:64` (ambos inalcançáveis). O `RevitAutoRouter` ativo não limpa a rede anterior |
| C11 parte 2 — ventilação vertical, ramais 2% | `SanitarySewerRoutingEngine`, `SmartHydraulicRoutingEngine` | inalcançável. A ventilação ativa é `RevitAutoRouter.ExecuteVentilationRouting` (`:1131`), **não alterada** |
| E6 — eixo central da parede, canto em L; C5 por nível | `TracadoAutomaticoRevitService` | inalcançável. C5 também foi aplicado em `RevitAutoRouter`, que é ativo |
| C11 parte 1 — caimento por fluxo | `RevitSewer3DProcessor` | **ativo** |
| Traçado limpo (planejador) | `RevitAutoRouter.ExecuteColdWaterRouting` | **ativo** |

---

## 3. Desacoplamento para `BahrHidro.Presentation`

Referências de projeto hoje: `UI → Core, Presentation`; `Revit → Core, Presentation, UI`; `Presentation → Core` (net8.0, sem WPF).

| Arquivo | Dependências de WPF (linha) | Pode ir direto? |
|---|---|---|
| `IRevitBimBridge.cs` (238 linhas) | `:4` `using System.Windows;` e `:215` parâmetro `Window ownerWindow` em 4 membros: `ImportNetworkFromRevit`, `ImportSewerFixturesFromRevit`, `CaptureRoofFromRevit`, `PickManualRoutingPoint`. Nada mais. Os 29 tipos de `BahrHidro.UI` usados nas assinaturas são DTOs **declarados no próprio arquivo**, sem WPF; os outros 5 vêm do Core | **Não sem uma alteração**: trocar `Window` por abstração neutra (ex.: interface `IOwnerWindow` ou `object`) nos 4 membros, em `RevitBimBridge` e na chamada `MainWindow.xaml.cs:1680`. Feito isso, move inteiro |
| `OfficeProfileService.cs` (84 linhas) | **nenhuma** (usa `System`, `System.IO`, `System.Text.Json`) | **Sim, direto.** Manter `namespace BahrHidro.UI` evita tocar os consumidores (UI e Revit já referenciam Presentation) |
| `GitHubUpdateService.cs` (163 linhas) | **nenhuma**; `:117,127` `Process.Start(new ProcessStartInfo…)` é BCL (`System.Diagnostics`), compila em `net8.0` | **Sim, direto** (único chamador: `MainWindow.xaml.cs:2131`) |
| `OfficeProfileManager.cs` (54 linhas; fora do pedido) | nenhuma | **Sim**, junto com o Service |

Observações:

- Mover `OfficeProfileService` e os DTOs da ponte para `Presentation` elimina parte da dependência `Revit → UI` (que permaneceria
  por `MainWindow` e `UiNavigationController`, usados em `MainCommand` e `BahrHidroApp.cs:17`).
- `GitHubUpdateService.cs:26-27` aponta para **`ChefeIndio/BAHRHIDRO`** (API de commits e URL web); `:146-148` procura pastas
  `…\BAHRHIDRO`. O repositório atual é `SmartHidro-V2`: a verificação de atualização consulta o repositório antigo.

---

## 4. Compatibilidade com Revit 2024

**Alvos atuais:**

| Projeto | `TargetFramework` |
|---|---|
| `BahrHidro.Core` | `net8.0;net10.0` |
| `BahrHidro.Presentation` | `net8.0` |
| `BahrHidro.UI` | `net8.0-windows` (WPF) |
| `BahrHidro.Revit` | `net8.0-windows` (WPF); `Nice3point.Revit.Api.RevitAPI`/`RevitAPIUI` **`2026.*`** |
| `BahrHidro.Tests` | `net8.0` |
| `BahrHidro.Teste` | `net10.0` |
| `SmartHidro.Installer` | `net8.0` |

**Conclusão: o projeto compila hoje apenas para `net8.0`**, isto é, Revit 2025/2026. **Nenhum projeto tem alvo `net48`**, que
o Revit 2024 exige (hospeda .NET Framework 4.8). Também só há API 2026 nas referências: a compatibilidade com o Revit 2025 vem
de a plataforma ser .NET 8, **não foi verificada por compilação**.

**Inconsistências de instalação:** `SmartHidro.Installer/Program.cs:18` suporta `{"2025","2026"}`; o texto do workflow
(`release.yml:83`) diz 2025/2026; mas `instalar_revit.ps1:3,65,69` declara e instala em **2024**, 2025 e 2026. Em 2024 um
binário `net8.0-windows` não carrega.

**Medição (cópias temporárias, repositório intocado)** — Core com alvo `net48`, `LangVersion 12`, referências de `System.Net.Http`
e `System.IO.Compression`, `System.Text.Json` e polyfill de `IsExternalInit`:

| Etapa | Erros únicos |
|---|---|
| Sem polyfill | 469 (467 `CS0518 IsExternalInit`) — mascara os demais |
| Com polyfill, sem referências | 2 (`CS1069`: `ZipArchive`, `HttpClient`) — também mascara |
| Com polyfill e referências | **120** |
| Mesma medição no **código original** (ZIP do início) | **76** |

Composição dos 120: `double.IsFinite` 40, `Math.Clamp` 18, `ArgumentNullException.ThrowIfNull` 16, `Encoding.Latin1` 1
(os quatro somam os 75 `CS0117`); `System.Index` (`[^1]`) 36 diagnósticos (18 `CS0518` + 18 `CS0656`); sobrecargas inexistentes
(`Replace`, `Contains`) 5; `await using` em `FileStream` 2; `File.Move(..., overwrite)` 1; outros 1.
Os 44 erros a mais que no original vêm de código novo (os mais afetados: `PlanejadorRamaisAguaFria.cs` 21,
`SewageTreatmentAndGreaseTrapCalculator.cs` 16, ambos entregues nesta conversa). A cadeia para no Core: `Presentation`, `UI`
e `Revit` **não chegam a ser compilados**.

**API do Revit 2024** (pacote `2024.3.60`): existem `ElementId.Value`, `ElementId(long)` (o código usa `.Id.Value` ~119 vezes e
`new ElementId(...)` 31 vezes) e `PlumbingUtils.BreakCurve`. Não foi verificado o restante da superfície da API, e as versões
`2024.0`/`2024.1` podem não ter `ElementId.Value`.

Bloqueios para um alvo `net48`: multi-alvo `net8.0-windows;net48` em UI/Revit; polyfills (`IsExternalInit`, `Index`/`Range`);
trocar ~40 `IsFinite`, 18 `Clamp`, 16 `ThrowIfNull` etc.; pacote `System.Text.Json`; referências de assembly; API 2024 no Revit.

---

## 5. Ordem sugerida de tratamento (nada foi implementado)

1. **Perfil do escritório (crítico):** separar os arquivos ou unificar os esquemas; hoje cada gravação apaga o outro.
2. **Decidir o destino dos motores inalcançáveis** (2.723 linhas) antes de investir neles: religar à UI ou remover. Se a
   limpeza da rede anterior (C6) e a ventilação (C11) forem desejadas, precisam ser trazidas ao `RevitAutoRouter`.
3. **Aposentar o `TratamentoEsgotoCalculator` legado** (e o painel XAML órfão); mover a decisão "7229/13969 × 17076" para o novo.
4. **Unificar o cálculo de reservatórios** em `ReservoirAndPumpingCalculator` e um único pipeline de memorial; decidir Hospital 250 × 300.
5. Mover `IRevitBimBridge` (com abstração de `Window`), `OfficeProfile*` e `GitHubUpdateService` para `Presentation`;
   corrigir a URL do repositório de atualização.
6. **Decisão de produto sobre Revit 2024:** se não for suportado, corrigir `instalar_revit.ps1`; se for, abrir um alvo `net48`.

---

## 6. Método e limites

- **Alcançabilidade:** análise estática por nome. Raízes: nomes citados em `.xaml` e em outros `.cs` da UI, construtor de
  `MainWindow`, `BahrHidroApp` (Ribbon) e `.addin`. Handlers órfãos = zero referências em qualquer `.cs`/`.xaml` fora de `obj/`
  e `bin/`.
- **Limites:** não detecta uso por reflexão, `dynamic` ou por outros add-ins/Dynamo (as classes dos motores são `public`);
  nomes homônimos geram falsos positivos de "uso" (tratados caso a caso); nada foi executado dentro do Revit.
  Por isso "inalcançável" significa "sem acionamento a partir da UI/Ribbon atuais", não "seguro para apagar".
- **Experimentos** (projetos temporários fora do repositório): perfil do escritório (cópia de `OfficeProfileManager.cs` e
  `OfficeProfileService.cs` em console `net8.0`, `XDG_CONFIG_HOME` isolado) e compilação `net48` do Core (original e atual).
- Contagens de linhas, métodos e referências foram extraídas mecanicamente; exemplos numéricos vêm da aritmética das linhas citadas.

---

## 7. Status (2026-11-27)

Corrigidos em `docs/auditorias/AUDITORIA_CORRECOES_POS_ZIP.md`: item 1 (perfil do escritório), URL do `GitHubUpdateService` e do
instalador, `instalar_revit.ps1`, artefatos versionados. Seguem abertos: itens 2 a 5 e 8 da tabela de resumo.
