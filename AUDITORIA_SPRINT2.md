# Smart Hidro BIM — Sprint 2 (normas) + C9 (identidade) + C13 (transações)

Validação: a solução compila sem erros contra `Nice3point.Revit.Api 2026` (somente os dois avisos
que já existiam), e `BahrHidro.Tests` passa com 152 testes (53 da Sprint 1 + 99 novos). Os valores
esperados dos testes normativos foram tirados das próprias tabelas das normas.
**Não houve execução dentro do Revit**: C9 e C13 alteram transações e gravação de dados no modelo
e precisam de teste em projeto real (ver checklist no fim).

## Correções em relação à auditoria original
Ao conferir as normas, encontrei três imprecisões no relatório de auditoria:
- **NBR 8160, Tabela 7**: DN 100 e DN 150 **não admitem** 0,5% (traço na norma). Os limites são
  DN 100: 180/216/250 UHC e DN 150: 700/840/1.000 UHC para 1/2/4%; DN 200: 1.400/1.600/1.920/2.300
  para 0,5/1/2/4%. O trecho sugerido na auditoria estava deslocado uma coluna.
- **NBR 8160, Tabela 6**: só tem duas colunas (até 3 pavimentos e mais de 3 pavimentos); não há
  limite "por pavimento".
- **NBR 10844, Porto Alegre**: 146 mm/h para TR = 5 anos (não 156, valor da ficha de fabricante
  citada na auditoria).

## C1 — Índices pluviométricos (NBR 10844:1989)
- `RainwaterRegionCatalog`: as 98 localidades da Tabela 5 com as três colunas (TR 1, 5 e 25 anos),
  período efetivamente observado quando entre parênteses (nota b) e lacunas ("–") como nulo.
  Removidos os fatores fixos 0,72/1,32. `AdjustIntensityForReturnPeriod` ficou `[Obsolete]`.
- `RainwaterView`: preenche a intensidade pela coluna da tabela; sem dado tabelado, libera o campo e
  exige intensidade local (5.1.1).
- `RainwaterInput.IntensityMmPerHour` padrão: 126 mm/h (TR 5 anos de Ponta Grossa; antes 148 = TR 25).
- `RainwaterCalculator`: coeficiente da Tabela 1 (curva a menos de 4 m da saída) aplicado à calha;
  condutores horizontais com lâmina de 2/3 D (5.7.2), validados contra a Tabela 4.

## C10 — Esgoto (NBR 8160:1999)
- Novo `Nbr8160Tabelas`: Tabelas 1 a 8, caixas sifonadas (5.1.1.2), declividades, terminal de
  ventilação e classificador de aparelhos por palavras inteiras. Excesso de tabela gera
  `NormativeLimitException` em vez de DN arbitrário.
- Religados à fonte única: `SewerCalculator` (aceita UHC fracionária), `SewerFixtureCatalog`
  (mictório com válvula 6 UHC/DN 75), `RevitSewer3DProcessor` (TQ pela coluna de pavimentos;
  ventilação pelas Tabelas 8 e 2; trechos acima da tabela sinalizados), `SanitarySewerRoutingEngine`
  (21 UHC não vira mais DN 150), `RevitAutoRouter` (UHC pela Tabela 3; torneira externa = 0 UHC;
  verificação de capacidade da caixa sifonada) e `RevitBimBridge.MapearAparelhoEsgoto`.
- `RevitSewer3DProcessor`: ventilação não recebe mais o rebaixamento físico aplicado aos ramais.

## C3 — Tratamento individual (NBR 7229/13969, modo legado)
- Filtro anaeróbio com T da **Tabela 4 da NBR 13969** (vazão × temperatura < 15 / 15–25 / > 25 °C).
  Sem temperatura informada, adota a coluna mais desfavorável e avisa.
- Leito do filtro de 1,20 m **incluindo** o fundo falso; H = h + h1 + h2.
- Caixa de gordura especial: altura molhada 0,60 m, septo 0,40 m, V = 2N + 20 com N = pessoas
  servidas; obrigatória para cozinha comercial (novos parâmetros opcionais).
- Ci pelo ensaio de percolação (Tabela A.1, interpolada) quando informado; sem ensaio, alerta.
- Distância de 1,50 m entre paredes de sumidouros (5.3.1.5).
- `NormaTratamentoIndividual`: o modo NBR 17076:2024 está **bloqueado** com mensagem explícita até
  os parâmetros da norma serem cadastrados a partir do texto oficial. Todo memorial avisa que a
  NBR 17076:2024 substituiu as normas anteriores.

