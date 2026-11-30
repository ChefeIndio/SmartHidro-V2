# Traçado automático — arquitetura em 3 camadas

| Camada | Onde | Papel |
|---|---|---|
| Extrator | `BahrHidro.Revit/ExtratorCenaRevit.cs` | Revit → `CenaHidraulica` (DTOs em metros: aparelhos, paredes, obstáculos, origem) |
| Cérebro | `BahrHidro.Core/Routing` | `GeradorTracadoAguaFria`, `GeradorTracadoEsgoto`, `ArvoreSteiner`/`GradeHanan`, `PosProcessadorTracado`, `ProjetorParede`, `PlanoCotas` — 100% testável sem Revit |
| Construtor | `BahrHidro.Revit/ConstrutorRedeRevit.cs` | Cria tubos/tês a partir do `PlanoDeTracado`; joelhos/reduções via `PipeFittingAutoConnector` |

`RevitAutoRouter` chama o motor novo quando `UsarMotorCore` é verdadeiro; qualquer falha inesperada cai no motor anterior (registrada no relatório).

## Regras implementadas
- Snapping perpendicular à parede hidráulica; ramais em plano de cota fixo (`TrunkOffsetMeters`), só descidas/subidas verticais.
- Árvore de Steiner (terminal mais distante primeiro, trechos reaproveitados, tês); custo A*/Dijkstra com penalidade de curva, desconto junto à parede, bloqueio de obstáculos.
- Pós-processamento: alinhamento de quase-colineares e remoção de "U".
- Esgoto NBR 8160: DN por UHC, caimento contínuo (cota calculada da saída para as pontas), junções a 45°, aparelhos de banheiro → caixa sifonada → coletor → tubo de queda.
- IA (`ClaudeAutoRoutingClient.SugerirDecisoesAsync`): só ids de parede/agrupamentos; respostas com coordenadas são rejeitadas. O caminho antigo (waypoints 3D) segue existindo na UI e não é recomendado.

## Motores legados (não evoluir; remover após validação)
`SmartHydraulicRoutingEngine`, `SanitarySewerRoutingEngine`, `TracadoAutomaticoRevitService`, `TracadoEsgotoRevitService`.

## Checklist de validação no Revit (não foi possível rodar aqui)
1. Água fria: sala com 3+ aparelhos na mesma parede → um tronco com tês, sem tubos paralelos; sem curvas desnecessárias.
2. Tês criados por `NewTeeFitting` (confira Preferências de Roteamento do tipo de tubo).
3. Prédio girado: tubos alinhados às paredes.
4. Água quente: offset lateral/cota de 15 cm em relação à fria.
5. Esgoto: caixa sifonada inserida (família com "sifonada" no nome) e ligada; coletor com caimento contínuo; avisos de caimento no log.
6. Forçar falha do motor novo e confirmar o fallback ao motor anterior.
7. Conferir o relatório da operação (avisos de conexão pendente).

## Dimensionamento global e aplicação atômica (v4)

- **Nomes**: `NomesTubo` (Core) numera `Tubo 01, 02…` em ordem topológica (reservatório → pontos), preserva marcas já no padrão e renumera vazias/genéricas/duplicadas. O extrator grava o resultado em `ALL_MODEL_MARK` e renomeia os trechos da rede; a aba de Dimensionamento exibe o mesmo rótulo (trecho com vários tubos aparece como `Tubo 03 a 05`).
- **Cálculo**: `DimensionamentoGlobal.Executar` processa a árvore inteira (pesos de jusante → montante, velocidade e pressão mínima em todos os pontos). Ø editado na grade vira diâmetro manual do trecho e a rede toda é recalculada.
- **Comprimento mínimo**: `ComprimentoMinimoTrecho` (0,15 m entre conexões) é aplicado pelo `ConstrutorRedeRevit` via `PosProcessadorTracado.GarantirComprimentoMinimo`.
- **Aplicação no Revit** (`AtualizacaoRedeRevitService`, uma `Transaction`): 1) mapeia nós e remove peças dos nós em que o Ø muda; 2) aplica Ø (ajustado ao tamanho da tabela do tipo de tubo) e marcas e regenera; 3) recria joelhos/tês/reduções com o `PipeFittingAutoConnector` (cada nó em `SubTransaction`); 4) completa tags nas vistas isométricas.

