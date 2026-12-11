# Validação inicial — 10/12/2026

- Solução .NET compilada em Release e Debug, sem erros ou avisos.
- Motor C++ compilado de forma independente, a partir do submódulo fixado. Avisos legados de C++ não foram corrigidos no WinPCK.
- Runner de regressão: **239 asserções aprovadas**, incluindo referência contínua, backup de nome fixo e caminhos memorizados sem seleção por sessões antigas. Evidências em `artifacts/fixed-backup-tests.log` e `artifacts/tests/<execucao>/result.json`.
- Geração nativa comprovada com fixtures que incluem XML, UTF-8, binário, arquivo vazio, personalizações, arquivos oficiais novos, exclusões e adições em subpastas. Resultado reaberto e comparado integralmente com o manifesto esperado.
- As três entradas mantiveram seus SHA-256 após a geração. Destino ocupado, backup modificado, plano incompleto e conflitos pendentes bloqueiam a operação.
- O caso sintético de reparo possui sufixo adicional e cinco partes auxiliares. A operação foi rejeitada sem alterar o arquivo de origem nem suas partes. Abertura de arquivo corrompido falhou somente no worker.
- Automação WPF: carregar sessão, preencher filtro, selecionar XML, conferir os três textos, alternar claro/escuro e encerrar normalmente. Capturas em `artifacts/ui-light.png` e `artifacts/ui-dark.png`.
- Preferências: migrar uma única vez o nome datado do backup do mesmo PCK para o nome fixo, preservar os caminhos ao trocar tema, restaurar campos em novas instâncias, salvar ao fechar e manter campos explicitamente limpos. Sessões antigas não preenchem os campos. Automação confirma que a atualização é liberada somente sem pendências.

## Decisões de integração verificadas

A confirmação legada de exclusão usa `RenameFilename`, cujo caminho de escrita com `OPEN_EXISTING` exige partes auxiliares que não existem em um PCK único. A aplicação utiliza marcação de exclusões em memória seguida de reconstrução para um novo destino. Os arquivos temporários ficam na sessão; nenhum patch foi aplicado ao motor ou ao checkout original do WinPCK.

As prévias leem bytes originais sem reformatar XML. O cache usa o conteúdo dos manifestos e confere o hash do arquivo exibido. Geração e reabertura de sessão verificam novamente os backups completos.

## O que esta validação não comprova

Não houve abertura, substituição ou modificação de PCK real do jogo nestes testes. Ainda falta homologar os formatos e tamanhos efetivamente utilizados pela distribuição do Perfect World do usuário. Escrita multipartes, geração de pacote vazio e mesclagem estrutural XML não fazem parte desta versão habilitada.

## Salvamento no original com backup

- Atualizar original substitui somente o arquivo informado em Original novo, sem seletor de pasta ou confirmação prévia adicional.
- Automação da versão final: resolver conflitos e invocar Atualizar original produz a substituição no próprio destino sintético, com hash do backup e do resultado conferidos, sem abrir diálogo de pasta ou confirmação. A interface exibe o sucesso e o caminho do backup no rodapé.
- A mesclagem é montada e reaberta no worker, com conferência completa do manifesto; a cópia preparada é conferida antes da substituição.
- O fluxo normal mantém um único backup `arquivo.pck.bkp` ao lado do destino, contendo o original limpo da atualização aplicada. Uma cópia intermediária de recuperação é removida depois da publicação validada da referência.
- Um novo ciclo usa o último original limpo e uma cópia personalizada independente do arquivo instalado. Um patch que sobrescreva o pacote do jogo não destrói essa cópia. Alterar decisões e salvar novamente não promove um personalizado a referência oficial.
- Repetir o mesmo salvamento não gera outro backup. Destino alterado, somente leitura, bloqueado, backup adulterado, plano pendente e cancelamento foram testados com preservação do destino.
- O sucesso remove `work`, `preview`, `generation`, `results` e `messages` intermediários. Duas posições de referência e duas áreas de trabalho são reutilizadas; sessões antigas da versão anterior não são apagadas automaticamente.
- As 239 verificações usam exclusivamente PCKs sintéticos. Não houve alteração de PCK real nos testes.

## Referência contínua

- Dois ciclos com atualização oficial entre eles: personalizações preservadas, referência limpa avançada e mesmo nome de backup, com conteúdo conferido por SHA-256.
- Comparar e aplicar novamente o pacote já personalizado mantém a referência limpa; uma nova correção no mesmo ciclo também preserva essa base.
- Análise cancelada ou falha não altera o apontador da referência válida. Destino bloqueado não avança a referência nem modifica o alvo.
- Interrupção após aplicação, antes da publicação da referência: uma nova instância conclui a publicação pelo registro de transação e preserva os hashes verificados.
- Comparações substituídas são rejeitadas. Caminhos de destino distintos recebem referências independentes.
- Caminhos escolhidos são preservados após aplicação, rotação das referências, reabertura e nova análise. O caminho exibido é separado da cópia efetivamente utilizada na comparação.
- Alterar o conteúdo do personalizado no mesmo caminho faz a análise ler as novas alterações. Metadados antigos não substituem os caminhos memorizados na interface; se a origem não existe mais, a última cópia personalizada salva continua utilizável.
- Antes mesmo da publicação da referência, a instalação normal usa somente um arquivo oculto de recuperação, sem criar um `.pck.bkp` datado. Após publicação existe o backup fixo. A migração preserva caminhos de backups de outros pacotes e respeita escolhas explícitas posteriores.
- Automação da correção: os campos mantiveram exatamente os caminhos selecionados depois de atualizar, reabrir, comparar e aplicar novamente; backup limpo conferido por SHA-256. Evidências em `artifacts/stable-path-ui.log` e `artifacts/ui-reference-480e1a6f/dark.png`.
- Automação da interface com configurações isoladas: primeira comparação, resolução de conflitos, atualização com backup fixo, preenchimento automático da referência, fechamento, reabertura e repetição sem contaminar o backup limpo. Nenhum controle de sessão ou diálogo de destino foi apresentado. Evidências em `artifacts/rolling-ui.log` e `artifacts/ui-reference-4525ca53/dark.png`.
