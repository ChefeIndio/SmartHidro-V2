# SmartHidro — Auditoria técnica (v6.1: Ondas 1, 2 e 3)

Data: 30/11/2026 · Base: branch `entrega-v2` (inclui o traçado v5.8) · Testes: 474 passando · **Nada foi executado dentro do Revit.**

## 0. Cobertura e limites desta auditoria (leia antes das tabelas)

Lido com atenção, linha a linha: cálculo hidráulico de água (`HydraulicSegmentCalculator`, `FrictionFactorCalculator`, `HydraulicBranchedFlowCalculator`, `HydraulicNetworkSolver`, `HydraulicNetworkDesigner`, `DimensionamentoGlobal`, `CatalogoAparelhosAguaFria`, `FittingCatalog`), tabelas da NBR 8160 e planejador de caimento (`Nbr8160Tabelas`, `SewerSlopePlanner`), reservatórios (`ReservoirCalculator`, `ReservoirAndPumpingCalculator`), extração (`RevitNetworkExtractor`, trechos de K/peso/diâmetro), tratamento de falhas e transações (`RelatorioOperacao`, `ColetorDeFalhasSmartHidro`, 48 pontos de `Commit`), redimensionamento (`AtualizacaoRedeRevitService`), roteamento Core (v5.8).

Lido por amostragem (sem bug objetivo encontrado; já passaram por auditorias anteriores E1/E2/C3): água quente/solar (`HotWaterThermalSizingCalculator`), tratamento de esgoto (já tem modo NBR 17076:2024 com alerta), pluvial. **Não** auditados em profundidade: XAML e `MainWindow` além dos pontos tocados, isométricos/câmera/tags (existem meio-tom, transparência, cotas de elevação e `ResolverColisoes`), LSF, SINAPI.

Valores normativos foram conferidos com o que conheço das normas; **não tive acesso ao texto das normas** (são pagas). Na web só consegui confirmar que a **NBR 17076:2024 substituiu a NBR 7229:1993 e a NBR 13969:1997** (fonte: trabalho acadêmico no repositório do IFSC). **Não consegui confirmar a situação da NBR 10844** (a página da norma não abriu e os resultados de busca não trouxeram o conteúdo): confira no catálogo da ABNT. Constantes de Fair-Whipple-Hsiao e pressões mínimas por aparelho são as usuais de literatura/adotadas pelo plugin: confirme com a NBR 5626 e com o fabricante. O benchmarking (seção B) vem de conhecimento geral da documentação pública dos produtos, **sem uso dos produtos e sem pesquisa específica sobre eles na web**: trate as comparações como hipóteses de produto, não como engenharia reversa.

O que está **correto** e foi conferido (sem mudança): pesos relativos e vazões do `CatalogoAparelhosAguaFria` (bacia com caixa 0,3; com válvula 32; chuveiro 0,4; pia 0,7; etc.); Q = 0,3·√ΣP; Darcy-Weisbach com Swamee-Jain, laminar e transição contínua; Tabelas 3, 4, 5, 6, 7 e 8 da NBR 8160 e declividades mínimas (2% até DN 75; 1% de DN 100 em diante); planejador de caimento (sentido por BFS a partir da saída, nunca sobe junção).

---

## Tabela A — Bugs e gargalos encontrados

