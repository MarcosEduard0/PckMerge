# PckMerge

Aplicação Windows x64 independente para preservar personalizações de arquivos PCK do Perfect World. Interface WPF em português, .NET 10, com temas claro e escuro.

## Compilar e executar

Requisitos: Windows x64, SDK .NET 10.0.403 (ou patch posterior compatível), Visual Studio com Desenvolvimento para desktop com C++ e Windows SDK. Para executar os binários desta distribuição, é necessário o Desktop Runtime .NET 10 x64.

```powershell
Set-Location 'C:\Users\Marcos Eduardo\Desktop\Programas PW\Projetos\PckMerge'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Test
./artifacts/app/Release/PckMerge.exe
```

O comando limita a política de execução ao processo de compilação; não altera a configuração do Windows. Se sua sessão já permite scripts locais, pode usar `./scripts/build.ps1 -Test`. Não existe repositório remoto publicado para o PckMerge nesta etapa. O submódulo foi obtido do checkout local do WinPCK e tem URL pública registrada em `.gitmodules` para futuras clonagens (`git clone --recurse-submodules`).

Abra `PckMerge.sln` no Visual Studio 2026 e defina `PckMerge.App` como projeto de inicialização. Execute o script uma vez antes do primeiro F5 para construir a DLL nativa. Ela é copiada para o worker durante o build. `-SkipNative` reaproveita a DLL já compilada. O WinPCK original não é modificado nem usado como pasta de saída.

### Depurar no Visual Studio

O projeto executável é **PckMerge.App**. No Gerenciador de Soluções, clique com o botão direito nesse projeto e escolha **Definir como Projeto de Inicialização**; então pressione F5. Selecione o projeto dentro da pasta `src`, não as bibliotecas `Core`/`Infrastructure` nem o processo auxiliar `Worker`.

A Solution lista a aplicação primeiro e inclui o perfil compartilhado `PckMerge (interface)` em `PckMerge.slnLaunch`. Quando o Visual Studio disponibilizar os perfis de inicialização, esse perfil também pode ser selecionado no menu ao lado do botão Iniciar. Uma escolha anterior salva na pasta `.vs` pode continuar selecionada; nesse caso, use o comando de projeto de inicialização acima, sem apagar suas configurações locais.

### Depurar no VS Code

Abra **a pasta PckMerge** em Arquivo > Abrir Pasta. Em Executar e Depurar, escolha **PckMerge (interface)** e pressione F5. A tarefa fornecida compila o motor e a solução em Debug antes de iniciar a interface. As extensões C# e C# Dev Kit são recomendadas em `.vscode/extensions.json`. Não abra somente um arquivo `.cs` ou a pasta de uma biblioteca para iniciar a aplicação.

## Usar

1. No primeiro uso de um PCK, selecione o original antigo, o personalizado e o original novo, ainda sem suas alterações. Os caminhos escolhidos permanecem na tela e são lembrados ao reabrir. As partes `.pkx`, `.pkx1` etc. devem acompanhar cada `.pck`.
2. Clique em **Comparar pacotes**. A aplicação copia as entradas, calcula SHA-256 do conteúdo descompactado e classifica cada caminho. Data, offset e taxa de compressão não determinam igualdade.
3. Filtre os conflitos. Selecione um arquivo para visualizar as três versões com números de linha e um resumo dos trechos alterados em relação ao original antigo. Quando as mudanças forem compatíveis, use **Mesclar linhas**. Também pode escolher qual versão manter, remover, exportar as versões ou importar uma correção. As decisões são salvas automaticamente.
4. Com zero pendências, clique em **Atualizar original**. Esse clique inicia diretamente a mesclagem, sem seletor de pasta nem confirmação adicional. O resultado é gerado e validado antes de substituir **Original novo**. O backup fica sempre no mesmo caminho: por exemplo, `interfaces.pck.bkp`.
5. Na próxima atualização do jogo, abra o aplicativo e clique em **Comparar pacotes**. A referência limpa e o personalizado anterior já estarão selecionados. Não é necessário abrir, criar ou escolher sessões. Se quiser mudar as personalizações, selecione outro PCK no campo Personalizado.

