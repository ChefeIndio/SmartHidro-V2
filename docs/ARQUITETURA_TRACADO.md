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