| # | Severidade | Arquivo | Causa raiz | Correção | Situação |
|---|---|---|---|---|---|
| A1 | **Alta** | ~48 pontos em `BahrHidro.Revit/*` (`tx.Commit();`) | Só 2 chamadas verificavam o status devolvido por `Commit()`. Quando o Revit reverte (falha sem resolução, preprocessador), o plugin seguia como se tivesse gravado: contagens, mensagem de sucesso e tags apontando para elementos inexistentes. | Novo `Transaction.ConfirmarOuFalhar()` (`TransacaoExtensions.cs`): faz o Commit e, se não for `Committed`, registra no relatório e lança `OperacaoRevertidaException` com mensagem clara. Aplicado a todas as transações (`tx`/`t`). SubTransactions mantidas. | **Corrigido (Onda 1)** |
| A2 | Média | `Hydraulic/Reservoirs/ReservoirCalculator.cs` | Reserva Técnica de Incêndio era repartida 60/40 junto com o volume potável, deixando parte da RTI na cisterna; o `ReservoirAndPumpingCalculator` já a colocava toda no superior → dois números diferentes para o mesmo projeto. | RTI inteira no superior; só o volume potável é repartido. | **Corrigido (Onda 1)** + 3 testes numéricos |
| A3 | Média | `Reporting/UnifiedExecutiveMemorialDocxGenerator.cs` | O memorial declarava Fair-Whipple-Hsiao e "comprimentos equivalentes", mas o cálculo real é Darcy-Weisbach (Swamee-Jain) e perdas localizadas por ΣK·V²/2g. Documento contradizia o cálculo. | Texto do memorial alinhado ao que o código faz (fórmulas e K usados). | **Corrigido (Onda 1)** |
| A4 | Média | `BahrHidro.UI/MainWindow.xaml.cs:544` | `CriteriosRedeAgua` é criado só com o mínimo geral; `PressaoMinimaPorNo` (suporte já existente no `HydraulicNetworkDesigner`) nunca é preenchido. Chuveiro, aquecedor e válvula de descarga são verificados com o mesmo mínimo de qualquer ponto, embora o memorial fale em 2,0 m.c.a. | Preencher o mínimo por aparelho a partir da classificação do ponto + dado do fabricante. | **Corrigido (Onda 2)**: `PressaoMinimaAparelho` (válvula de descarga 1,5; chuveiro/aquecedor 2,0; demais 1,0 m.c.a.), ligado à UI (caixa "P mín. por aparelho") + 4 testes |
| A5 | Média | `RevitNetworkExtractor.cs:754` | Rugosidade absoluta fixa em 0,001 mm para qualquer material (PPR/CPVC ≈ 0,007; aço galvanizado ≈ 0,15). | Tabela de rugosidade por material do tipo de tubo. | **Corrigido (Onda 2)**: `RugosidadeMaterial` (PVC/CPVC/cobre 0,0015; PPR/PEX 0,007; aço galv. 0,15), usada pelo extrator do Revit + testes |
| A6 | Média | `RevitNetworkExtractor.EstimateFittingK` | Peça não reconhecida recebe K = 0,5 sem aviso; a perda localizada fica oculta no total. | Avisar a peça não reconhecida e permitir K/Leq por família. | **Corrigido (Onda 2)**: aviso no relatório, uma vez por família, quando a peça não tem K conhecido |
| A7 | Baixa | `Hydraulic/Network/HydraulicNetworkCalculator.cs` | Duplicata antiga do `HydraulicNetworkSolver`, usada só pelo console `BahrHidro.Teste`. Risco de divergência. | Remover após migrar `BahrHidro.Teste` para o Solver. | **Corrigido**: classe removida; o console `BahrHidro.Teste` calcula direto com `HydraulicSegmentCalculator` |
| A8 | Média | `SmartHydraulicRoutingEngine.cs` (945 linhas), `SanitarySewerRoutingEngine.cs` (574), `TracadoAutomaticoRevitService.cs` (640) | Roteadores legados em paralelo ao pipeline Extrator → Core → Construtor; sem testes e com regras de comprimento mínimo/conexão próprias. | Migrar para o Core ou isolar como "modo legado" com o mesmo coletor de falhas. | **Parcial**: os 3 motores legados agora também usam `ConfirmarOuFalhar` (A1) e o coletor de falhas; **a migração para o Core NÃO foi feita** (≈2.100 linhas, exige reescrever as regras e validar no Revit) |
| A9 | Baixa | memorial / `Nbr17076Parametros` | O memorial cita NBR 7229/13969 e NBR 10844 enquanto o código já tem parâmetros da NBR 17076. Possível desatualização de referência normativa. | Conferir vigência de cada referência e unificar. | **Parcial**: memorial agora cita a NBR 17076:2024 e o modo legado (confirmado na web); NBR 10844 **não confirmada** |
| A10 | Baixa | ~20 `catch { }` em `BahrHidro.UI` e `FamilyLoader` | Falhas engolidas sem log (a auditoria anterior já removeu o grosso no Revit). | Trocar por `RelatorioOperacao.Registrar`/log de UI. | **Corrigido** nos 17 pontos relevantes (`LogLocal`, grava em %APPDATA%\BahrHidro\Logs); mantidos de propósito os `catch {}` de fechar janela, trazer janela ao primeiro plano e leitura `dynamic` |
| A12 | Média | `RevitNetworkExtractor.RegisterSegment` + `MainWindow` | O "diâmetro original" vinha do parâmetro **nominal** do Revit e era comparado com o diâmetro **interno** dimensionado: trechos apareciam como "alterados" e as verificações de velocidade do diâmetro antigo usavam a medida errada. | Extrator lê `RBS_PIPE_INNER_DIAM_PARAM` (cai para o nominal só se faltar). | **Corrigido (Onda 2)** |
| A11 | Alta | Traçado (v5.8, já entregue) | Pernas curtas, sobreposição de tubos e plano de cota sem folga de descida geravam "direção oposta" e reversão. | Plano ajustado às descidas, pernas mínimas, anti-sobreposição, caixa d'água 3D permanente, relatório correto após nova tentativa. | **Corrigido (v5.8)** |

