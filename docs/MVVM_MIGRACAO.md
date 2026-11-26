# Migração da interface para MVVM — guia e inventário

## Situação
- `MainWindow.xaml.cs`: ~4.400 linhas, **69 `async void`** e **109 handlers `_Click`** (em 2026-11).
- Migrada: **aba de Tratamento de Esgoto** → `TratamentoEsgotoViewModel` (referência deste guia).
- Infraestrutura pronta em `BahrHidro.Presentation` (net8.0, **sem WPF**, testável no CI):
  - `Mvvm/ObservableObject` — notificação de propriedades;
  - `Mvvm/RelayCommand` e `Mvvm/AsyncRelayCommand` — comandos com tratamento central de erros;
    o assíncrono desabilita o botão enquanto roda (fim do clique duplo) e substitui os `async void`;
  - `Servicos/IDialogService` e `IArquivoService` — MessageBox/SaveFileDialog/arquivos abstraídos.
- Implementação WPF dos serviços: `BahrHidro.UI/Servicos/DialogServiceWpf`.

## Arquitetura
```
BahrHidro.Core          cálculo e normas (sem UI)
BahrHidro.Presentation  ViewModels + comandos + interfaces de serviço (sem WPF, testável)
BahrHidro.UI            XAML + implementações WPF dos serviços + MainWindow (vai encolhendo)
BahrHidro.Revit         add-in; implementa IRevitBimBridge
```
Regra: **ViewModel nunca referencia `System.Windows`**. Tudo que for janela, arquivo ou Revit entra
por interface no construtor.

## Receita (por aba)
1. **Criar o ViewModel** em `BahrHidro.Presentation/ViewModels/<Aba>ViewModel.cs`:
   - uma propriedade por campo da tela (`string` para caixas de texto, `int` para `SelectedIndex`);
   - a leitura e validação dos números ficam no ViewModel, com **mensagem de erro clara** —
     nada de valores padrão silenciosos quando o campo é inválido ou vazio;
   - a lógica do `_Click` vira um método público testável (`Calcular()`) e um comando (`CalcularCommand`);
   - resultados como propriedades (`MemorialTexto`, `UltimoResultado`) + evento se outras abas dependem dele.
2. **Testar** em `BahrHidro.Tests` com dublês de `IDialogService`/`IArquivoService` (ver
   `TratamentoEsgotoViewModelTests`): valores iniciais, cálculo, entradas inválidas, exportação.
3. **XAML**: dar `x:Name` ao contêiner da aba; trocar `Text="..."`/`SelectedIndex="..."` por `{Binding}`
   (`UpdateSourceTrigger=PropertyChanged` nas caixas de texto) e `Click="..."` por `Command="{Binding ...}"`.
   Manter os `x:Name` dos controles enquanto houver código antigo que os consulte.
4. **Code-behind**: criar o ViewModel **no início do construtor** (antes de qualquer `try` que possa falhar),
   atribuir `DataContext` ao contêiner, apagar handlers e campos migrados e apontar os usos restantes
   para o ViewModel. Botões fora do contêiner recebem o comando por código.
5. **Conferir os bindings por script** (o compilador de XAML não valida caminhos): todos os `{Binding X}`
   do contêiner devem existir como propriedade pública do ViewModel.

## Ordem sugerida (do mais isolado ao mais acoplado)
| # | Aba / grupo | Handlers principais | Dependência do Revit |
|---|---|---|---|
| 1 | Caixa de gordura | `CalcularCaixaGordura` | não |
| 2 | Reservatórios e bombas | `CalcularCaixa`, `RecalcularBomba` | não |
| 3 | Água quente / solar | `CalcularBoiler` (+ entradas NBR 15569: IG, Frτα, FrUL, latitude) | não |
| 4 | Esgoto (UHC) | `CalcularEsgoto` | leitura de aparelhos |
| 5 | Configurações / perfis | `SalvarConfiguracoes`, `Exportar/ImportarPerfilJson`, `RestaurarPadraoNbr` | não |
| 6 | Água fria (rede) | `CalcularRede`, trechos manuais, material, pressões | `IRevitBimBridge` |
| 7 | Memoriais | `ExportarMemorial*`, `GerarMemorialUnificadoDocx` | lê resultados das outras abas |
| 8 | Traçado 3D / isométricos / auditoria | `ExecutarTracado3D`, `GerarIsometricos3D`, `PintarAuditoria3D`… | `IRevitBimBridge` (usar `AsyncRelayCommand`) |
| 9 | Navegação | `BtnIr*`, `Nav*` | não (por último: vira um `ShellViewModel`) |

As abas 6–8 recebem `IRevitBimBridge` no construtor do ViewModel; nos testes, um dublê da ponte.

## Pendências estruturais
- `BahrHidro.UI` é `WinExe` com `App.xaml`/`StartupUri`, mas é carregado como DLL pelo add-in. Convertê-lo
  em biblioteca exige retirar o `ApplicationDefinition` (ou mover o modo autônomo para um projeto host).
  Não foi feito para não quebrar o uso autônomo atual.
