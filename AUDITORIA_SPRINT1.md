# Smart Hidro BIM — Sprint 1 da auditoria (correções críticas)

Escopo: itens C2, C4, C5, C6, C7 e C8 da auditoria técnica. Nenhuma assinatura pública foi
removida; os novos parâmetros têm valor padrão, então chamadas existentes continuam compilando.

Validação feita: a solução inteira (`BahrHidro.slnx`) compila sem erros contra
`Nice3point.Revit.Api 2026`, e o novo projeto `BahrHidro.Tests` (xUnit) passa com 53 testes.
**Não houve execução dentro do Revit**: as rotinas que dependem da API (C4, C5, C6 e C7 na
parte gráfica) precisam de teste em um modelo real antes de liberar a versão.

## C2 — Sumidouro dentro do lençol freático
- `SewageTreatmentAndGreaseTrapCalculator.Calculate`: removidos `Math.Max(2.0, lençol)` e o
  `Clamp(…, 1.00, …)`. A altura útil disponível agora é
  `lençol − 1,50 (folga) − entrada − 0,30 (brita)`, arredondada ao milímetro. Abaixo de 1,00 m o
  sumidouro é declarado **inviável** (`SumidouroViavel = false`, 0 unidades) e o memorial orienta
  outra disposição final. Lençol ausente, zero ou negativo gera erro explícito.
- A contagem de unidades usa a profundidade já arredondada para baixo, garantindo que a área de
  infiltração oferecida nunca fique abaixo da exigida.
- Novos opcionais: `SewageTreatmentInput.InletDepthMeters` (padrão 0,60 m) e
  `SewageTreatmentResult.SumidouroViavel` (padrão `true`).
- `TratamentoEsgotoCalculator`: aceita `ProfundidadeLencolFreaticoM` e `CotaEntradaSumidouroM`;
  subdivide ou declara inviável; avisa quando o lençol não foi informado.
- Consumidores atualizados: memorial `.docx` (`UnifiedExecutiveMemorialDocxGenerator`) e
  `RevitParametricEquipmentPlacer` (não modela mais sumidouro de profundidade zero).

## C4 — Altura dos pontos de água fria somada duas vezes
- `RevitAutoRouter.CollectFromDocumentElements`: `BaseZ` passa a ser **sempre** a cota do piso do
  pavimento do aparelho (também em vínculos, com a transformação aplicada) e
  `PointHeightMeters` a altura real do conector acima desse piso. Antes, com conector, a cota do
  conector era somada à altura padrão (chuveiro a 4,20 m).
- O esgoto, que já usava `BaseZ` como piso, passa a receber o valor correto também com conectores.

## C5 — Pavimento errado em vistas 3D
- Novo `RevitLevelResolver` (`RevitHydraulicResolvers.cs`): nível pelo próprio elemento
  (`LevelId` → parâmetros de nível → hospedeiro → nível imediatamente abaixo do ponto).
- `TracadoAutomaticoRevitService.ExecutarGeracaoTracado3D`: agrupa os aparelhos por pavimento e
  traça cada um no seu nível, numa única transação; o resumo informa os pavimentos atendidos.
- `RevitAutoRouter.ExecuteColdWaterRouting` (e, por consequência, o traçado de água quente):
  tronco e registro referenciados ao piso real dos pontos; pontos em pavimentos diferentes geram
  erro explícito.
- `ProdutividadeBimRevitService` (gerar ramais por ambiente): nível do aparelho, não da vista.

## C6 — Limpeza do traçado anterior apagava aparelhos
- `PipeNetworkHelper.PurgePreviousBahrHidroElements`: só apaga tubos marcados e
  conexões/acessórios (`OST_PipeFitting`/`OST_PipeAccessory`) que não estejam ligados a nenhum
  tubo do usuário. Aparelhos sanitários e equipamentos **nunca** são apagados. A contagem
  devolvida agora é real (antes retornava a quantidade mesmo quando a exclusão falhava).

## C7 — Isométricos sem tags e destruição de vistas em pranchas
- Novo `IsometricCameraMath` (Core, testável): par forward/up ortonormal. O par antigo formava
  74,7°; o construtor `ViewOrientation3D` lançava `ArgumentsInconsistentException`, engolida por
  `catch {}`, e a vista nunca era travada.
- `IsometricoExecutivoService`: vistas de mesmo nome são **reaproveitadas** (destrava, reorienta,
  trava); vistas obsoletas só são removidas se não estiverem em pranchas; o resumo informa vistas
  novas/atualizadas, tags inseridas, vistas não travadas, ausência de família de etiqueta de tubo
  e ambientes além do limite de 15.

## C8 — Classificação de sistemas por substring
- Novo `SistemaHidraulicoClassifier` (Core): classificação por palavras inteiras, com prioridade
  definida (ventilação vence "sanit", pluvial vence "drain"). Disciplina desconhecida retorna
  `Indefinida` em vez de virar água fria.
- Novo `RevitSystemResolver`: usa primeiro `MEPSystemClassification`/`PipeSystemType`; o nome é
  só fallback.
- Aplicado em: prefixo de colunas (`ProdutividadeBimPlanner`), cores ABNT
  (`DetalhamentoFinoPlanner`, isométricos, detalhamento fino), extração da rede
  (`RevitNetworkExtractor.IsColdWaterPipe`) e detecção de água fria
  (`TracadoAutomaticoRevitService`, que agora informa os tubos não classificados).

## Pendências conhecidas (fora deste escopo)
- `BahrHidro.Teste/Program.cs` já falhava antes destas alterações (o teste espera exceção na zona
  de transição de Reynolds, mas o cálculo atual interpola). Recomenda-se migrar esses casos para
  `BahrHidro.Tests`.
- A tela de tratamento de esgoto ainda usa 4,5 m como valor padrão quando o campo de lençol fica
  vazio (`ParseSewageDouble(…, 4.5)`); o ideal é exigir o dado.
- A identificação por *Comentários* continua (será substituída por Extensible Storage no C9).