---

## Tabela B — Benchmarking (melhorias em funções existentes + novos mecanismos)

Formato das melhorias: *Hoje o SmartHidro faz X → o produto de referência faz Y → melhoria Z.*

| # | Tipo | Referência | Hoje → Referência → Melhoria | Ganho para o projetista | Onda |
|---|---|---|---|---|---|
| B1 | [MELHORIA DE EXISTENTE] | AltoQi QiHidrossanitário | Hoje: um único mínimo de pressão para todos os pontos (A4). → Pressão mínima por aparelho (chuveiro, aquecedor, válvula de descarga, máquina) com dado de fabricante. → Preencher `PressaoMinimaPorNo` pela classificação e permitir edição. | Reprova o ponto certo; evita chuveiro "fraco" aprovado. | 2 |
| B2 | [MELHORIA DE EXISTENTE] | QiHidrossanitário / literatura (Fair-Whipple-Hsiao) | Hoje: só Darcy-Weisbach (rugosidade fixa). → Fair-Whipple-Hsiao (PVC: J = 8,69·10⁶·Q^1,75·D^-4,75, kPa/m, Q em L/s, D em mm; cobre/latão com outra constante) e comprimento equivalente de conexões. → Selecionar método por material, rugosidade por material (A5), comparar métodos em teste numérico. | Resultado comparável ao software que o escritório já usa. | 2 |
| B3 | [MELHORIA DE EXISTENTE] | QiBuilder / MagiCAD | Hoje: K por peça pelo nome (A6) e K genérico 0,5. → Perdas por contagem real das peças do trecho, por família/bitola (Leq do fabricante). → Tabela K/Leq por família, aviso de peça desconhecida. | Perda localizada rastreável peça a peça. | 2 |
| B4 | [MELHORIA DE EXISTENTE] | QiHidrossanitário | Hoje: escolhe a menor bitola pela velocidade (2,0 m/s no seletor; 3,0 m/s nos critérios) e sobe bitola no caminho crítico. → Otimiza velocidade × perda de carga × custo por ramal crítico em vários pavimentos. → Busca do menor custo que cumpre pressão e velocidade; relatório do ramal crítico por pavimento. | Menos bitola desnecessária; justificativa por trecho. | 2 |
| B5 | [MELHORIA DE EXISTENTE] | QiBuilder | Hoje: lista de alertas em texto. → Painel de diagnóstico com semáforo e clique que seleciona o `Tubo XX` no Revit. → Tabela de não conformidades (velocidade, pressão, declividade) com "localizar" e sugestão. | Achar e corrigir o trecho em segundos. | 2 |
| B6 | [MELHORIA DE EXISTENTE] | MagiCAD / Stabicad | Hoje: redimensionamento atômico já preserva ligações (`AtualizacaoRedeRevitService`). → Inserção automática de luva/bucha de redução comercial da família do fabricante. → Escolher a peça pela tabela de preferências de roteamento do tipo de tubo e falhar com relatório se não existir. | Redimensionar sem quebrar famílias Amanco/Tigre. | 2 |
| B7 | [MELHORIA DE EXISTENTE] | QiBuilder | Hoje: prumadas alinhadas e coluna exclusiva de válvula de descarga (v5.8). → Validação de continuidade vertical e derivação limpa por pavimento. → Relatório de continuidade das colunas e alinhamento entre pavimentos. | Prumadas sem desvio entre pisos. | 2 |
| B8 | [NOVO MECANISMO] | Stabicad / Linear | Hoje: afastamento entre sistemas só em água quente (offset fixo). → Escalonamento automático de cotas/afastamentos entre água fria, quente e esgoto na mesma parede hidráulica. → Reserva de faixas de cota por sistema no Core e verificação de colisão antes de criar. | Sem cruzamento físico entre tubos. | 3 |
| B9 | [NOVO MECANISMO] | QiBuilder | Quantitativo por vistas/tabelas genéricas. → Lista de materiais exata (metros por DN/sistema, conexões, registros, reduções) do modelo. → Extração do modelo para tabela e planilha, ligada a `Tubo NN`. | Orçamento sem contagem manual. | 3 |
| B10 | [MELHORIA DE EXISTENTE] | MagiCAD | Hoje: isométrico com câmera anti-obstrução e resolvedor de tags (`ResolverColisoes`). → Meio-tom/transparência da arquitetura, cotas de elevação legíveis para obra. → Filtros de vista de arquitetura em meio-tom e cotas de cota automáticas. | Isométrico de obra mais limpo. | 3 |
| B11 | [MELHORIA DE EXISTENTE] | Amanco / Tigre BIM | Hoje: diâmetro nominal da família resolvido na tabela de tamanhos. → Cálculo sempre com diâmetro interno real do produto. → Ler `MEPSize.InnerDiameter` do tipo de tubo no extrator em vez do nominal do catálogo. | Perda de carga fiel ao produto instalado. | 2 |
| B12 | [NOVO MECANISMO] | QiBuilder | Hoje: sem teste de conformidade por pavimento. → Esquema vertical (isométrico esquemático) gerado do Core. → Diagrama de prumadas a partir do `ResultadoMultiPiso`. | Conferência rápida da distribuição vertical. | 3 |