Não é possível deduzir um original antigo que nunca foi salvo. O primeiro ciclo exige os três arquivos ou uma referência original confiável já disponível.

**Mesclar linhas:** compara o personalizado e o original novo contra o original antigo. Por exemplo, uma personalização na linha 20 e uma atualização do jogo na linha 80 podem ser combinadas. Inserções e remoções são alinhadas pelo conteúdo; a numeração atual de cada versão pode ser diferente. O resumo indica os trechos na numeração do original antigo; uma inserção é indicada pela linha após a qual ocorre. Alterações idênticas são incluídas uma vez. Alterações diferentes no mesmo trecho, ou inserções no limite de um trecho alterado pela outra versão, exigem revisão manual. O botão salva a decisão **Mesclado por linhas**; a atualização do PCK só acontece ao clicar em **Atualizar original**.

A mesclagem por linhas exige o arquivo nas três versões, texto UTF-8 ou UTF-16 com BOM (UTF-8 também pode ser sem BOM), e a mesma codificação/BOM em todas elas. Preserva acentos, BOM, quebras de linha e ausência de quebra final. Limites: 1 MiB por versão, 100 mil linhas e orçamento de complexidade para a comparação; diferenças extensas ficam para revisão manual. A análise é textual: não valida relações entre mensagens STF nem a estrutura de XML.

Existe uma única referência ativa por caminho de PCK em `%LOCALAPPDATA%/PckMerge/references/<identificador>/reference.json`. Ela guarda o original limpo e o último personalizado, independentemente do arquivo que o atualizador do jogo substitui. Uma comparação pendente é restaurada ao reabrir o programa, desde que o destino ainda corresponda à análise. Os botões de sessões foram removidos.

As pastas internas `ref0`/`ref1` são usadas somente para segurança; seus caminhos não substituem os arquivos selecionados nos campos. A comparação resolve automaticamente a última referência salva. Se o conteúdo do arquivo personalizado escolhido mudar no mesmo caminho, a nova versão é lida ao comparar. Se esse arquivo não existir mais, a cópia personalizada já salva continua disponível. A interface memoriza os campos em `settings.json`; registros antigos não escolhem nem substituem esses caminhos ao abrir, comparar ou atualizar. Uma migração única corrige o nome datado do backup do mesmo PCK para `arquivo.pck.bkp`.

O original e o personalizado só avançam após uma mesclagem validada e aplicada. Duas posições internas de referência e duas áreas de trabalho são reutilizadas para evitar perda por falha; são áreas limitadas de segurança, sem histórico crescente de sessões. Dados temporários e resultados intermediários são removidos após publicação. Um registro de transação permite concluir ou reconhecer uma aplicação interrompida.

O tema e os últimos caminhos continuam em `%LOCALAPPDATA%/PckMerge/settings.json`. Registros antigos em `sessions/` não são apagados automaticamente; quando os arquivos da última aplicação antiga ainda podem ser verificados, a referência é migrada para o novo formato. Também é possível abrir um `session.json` antigo pela linha de comando para compatibilidade, sem controles de sessão na interface.

**O que acontece depois da mesclagem:** o arquivo selecionado em **Original novo** passa a conter a mesclagem. O backup fixo `.pck.bkp` recebe o original limpo dessa atualização. Nas próximas versões oficiais ele é atualizado; ao repetir a aplicação na mesma versão, ele continua limpo e não é substituído por um pacote personalizado. Uma cópia temporária oculta permite desfazer uma troca incompleta e é removida após a publicação segura. O fluxo normal não cria backups com data. Backups datados que já existiam antes desta versão são preservados.

