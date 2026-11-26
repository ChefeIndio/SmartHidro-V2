# Smart Hidro BIM — Melhorias de engenharia e BIM (E1–E10) + início da migração MVVM

Validação: a solução compila sem erros (somente os dois avisos preexistentes) e `BahrHidro.Tests`
passa com 226 testes (+55 nesta etapa: 40 de engenharia/BIM e 15 do primeiro ViewModel).
**Sem execução no Revit nem da interface WPF** (ambiente Linux): conferir os itens do checklist.

## Engenharia
- **E1 — Água quente (NBR 5626:2020 / NBR 15569)**
  - `SolarNbr15569`: Varmaz ≥ 75% do consumo; Eútil = Varmaz·ρ·cp·ΔT/3600; Eperdas = 15% de Eútil;
    PMDEE = 4,901·(Frτα − 0,0249·FrUL); FCinstal por inclinação/orientação; A = (Eútil + Eperdas)·FCinstal·4,901/(PMDEE·IG).
  - `HotWaterThermalSizingCalculator`: usa esse método; aceita IG local, dados INMETRO do coletor,
    latitude, inclinação e desvio. Sem esses dados, adota referências e **alerta**.
  - `ConsumoAguaQuenteReferencia`: tabela única de consumo a 60 °C para as duas calculadoras
    (antes divergiam: apartamento 60 × 50 L, hotel 60 × 80 L, hospital 125 × 110 L).
  - `PropriedadesAgua.ViscosidadeCinematica(T)`.
  - 26 citações à NBR 7198 (cancelada) trocadas por NBR 5626:2020; carimbos antigos "NBR7198[…]"
    continuam reconhecidos em modelos existentes.
- **E2 — Reservatórios e bombas**: "Escola / Hospital" (120 L) separado em Escola externato (50 L/aluno)
  e Hospital (250 L/leito) — o valor antigo fica obsoleto e adota 250 L com alerta; comprimento
  equivalente das peças informável (alerta quando estimado por %); folga de motor por faixa.
- **E4 — Aparelhos e perdas localizadas**
  - `CatalogoAparelhosAguaFria`: fonte única de pesos (NBR 5626), alturas e classificação por palavras
    inteiras para o traçado, a extração da rede e o planejador de alturas.
  - Extração da rede: K pelo `FittingCatalog` (retenção 2,5; joelho 1,2), tê com K de passagem direta
    ou saída lateral pela geometria (antes as derivações não recebiam a perda do tê); aparelho não
    identificado vai para o relatório.

## BIM / Revit
- **E5 — Caixa sifonada**: ramais ligados aos conectores de entrada da família e saída pelo conector de
  saída; o tubo DN 100 provisório só é criado sem família com conectores, e com aviso.
- **E6 — Traçado de água fria**: projeção no **eixo central** da parede (calibrado pelo lado externo
  da parede) mesmo quando a linha de localização é face ou núcleo; interligação em "L" pela interseção
  das direções reais das paredes; trecho mínimo de 15 cm.
- **E7 — Registros**: somente famílias de registro (nada de "qualquer acessório"); diâmetro ajustado;
  válvula alinhada e centralizada; tubos encurtados até os conectores; ligação só com pontas coincidentes.
- **E8 — Desempenho**: preferências de traçado com saída imediata quando o tipo já tem regras; apenas o
  tipo de tubo da operação é alterado; conexões escolhidas por compatibilidade de material e disciplina;
  busca de famílias no disco uma vez por documento; parâmetros de famílias existentes não sobrescritos;
  "luva" deixou de ser tratada como transição.
- **E9 — Isométricos**: Space sobreposto a Room não gera vista duplicada; caixa de ambiente em vínculo
  rotacionado pelos 8 cantos; cores por **filtros de vista** por tipo de sistema.
- **E10 — Produtividade**: corte só da seleção (quando houver) e com desconto da bolsa; trecho seguinte
  identificado pela geometria; religação direta quando não há regra de luva; troca real para tipo com
  bucha de latão (LR) ou registro no relatório; numeração estável por disciplina preservando Marcas do
  usuário; inversão de luvas desativada.

## MVVM
- Novo projeto `BahrHidro.Presentation` (net8.0, sem WPF): `ObservableObject`, `RelayCommand`,
  `AsyncRelayCommand`, `IDialogService`, `IArquivoService`.
- Aba **Tratamento de Esgoto** migrada para `TratamentoEsgotoViewModel` (16 bindings conferidos por script).
  Lençol freático em branco agora é **erro** (antes virava 4,5 m em silêncio); entradas inválidas são recusadas
  com mensagem.
- CI: os dois workflows passam a executar `dotnet test` antes de compilar o pacote.
- Guia e inventário das demais abas: `docs/MVVM_MIGRACAO.md`.

## Checklist no Revit / interface
1. Aba Tratamento de Esgoto: calcular, exportar o memorial, inserir no 3D e gerar o memorial unificado.
2. Água quente: informar IG, Frτα e FrUL e conferir a área coletora no memorial.
3. Traçado de AF em parede com linha de localização "Face de acabamento: exterior": tubos no eixo da parede.
4. Inserir registro de pressão num chuveiro: válvula alinhada, tubos ligados às duas bocas.
5. Isométricos: conferir os filtros "Smart Hidro - Sistema …" em Visibilidade/Gráficos.
6. Produtividade com alguns tubos selecionados: só eles são cortados.
