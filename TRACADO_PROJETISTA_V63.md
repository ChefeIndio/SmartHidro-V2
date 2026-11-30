# Traçado "nível projetista" — pesquisa, diagnóstico e o que mudou (v6.3)

## 1. Regras de obra extraídas da pesquisa

Fontes consultadas: manual técnico Tigre (água fria — instalações embutidas e transposição de elementos da obra), material didático sobre NBR 8160 (eduCAPES), caderno de instalação de hidrossanitário (UFF) e as alturas que o próprio usuário especificou. **As alturas abaixo são as usuais de projeto executivo; não foram conferidas no texto da NBR 5626.**

**Água fria/quente**
- Tubulação embutida corre DENTRO da parede; o aparelho recebe um *ponto de utilização* na face da parede (joelho com bucha), e a ligação até a louça é por flexível (lavatório, bacia com caixa acoplada, pia).
- Alturas usuais dos pontos: bacia c/ caixa acoplada ~0,30 m; lavatório ~0,60 m; ducha higiênica ~0,50 m; tanque ~1,00 m; pia ~1,10 m; válvula de descarga ~1,10 m; chuveiro ~2,10–2,20 m.
- Registro de gaveta na entrada do ambiente, à altura de operação (~1,80 m); registro de pressão do chuveiro na vertical do chuveiro (~1,10 m).
- Transposição de portas e janelas: desvio **retilíneo**, sem formar sifão (Tigre); na prática a descida passa ao lado do vão e o ramal passa pelo forro, acima da verga.
- Aparelhos geminados (um de cada lado da parede) saem da **mesma prumada** com tê passante.
- Válvula de descarga: coluna exclusiva; bacia com caixa acoplada pode dividir o ramal.

**Esgoto (NBR 8160)**
- Caixa sifonada recebe lavatório, chuveiro/ralo e bidê; saída ≥ DN 75 (o material consultado cita "orifício de saída ≥ 75 mm").
- Bacia sanitária DN 100, ligada ao tubo de queda/subcoletor (o material consultado não traz explicitamente a proibição de passar pela caixa sifonada; é a prática de projeto).
- Mudança de direção horizontal com peças ≤ 45°; horizontal → vertical ≤ 90°.
- Declividade mínima: 2% até DN 75; 1% a partir de DN 100 (máx. 5%); ventilação com aclive ≥ 1%.
- Distância máxima desconector → tubo ventilador: DN 40 → 1,00 m; DN 50 → 1,20 m; DN 75 → 1,80 m; DN 100 → 2,40 m.

## 2. Diagnóstico — o que estava "robótico" (com as imagens do usuário)

| Sintoma na imagem | Causa no código | Situação |
|---|---|---|
| Dois tubos verticais lado a lado por par de aparelhos geminados (vasos, cubas, chuveiros) | `AlinharPrumadas` dava a cada aparelho a sua prumada, a 0,15 m da do vizinho do outro lado | **Corrigido**: par geminado (±0,10 m) divide a prumada, tê passante no nível do ponto |
| Joelhos "sobrando" no pé de cada descida e ponta horizontal solta no ambiente | O 2º aparelho "deslizava" à frente da parede, no nível do ponto, até a prumada deslocada (2 joelhos a mais) | **Corrigido**: o ponto sai **perpendicular** da parede, direto na prumada |
| Tubo terminando no ar, longe da parede | Sem conector de água (família arquitetônica), o ponto era o de inserção da família (meio da bacia) | **Corrigido**: a mais de 0,30 m da parede, o ponto vira *ponto de espera* na face (meia espessura + 2 cm) |
| Ponta encostada no aparelho mas "sem ligação" | Ligação direta com o conector da família apontando para baixo/cima (ângulo) — o Revit invalida | **Corrigido**: só liga se o tubo chega de frente; senão deixa ponto de espera e explica no log |
| Prumada/coluna descendo pelo vão de janela/porta | Portas e janelas só entravam como obstáculo com a opção de steel frame ligada; colunas e prumadas não as consideravam | **Corrigido**: vãos sempre entram; prumada, coluna compartilhada e coluna de descarga desviam ao longo da parede |
| Água quente 15 cm à frente da parede ("flutuando") | `OffsetLateralM = 0,15` para AQ | **Corrigido**: 5 cm (dentro da parede de 12 cm); separação AF × AQ pelas cotas (±0,15 m) e pelos conectores |
| Registro de gaveta no topo da coluna, no entreforro | Posição fixa abaixo do barrilete | **Corrigido**: 1,80 m do piso quando a coluna passa por essa altura |
| Esgoto: vaso na caixa sifonada, 90° na horizontal, contracaimento | — | **Já atendia** (testes existentes: vaso DN 100 fora da CS, curvas a 45°, caimento contínuo por DN) |

## 3. Alterações por arquivo

