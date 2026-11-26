# Smart Hidro BIM — C11 (caimento e ventilação) + cadastro da NBR 17076:2024

Validação: a solução compila sem erros (somente os dois avisos preexistentes) e `BahrHidro.Tests`
passa com 171 testes (+19 nesta etapa). **Sem execução no Revit**: a aplicação do caimento move
conexões no modelo e precisa de teste em projeto real (checklist no fim).

## NBR 17076:2024 — cadastrada

### Origem dos valores (importante)
A norma é paga e o texto oficial não foi consultado. Os parâmetros foram conferidos em:
- artigo técnico de integrante da comissão de revisão da norma (STEBio, "Nova ABNT NBR 17076:2024"),
  que reproduz as Tabelas 1, A.1, A.2, A.3, a tabela de detenção do filtro e as regras dos Anexos A, D, K, L e N;
- projeto de norma em consulta nacional (out/2022), para a Tabela N.1 (igual à Tabela A.1 da NBR 13969);
- publicações de projetistas para a fórmula do tanque, o acréscimo de 1.000 L por tanque adicional,
  tubos-guia e desnível de 10 cm.
Tudo está concentrado em `Nbr17076Parametros.cs`, com os pontos de interpretação marcados.
**Confira esse arquivo contra o texto oficial antes de usar em projeto submetido a órgão licenciador.**

### O que foi cadastrado
- Tabela 1 completa (24 tipologias, incluindo hotel com cozinha/lavanderia/banheira, presídio,
  creche, área rural, ambulatório etc.) e contribuição por consumo medido (80%, item 5.11.3 b).
- Tanque séptico (Anexo A): V = 1000 + N·(q·T + K·Lf), +1.000 L por tanque adicional,
  Tabelas A.1 (até 12.000 L/dia), A.2 e A.3, Ø mínimo 1,10 m, inspeção Ø 0,60 m.
- Escopo: vazão > 12.000 L/dia gera erro explícito (projeto específico); alerta de carga orgânica ≤ 3,80 kg DBO/dia.
- Filtro anaeróbio (Anexo D): Vu = Iv·N·q·T (Iv = 1,6 na falta de dado do meio suporte), mínimo
  1.000 L, altura útil de no mínimo 1,20 m (com fundo falso ≤ 0,60 m).
- Sumidouro (Anexo K): A = Q/Tx (Tx pela Tabela N.1), área lateral + fundo pelo **diâmetro externo**,
  profundidade máxima 3,50 m, Ø interno mínimo 1,00 m, folga de 1,50 m ao aquífero, **alternância
  obrigatória** (2 × 100% ou 3 × 50%), distância entre faces de 3 × Ø, afastamentos de 1,50 m
  (divisas), 3,00 m (edificações) e 5,00 m (taludes).
- `SewageTreatmentAndGreaseTrapCalculator`: o modo NBR 17076 deixou de estar bloqueado; memorial,
  `.docx` e modelagem 3D (vários tanques; espaçamento de sumidouros de 4 × Ø entre eixos) seguem a norma escolhida.
- Tela de tratamento: seletor de norma (**NBR 17076:2024 como padrão**), tipologia da Tabela 1,
  temperatura do mês mais frio e taxa de percolação (opcionais).

### Interpretações adotadas (a confirmar no texto oficial)
- Profundidade máxima de 3,50 m aplicada ao **fundo** do sumidouro (entrada + altura útil + brita).
- Altura útil mínima construtiva do sumidouro mantida em 1,00 m.
- Sem volume mínimo de tanque além do resultado da fórmula (a NBR 7229 exigia 1.250 L; não encontrei
  confirmação de que a NBR 17076 mantenha esse mínimo).

## C11 — Caimento pelo sentido do fluxo e ventilação

### Caimento (`RevitSewer3DProcessor`)
- Novo `SewerSlopePlanner` (Core, testado): grafo de junções e trechos; sentido do fluxo por busca
  a partir da saída; cotas-alvo de montante para jusante (i·L nos horizontais, desnível original nos
  verticais); nenhuma junção sobe; junções fixas respeitadas; anéis, trechos soltos e rebaixamentos
  acima de 1,50 m relatados.
- Aplicação no Revit **por junção**: a conexão é movida inteira (os tubos ligados acompanham); emendas
  tubo-tubo e pontas livres pela LocationCurve; conexões encaixadas em aparelhos são fixas.
  Cada movimento roda em subtransação e é desfeito se reduzir o número de ligações.
- Transação **estrita** separada (`SmartHidroTransacoes.CriarEstrita`): se o Revit recusar a
  geometria, apenas o caimento é revertido — o dimensionamento já gravado permanece.
- Removida a deformação antiga (baixar a ponta "b" de cada tubo isoladamente).

### Ventilação e ramais (`SanitarySewerRoutingEngine`, `SmartHydraulicRoutingEngine`)
- Eliminado o ramal de ventilação horizontal sob o piso (violava a NBR 8160 4.3.16 b).
  - `SanitarySewerRoutingEngine`: ventilação primária = prolongamento vertical do tubo de queda, com o mesmo DN.
  - `SmartHydraulicRoutingEngine` (sem tubo de queda modelado): ventilador por junção 45° com
    trecho inicial em aclive ≥ 2% até a parede (4.3.16 b-2) e coluna vertical; DN pela Tabela 8.
- Distância de cada desconector ao ponto ventilado verificada pela Tabela 1 (aviso no relatório).
- Ramais secundários e da caixa de gordura com desnível calculado por i × L (antes: 3 cm fixos);
  corrigida a soma de 0,015 pé sem conversão; aviso quando o rebaixo não comporta 2%.

## Checklist de validação no Revit
1. Esgoto 3D em um banheiro: conferir no corte que todos os ramais descem em direção ao tubo de queda,
   sem degraus, e que nenhuma conexão ficou solta (o relatório lista junções mantidas).
2. Rodar duas vezes seguidas: na segunda, o resumo deve dizer que a rede já atende às declividades.
3. Traçado automático de esgoto: conferir que a ventilação sobe vertical (ou em aclive) e não corre sob o piso.
4. Tratamento individual pela NBR 17076: residência padrão alto, 6 pessoas, 10–20 °C, limpeza anual →
   tanque 2.350 L e filtro 1.536 L; com 2 tanques, 2 × 1.675 L.