## C12 — Água fria (NBR 5626:2020)
- Novo `HydraulicNetworkDesigner`: dimensiona por velocidade e depois aumenta bitolas no caminho
  crítico até a pressão dinâmica mínima ser atendida em todos os pontos (padrão 1,0 m.c.a.;
  mínimo por nó para aparelhos com exigência do fabricante). Verifica pressão estática ≤ 40 m.c.a.
  (alerta de VRP) e declara não conformidade quando é preciso pressurizar.
- `MainWindow`: seletor de material (o catálogo não é mais misturado), campo de pressão mínima e
  parecer técnico com o ponto crítico e os alertas.

## C9 — Identidade em Extensible Storage
- Novo `SmartHidroStorage` (schema `50be976c-…`, VendorId `BAHR`, igual ao `.addin`).
  `GravarIdentidade` grava storage + comentário; `GravarAnotacao` acrescenta carimbos preservando a
  identidade; `LerIdentidade` lê o storage com fallback para o comentário (modelos antigos).
- Escritas de identidade: `RevitAutoRouter`, `RevitMultilevelRiserManager`, `SmartHydraulicRoutingEngine`,
  `SanitarySewerRoutingEngine`. Anotações: `RevitSewer3DProcessor`, `HydraulicPhysicsVerifier`,
  `ExecutiveDetailingGenerator`, `ProdutividadeBimRevitService` (que agora preserva comentários do usuário).
- 17 leituras trocadas por `LerIdentidade`. Mantidas no comentário visível as duas que procuram
  carimbos de verificação (`LsfPanelElevationGenerator:309`, `RevitAdvanced3DAuditProcessor:228`).

## C13 — Transações e falhas
- Novo `RelatorioOperacao`: escopo por operação, registro de exceções com arquivo/método/linha,
  agrupamento de repetições, resumo ao usuário com opção de selecionar os elementos envolvidos e
  log em `%APPDATA%\BahrHidro\Logs\smarthidro-AAAAMMDD.log`.
- Novo `ColetorDeFalhasSmartHidro` + `SmartHidroTransacoes.Criar`: as 40 transações do add-in agora
  registram avisos (sem diálogo modal), resolvem erros que têm resolução padrão e revertem — com
  registro — os que não têm.
- 123 `catch {}` vazios passaram a registrar a falha. Mantidos deliberadamente: varredura de pastas
  do `FamilyLoader`, ícones do ribbon, `SetForegroundWindow` e os cancelamentos pelo usuário.
- Os seis handlers de ExternalEvent e o `RevitExternalEventRunner` exibem o relatório ao final.
  O runner trata `Raise()` recusado (antes a Task nunca concluía) com marca de cancelamento.

## Mudanças de comportamento a observar no Revit
- **Avisos do Revit não abrem mais diálogos modais** durante as rotinas do plugin: aparecem no
  relatório final. Erros com resolução padrão (geralmente "excluir elemento") são resolvidos
  automaticamente e listados.
- Esgoto: cargas acima das tabelas agora são sinalizadas; antes recebiam silenciosamente DN 200.
- Água fria: o resultado pode ter bitolas **maiores** do que antes (pressão verificada).

## Checklist de validação no Revit
1. Traçar AF em um banheiro e conferir que não aparecem diálogos de aviso no meio da rotina, mas sim
   o relatório final, e que "Selecionar elementos" funciona.
2. Rodar a numeração de colunas e, em seguida, o dimensionamento de esgoto: a ventilação deve
   continuar reconhecida (identidade preservada no storage).
3. Abrir um modelo antigo (sem storage) e executar a limpeza de traçado: os tubos devem ser
   reconhecidos pelo comentário legado.
4. Dimensionar uma rede de AF com reservatório baixo e conferir o parecer de pressões.
5. Esgoto 3D em prédio de 4+ pavimentos: conferir o DN dos tubos de queda pela coluna "> 3 pavimentos".

## Pendências conhecidas
- NBR 17076:2024: falta cadastrar os parâmetros (preciso do texto oficial da norma).
- C11 (caimento aplicado movendo a ponta do tubo, ventilação horizontal sob o piso) continua aberto.
- Condutores verticais pluviais ainda usam a equação aproximada; o ideal é digitalizar os ábacos da Figura 3.