É um funcionamento semelhante a uma referência atual do Git: original limpo + personalizado + pacote atual. Não implementa commits, branches ou histórico ilimitado. Repetir o mesmo plano é idempotente; mudar decisões na mesma versão mantém a base limpa. Se o destino mudar fora do aplicativo desde a comparação, é necessário comparar novamente.

## Integridade e limites desta versão

- A DLL recebe somente cópias de trabalho. As entradas e os backups brutos não são abertos pelo motor nativo. Alteração inesperada durante leitura bloqueia a análise.
- O worker roda em processo separado, com uma operação por vez. Cancelamento antes da substituição preserva o destino. Depois da troca, a conferência e a gravação do estado são finalizadas sem interrupção por cancelamento. Falhas após a troca acionam restauração a partir do backup; caso a restauração não seja possível, o erro informa a localização do backup preservado.
- Hashes são calculados em memória, uma entrada por vez. A geração materializa somente as personalizações/importações selecionadas e usa uma cópia do original novo como ponto de partida. Remoções usam reconstrução para outra cópia.
- Limite por entrada: **256 MiB**. O motor atual não oferece leitura incremental com offset.
- A geração está habilitada para **PCK único** com orçamento conservador de **1,5 GiB** (tamanho do pacote oficial mais conteúdo final descompactado). Pacotes vazios e escrita multipartes ficam bloqueados até homologação adicional. A leitura multipartes é encaminhada ao motor existente, sem promessa de compatibilidade com todas as variantes.
- Caminhos inseguros, duplicados, colisões de maiúsculas/minúsculas e conflitos arquivo/pasta são rejeitados. Renomeações são remoção + adição.
- XML/STF e outros textos UTF-8/UTF-16: prévia numerada e mesclagem opcional de linhas compatíveis. Não há mesclagem estrutural automática. Binários podem ser escolhidos, exportados e substituídos por importação; não são exibidos como texto.
- A prévia limita texto a 1 MiB; isso não altera os bytes exportados ou os hashes. As áreas de trabalho são limitadas e reutilizadas. Uma trava por PCK impede operações concorrentes, e comparações antigas de outra janela não podem atualizar o destino. Referências de PCKs diferentes permanecem independentes.
- Testes usam pacotes sintéticos. Compatibilidade com o `interface.pck` real de cada distribuição do jogo ainda precisa de homologação. Falhas do parser nativo são isoladas no worker, sem transformar o parser legado em um sandbox de segurança.

## Testes

```powershell
dotnet run --project tests/PckMerge.Tests -c Release
```

Runner de regressão sem dependências NuGet externas: combinações de ausência/conteúdo na comparação, conflitos, caminhos inseguros, leitura de binários e arquivos vazios, exportação, importação, geração nativa, remoções, validação por hash, retomada, destino ocupado, backup alterado, tentativa de reparo, arquivo corrompido e cancelamento. Também valida substituição do original, backup integral, uso do `.pck.bkp` no próximo ciclo, repetição sem backups redundantes, limpeza dos temporários, destino modificado, bloqueado ou somente leitura. Evidências ficam em `artifacts/tests/<execucao>/`.

## Arquitetura

- `App`: interface WPF e estado de apresentação.
- `Core`: regras determinísticas, catálogos, decisões e validação do plano.
- `Infrastructure`: referência contínua, snapshots de segurança, atualização no lugar e execução do worker.
- `Worker`: P/Invoke e operações sobre a DLL PCK, recebendo requisições JSON e retornando respostas em arquivos da sessão. Logs nativos não são interpretados como protocolo.
- `external/WinPCK`: submódulo fixado no commit registrado em `native/source.json`. Não há cópia editável das rotinas PCK dentro dos projetos C#.

O executável carrega a DLL privada pelo caminho absoluto do worker e verifica seu SHA-256 contra `provenance.json`. Não usa DLL encontrada na pasta do jogo nem troca a DLL da aplicação WinPCK.