### Checklist de validação no Revit (v4)
1. Detectar rede → conferir `Tubo NN` na Marca dos tubos e na coluna "Tubo / Trecho".
2. Clicar numa linha → o(s) tubo(s) são selecionados e enquadrados.
3. Editar "Ø Editável" de um tubo → rede recalculada; "Dimensionar e Aplicar Tudo" → sem "Line is too short" nas peças Amanco.
4. Ver o relatório de operação para nós que ficaram ligados direto (sem peça).

## Multi-pavimento e Caixa d'Água (v5)

- `GeradorTracadoMultiPiso` (Core, puro): Caixa d'Água → saída (registro de gaveta geral + suspiro) → barrilete → colunas → pavimentos.
- `PontoCaixaAgua`: origem `PontoClicado` (PickPoint), `CaixaExistente` (família de reservatório no nível superior) ou `Automatico` (centro de carga sobre paredes hidráulicas, cota = último piso + 2,60 m).
- `ModoDistribuicaoVertical`: `Automatico` (alinhamento XY ≤ 0,15 m → coluna única, senão ramifica no barrilete), `RamificacaoNoBarrilete`, `ColunaCompartilhadaDerivacao` (Tê + gaveta em cada piso intermediário).
- Válvula de descarga: sempre coluna exclusiva do barrilete, com registro próprio (NBR 5626).
- Todos os trechos ≥ 0,15 m e nomeados `Tubo NN` (ALL_MODEL_MARK) para o dimensionamento global.
- Sem caixa definida e um único pavimento: motor legado de um pavimento (comportamento anterior).

### Checklist de validação no Revit
1. Térreo: Caixa (automática) → Piso 1 sem erros.
2. Sobrado alinhado: coluna única, Tê + gaveta no Piso 2, desce ao Piso 1.
3. Sobrado deslocado: duas colunas logo após a caixa.
4. Sobrado com VD: coluna exclusiva mesmo com banheiros alinhados.
5. Caixa existente, ponto clicado e automático; suspiro no sistema de ventilação.
6. Rodar Dimensionar e Aplicar Tudo após o traçado (nomes Tubo NN preservados).

## Traçado básico (v5.8)

- **Plano de cota do ramal** (`PlanoCotas.AjustarParaPrumadas`): o plano é movido para que cada descida de aparelho seja nula ou ≥ 0,15 m, sem coincidir (±0,08 m) com planos de outras colunas.
- **Pernas mínimas**: 0,15 m entre conexões; 0,10 m na perna que sai do conector do aparelho e nos saltos do barrilete (`ComprimentoMinimoTrecho.ViolacoesComPontaDeAparelho`).
- **Grade de roteamento**: sem linhas de preenchimento uniformes (`PassoPreenchimentoM = 50`); só há cruzamentos onde existem pontos reais, o que elimina desvios e quebras arbitrárias.
- **Pé da coluna** (`AncorarNoTronco`): fica sobre a linha do tronco, afastado dos pés dos aparelhos, para a coluna nunca sobrepor uma perna de aparelho.
- **Colunas de válvula de descarga**: cada uma em plano próprio, do mesmo lado do conector do vaso; o conector de um vaso não pode ser plano de outra coluna; as alimentações partem do lado da origem oposto aos aparelhos.
- **Revit**: a caixa d'água vira um bloco 3D permanente (DirectShape) na saída escolhida, substituído a cada nova geração; tubos que voltam sobre si mesmos não são ligados (evita "modificado para direção oposta"); o relatório deixa de dizer "revertida" quando a nova tentativa tolerante grava.

## v6.2 — barrilete em árvore, prumadas dos dois lados da parede, conexões a ≥ 0,15 m

- **Barrilete** (`RoteadorBarrilete`): árvore de Steiner retilínea na cota do barrilete, da saída da caixa aos topos das colunas; terminais não admitem curva (o tê do topo tem corrida reta), não volta sobre a saída, não raspa em topo de coluna (folga 6 cm).
- **Busca com comprimento mínimo** (`OpcoesRoteamento.TrechoMinimoEntreConexoesM = 0,15`): o estado da busca guarda quanto falta para poder criar outra conexão; junção só onde os braços existentes até a próxima conexão têm ≥ 0,15 m.
- **Prumadas**: aparelhos dos dois lados da mesma parede dividem a linha e o espaçamento; pé de coluna/prumada aceita um 2º ramal alinhado (tê).
- **Válvula de descarga (multi-pavimento)**: coluna no eixo da parede atrás do vaso; candidatos testados em 3D contra os ramais já traçados; perna dentro da parede (preferida) ou à frente.
- **Auditoria** (`AuditorPlanoTracado`) roda antes do construtor e nos testes.