---

## Situação da Tabela B (o que foi feito de fato)

| # | Situação | O que existe agora | O que NÃO foi feito |
|---|---|---|---|
| B1 | **Feito** | `PressaoMinimaAparelho` + caixa "P mín. por aparelho" na UI; diagnóstico "PRES-MIN". | Valores são os adotados pelo plugin (conservadores); não lê dado do fabricante da família. |
| B2 | **Feito** | `FairWhippleHsiao` (plásticos/cobre e aço galvanizado) + seletor "Perda de carga" na UI; `RugosidadeMaterial` para Darcy-Weisbach. Teste numérico: FWH e Darcy concordam em ±25% em PVC DN 25. | Constantes de literatura; conferir com a NBR 5626. Perda localizada segue por K (não por comprimento equivalente). |
| B3 | **Parcial** | Aviso de peça sem K; K por catálogo único. | Tabela K/Leq **por família e bitola do fabricante** não existe. |
| B4 | **Parcial** | `DiagnosticoRede` aponta o ponto crítico, o déficit e a bitola necessária; o dimensionador já sobe bitola no caminho crítico. | Otimização por custo (velocidade × perda × preço) e relatório por pavimento **não** implementados. |
| B5 | **Parcial** | `DiagnosticoRede` (crítico/atenção/info, com sugestão e nome `Tubo NN`) aparece no parecer técnico da aba Água Fria. | **Sem clique que seleciona o `Tubo XX` no Revit** e sem colunas coloridas na grade. |
| B6 | **Já existia** | `ConnectPipesWithElbows` cria redução (`NewTransitionFitting`) e registra no relatório quando a família não permite; redimensionamento atômico já reconecta. | Não escolhe a peça pela tabela de preferências do tipo de tubo além do que o Revit faz. |
| B7 | **Feito (Core)** | `EsquemaVertical.ValidarContinuidade`: coluna vertical, topo/pé encostados, eixos sobrepostos; roda a cada geração multi-pavimento e vai ao log/relatório. | — |
| B8 | **Parcial** | `VerificadorColisoes`: folga entre sistemas e sobreposição colinear, rodando antes de criar os tubos. | **Escalonamento automático de cotas entre sistemas NÃO foi implementado**: só detecta e avisa. Água quente continua com o afastamento fixo de antes. |
| B9 | **Feito (previsão)** | `QuantitativoRede`: metros por sistema/DN, joelhos 90°/45°, tês, reduções, registros; CSV em `%APPDATA%\BahrHidro\Logs` a cada geração. | Não lê o modelo final do Revit (a contagem real pode diferir por peças que o Revit insere). |
| B10 | **Já existia** | Meio-tom/transparência da arquitetura (`DetalhamentoFinoRevitService`, `IsometricoExecutivoVisual`) e cotas de elevação (`NewSpotElevation`). | Nada novo. |
| B11 | **Feito** | Diâmetro original lido do parâmetro **interno** do tubo (A12). | — |
| B12 | **Feito** | `EsquemaVertical.GerarSvg`: pavimentos, ramais, barrilete, colunas (azul compartilhada, vermelha exclusiva), DN e cotas; SVG salvo em `%APPDATA%\BahrHidro\Logs` a cada geração multi-pavimento. | Não é desenho de obra; sem botão na UI para abrir o arquivo (o caminho vai no log). |

