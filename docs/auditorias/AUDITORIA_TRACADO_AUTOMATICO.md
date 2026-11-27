# Traçado 3D automático (sem API) — limpeza do desenho

Escopo: botão **Gerar traçado 3D automático** para **Água Fria** e **Água Quente**
(`RevitAutoRouter.ExecuteColdWaterRouting`, que a água quente reaproveita).
Esgoto, ventilação e águas pluviais **não foram alterados** nesta etapa.

Validação: a solução compila sem erros e `BahrHidro.Tests` passa com 250 testes (24 novos: 22 do planejador e 2 da limpeza de retornos).
**Não houve execução dentro do Revit**: a geometria foi validada no Core; o resultado no modelo precisa ser
conferido no checklist abaixo.

## O que deixava o traçado bagunçado (causas encontradas no código)
1. **Um caminho independente por aparelho até um tronco único**: 4 aparelhos na mesma parede = 4 tubos paralelos.
2. **Tronco na coordenada média** (ou na do reservatório), não numa parede: os ramais cruzavam o ambiente.
3. **"Jogos" de 10 cm** (`EnsureUniqueTrunkCoord`) sempre que dois aparelhos ficavam a menos de 8 cm.
4. **Eixos globais X/Y** fixos: em prédio girado os tubos ficavam oblíquos às paredes.
5. **Água quente sobreposta à fria**: usava o reservatório/hidrômetro de água fria como origem e a mesma cota.
6. **Pontos colineares** viravam um tubo cada, ligados por "joelho" de 180° (conexão que falha, tubos soltos).
7. **Retorno sobre o próprio trajeto** quando a linha ficava do lado do ambiente em relação ao ponto do aparelho.

## O que mudou
- Novo `PlanejadorRamaisAguaFria` (Core, puro e testado):
  - **um ramal por parede** (uma prumada e um tê por aparelho), dividido quando há salto > 3,5 m;
  - **tronco acompanhando uma parede**, escolhida pelo menor comprimento; mediana só se nenhuma parede compensar;
  - o tronco **nunca atravessa** a linha de um ramal que chega perpendicular a ele (evita cruzamento de 4 vias);
  - prumadas com **espaçamento mínimo de 12 cm** e **ligações únicas** no tronco: a linha é prolongada 15 cm,
    sem "jogos";
  - **quadro ortogonal do prédio** estimado pelas normais das paredes (`QuadroOrtogonal`): tubos paralelos às paredes
    em prédio girado; prédio alinhado = rotação zero (comportamento igual ao anterior);
  - polilinhas só com passos ortogonais (um eixo por vez), sem pontos colineares nem retornos.
- **Água quente**: origem em **aquecedor/boiler** (não mais no reservatório de água fria); linha **afastada 15 cm
  da parede** e **15 cm de cota** (do lado dos aparelhos), para as prumadas de uma rede não cruzarem a outra.
  Sem aquecedor com conector livre, o tronco nasce a 0,80 m do primeiro ramal, com aviso.
- `BuildCleanPolyline` (usado também pelo esgoto) agora remove pontos colineares e retornos de 180°.

## Parâmetros ajustáveis (`OpcoesPlanejamentoAF`)
`LimiteSaltoEntreAparelhosM` (3,5) · `EspacamentoMinimoPrumadasM` (0,12) · `ExtensaoLigacaoM` (0,15) ·
`ToleranciaMesmaParedeM` (0,12) · `ToleranciaTroncoNaParedeM` (0,10) · `AfastamentoUnicoNoTroncoM` (0,15) ·
`OffsetLateralM` (água quente: 0,15) · `FolgaMedianaM` (1,0).

## Checklist no Revit
1. Banheiro com 3–4 aparelhos na mesma parede: um ramal único com tê em cada prumada, sem tubos paralelos.
2. Banheiro + cozinha: o tronco corre junto a uma parede, sem cruzar os ambientes.
3. Duas prumadas muito próximas: ficam a ≥ 12 cm, sem zigue-zague no tronco.
4. Prédio girado: tubos paralelos às paredes (não oblíquos).
5. Gerar água fria e depois água quente: as redes não se sobrepõem; a quente sai do aquecedor.
6. Resumo final: "N ponto(s) em M ramal(is) por parede". Conexões que falharem aparecem no relatório da operação.

## Limites conhecidos
- Rodar o traçado duas vezes sobre os mesmos aparelhos duplica a rede (use "Limpar traçado" antes).
- Os ramais correm na cota única do tronco; não há desvio de vigas/dutos na horizontal (só na prumada,
  como antes).
- Duas paredes distintas a menos de 12 cm uma da outra viram uma só linha.

## Correções após o primeiro teste no Revit (2026-11-27)
Relato: lista de materiais em branco; ramificação e direção de tubo desnecessárias; joelhos e curvas não criados
(a rede extraída acusava 6 sub-redes soltas).

- **Material em branco**: o combo só era preenchido dentro de "Calcular Rede". Agora é preenchido ao abrir o programa e
  ao abrir a lista (e, se o catálogo estiver vazio, carrega o catálogo padrão NBR 5648).
- **Joelhos/tês não criados — causa encontrada no código**: `ConnectPipesWithElbows` tentava `NewElbowFitting` e, se o Revit
  recusasse, capturava a exceção SEM registrar e ligava os tubos com `ConnectTo` (canto vivo, sem peça). Agora:
  - **teste prévio** (`VerificarConexoes`): antes de criar qualquer tubo, cria e desfaz, longe do modelo, um joelho e um tê com o
    tipo de tubo e o diâmetro da operação. Se o Revit recusar, a operação **para** e mostra o motivo (nada é criado);
  - **passada final** sobre todos os tubos gerados: tenta reconectar e lista no relatório, com os ids, cada canto sem joelho
    e cada ponta encostada sem conexão;
  - as exceções de joelho/redução/tê passam a ser registradas no relatório e no log.
- **Origem de água errada**: a busca aceitava qualquer equipamento ou aparelho com "caixa" no nome (sifonada, gordura,
  inspeção) e o primeiro conector livre, de qualquer sistema. Agora ignora esgoto, exige conector de água fria e registra no
  log qual origem usou e a que distância dos aparelhos (aviso acima de 8 m).
- **Coletor de falhas (C13)**: erros cuja resolução oferecia EXCLUIR elementos eram resolvidos automaticamente, o que apagaria
  conexões em silêncio. Agora a operação é revertida e o motivo é informado.

Diagnóstico se ainda houver problema: o relatório da operação e o arquivo
`%APPDATA%\BahrHidro\Logs\smarthidro-AAAAMMDD.log` trazem a mensagem exata do Revit para cada conexão que falhou.