- `BahrHidro.Core/Routing/GeradorTracadoAguaFria.cs` — pares geminados (`Term.Par`, `Lider`, `Exclusivo`), ponto perpendicular (`PontoNaParede`), ponto de espera na face, `DesviarDeVaos`, `CotaDoPlano` antes das prumadas.
- `BahrHidro.Core/Routing/RoteadorOrtogonal.cs` — terminais exclusivos (pé que já tem 3 tubos: não se atravessa nem recebe 2º ramal).
- `BahrHidro.Core/Routing/GeradorTracadoMultiPiso.cs` — colunas fora de vãos (`NoVao`), registro de gaveta a 1,80 m.
- `BahrHidro.Revit/ExtratorCenaRevit.cs` — portas/janelas sempre como obstáculo.
- `BahrHidro.Revit/RevitAutoRouter.cs` — ligação ao aparelho só "de frente"; avisos de ponto de espera; AQ a 5 cm.
- `BahrHidro.Tests/TracadoProjetistaV63Tests.cs` — plantas das imagens do usuário, pia sob janela, porta na parede do ramal, cozinha + área de serviço, AF × AQ, registro a 1,80 m.

## 4. O que ainda não foi feito (honesto)

- **Chuveiro com ramal baixo e água vindo de cima:** a coluna desce até o plano do ramal (ex.: 0,60 m) e a prumada do chuveiro sobe de volta a 2,10 m. O projetista faria o ramal pelo forro (opção "Por cima (Entreforro)" no plugin, com altura ~2,40 m) ou derivaria do chuveiro direto da coluna. Recomenda-se usar o ramal pelo forro quando a água vem da caixa.
- **Registro de pressão a 1,10 m com ramal pelo forro:** o tubo do chuveiro não passa por 1,10 m (desce de 2,40 m a 2,10 m); o desenho de obra (desce ao registro e sobe ao chuveiro) não é gerado.
- **AF × AQ no Revit:** são duas operações separadas; o Core não confere a AQ contra a AF já criada no modelo (o teste confere as duas geradas juntas).
- **Ramal que precisa passar uma porta no mesmo plano:** o roteador desvia pelo plano ou avisa "sem caminho"; não sobe sozinho para o forro acima da verga.
- **Nada validado dentro do Revit 2026.**

## v6.4 — padrão da prancha do usuário (Residência Unifamiliar, folhas 1 a 6)

Lido nas pranchas (cortes e isométricos I.S.1/I.S.2, cozinha, lavanderia, área técnica):

| Regra da prancha | Como ficou no plugin |
|---|---|
| Banheiro: ramal **baixo** (~0,29–0,32 m) dentro da parede hidráulica; pontos sobem/descem dele (LV 0,60; VS 0,20; DH 0,50; misturador 1,10 → CH 2,10) | Ambiente com chuveiro/bacia/ducha: plano do ramal a 0,30 m (`AlturaRamalBanheiroM`) |
| Uma descida do forro por ambiente (AF ø32 / AQ ø28), perto do lavatório | Cada ambiente (aparelhos encadeados a < 1,80 m) tem a sua coluna a partir do barrilete (`DescidaPorAmbiente`) |
| RG 3/4" do banheiro na descida, logo acima do ramal (sob o lavatório) | Registro de gaveta do banheiro = ramal + 0,15 m |
| Cozinha/lavanderia: descida do forro até a altura dos pontos; RG alto (~1,80 m) na descida | Ambiente só com pontos altos: ramal na altura deles (descidas 0 ou ≥ 0,15 m); registro a 1,80 m |
| Banheiros geminados: uma linha AF e uma AQ na parede comum, pontos dos dois lados | Pares geminados acima/abaixo do ramal dividem a prumada (tê passante); no plano do ramal, um tê para cada, simétricos (±7,5 cm) |
| AQ paralela à AF, ~3 cm acima, na mesma parede | AQ a +5 cm na cota e 5 cm para o lado do ambiente, dentro da parede |
| Esgoto: CS 150×150×50; ralo e lavatório na CS; vaso ø100 direto ao subcoletor; junções a 45°; i = 2% (≤ 75) e 1% (≥ 100); CV ø50 | Já era assim no gerador de esgoto (testes existentes) |

Ainda diferente da prancha: o misturador do chuveiro (AF + AQ chegando ao registro monocomando a 1,10 m e um tubo só até o chuveiro) não é modelado — AF e AQ sobem separadas até o ponto do chuveiro, com registro de pressão a 1,10 m; o esgoto da prancha usa diagonais longas a 45° no piso (o gerador faz ortogonal com chanfros de 45°); furos de serviço do Smart Frame (35 mm) ainda não restringem o diâmetro dos ramais horizontais.

Simulação (300 casas): 6% com algum defeito topológico, quase todos com "bacia com válvula de descarga" a 0,30 m (ponto da válvula no nível do ramal baixo), caso pouco realista — a válvula fica a ~1,10 m.