## O que foi executado (v6.0 → v6.1)

1. **Onda 1** (v6.0): A1, A2, A3 + traçado v5.8.
2. **Onda 2**: A4, A5, A6, A12, B1, B2, B7, B11; diagnóstico B5 (parcial).
3. **Onda 3**: B8 (só detecção), B9, B12; B6 e B10 já existiam.
4. **Limpezas**: A7 (classe duplicada removida), A10 (17 `catch {}` → `LogLocal`), A9 (parcial).

## O que continua pendente (não escondido)

- **A8**: migrar os 3 roteadores legados (≈2.100 linhas) para o Core.
- **B8**: escalonamento automático de cotas entre sistemas.
- **B3/B4**: K/Leq por família do fabricante e otimização por custo.
- **B5**: seleção do `Tubo XX` no Revit a partir do diagnóstico.
- **NBR 10844**: situação não confirmada.
- **Revit**: nenhuma das mudanças foi executada no Revit; os testes (474) cobrem o Core.


## Atualização final (v6.1) — B5
- Botão "Localizar ponto crítico no Revit" no parecer técnico: seleciona no modelo o "Tubo NN" da ocorrência mais grave (ponto → trecho que chega nele). Seleção por linha da tabela de trechos já existia.
- Continuam pendentes: A8 (migrar 3 roteadores legados para o Core), B8 (escalonamento automático de cotas), B3 (tabela K/Leq por família), B4 (otimização de custo), confirmação da NBR 10844, e validação dentro do Revit (nada foi executado no Revit).
