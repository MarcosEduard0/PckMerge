# Validação inicial — 10/12/2026

- Solução .NET compilada em Release e Debug, sem erros ou avisos.
- Motor C++ compilado de forma independente, a partir do submódulo fixado. Avisos legados de C++ não foram corrigidos no WinPCK.
- Runner de regressão: **198 asserções aprovadas** após a inclusão do salvamento no original e da cópia independente para o próximo ciclo. Evidências em `artifacts/direct-update-tests.log`, `artifacts/tests/<execucao>/result.json` e nas mensagens JSON de cada sessão.
- Geração nativa comprovada com fixtures que incluem XML, UTF-8, binário, arquivo vazio, personalizações, arquivos oficiais novos, exclusões e adições em subpastas. Resultado reaberto e comparado integralmente com o manifesto esperado.
- As três entradas mantiveram seus SHA-256 após a geração. Destino ocupado, backup modificado, plano incompleto e conflitos pendentes bloqueiam a operação.
- O caso sintético de reparo possui sufixo adicional e cinco partes auxiliares. A operação foi rejeitada sem alterar o arquivo de origem nem suas partes. Abertura de arquivo corrompido falhou somente no worker.
- Automação WPF: carregar sessão, preencher filtro, selecionar XML, conferir os três textos, alternar claro/escuro e encerrar normalmente. Capturas em `artifacts/ui-light.png` e `artifacts/ui-dark.png`.
- Preferências: recuperar caminhos de sessões da versão anterior, preservar os caminhos ao trocar tema, restaurar campos em novas instâncias, salvar ao fechar e manter campos explicitamente limpos. Automação confirma que a atualização é liberada somente sem pendências.

## Decisões de integração verificadas

A confirmação legada de exclusão usa `RenameFilename`, cujo caminho de escrita com `OPEN_EXISTING` exige partes auxiliares que não existem em um PCK único. A aplicação utiliza marcação de exclusões em memória seguida de reconstrução para um novo destino. Os arquivos temporários ficam na sessão; nenhum patch foi aplicado ao motor ou ao checkout original do WinPCK.

As prévias leem bytes originais sem reformatar XML. O cache usa o conteúdo dos manifestos e confere o hash do arquivo exibido. Geração e reabertura de sessão verificam novamente os backups completos.

## O que esta validação não comprova

Não houve abertura, substituição ou modificação de PCK real do jogo nestes testes. Ainda falta homologar os formatos e tamanhos efetivamente utilizados pela distribuição do Perfect World do usuário. Escrita multipartes, geração de pacote vazio e mesclagem estrutural XML não fazem parte desta versão habilitada.

## Salvamento no original com backup

- Atualizar original substitui somente o arquivo informado em Original novo, sem seletor de pasta ou confirmação prévia adicional.
- Automação da versão final: resolver conflitos e invocar Atualizar original produz a substituição no próprio destino sintético, com hash do backup e do resultado conferidos, sem abrir diálogo de pasta ou confirmação. A interface exibe o sucesso e o caminho do backup no rodapé.
- A mesclagem é montada e reaberta no worker, com conferência completa do manifesto; a cópia preparada é conferida antes da substituição.
- O backup datado `.pck.bkp` contém exatamente os bytes anteriores e fica ao lado do original. Os dois arquivos são conferidos depois da troca.
- Um novo ciclo usa o primeiro backup oficial limpo como base e uma cópia personalizada independente do arquivo instalado. Um patch que sobrescreva o pacote do jogo não destrói essa cópia. Alterar decisões e salvar novamente não promove um personalizado a referência oficial.
- Repetir o mesmo salvamento não gera outro backup. Destino alterado, somente leitura, bloqueado, backup adulterado, plano pendente e cancelamento foram testados com preservação do destino.
- O sucesso remove somente `work`, `preview` e `generation`. Snapshots, importações, sessões anteriores e backups de recuperação são preservados.
- As 198 verificações usam exclusivamente PCKs sintéticos. Não houve alteração de PCK real nos testes.
