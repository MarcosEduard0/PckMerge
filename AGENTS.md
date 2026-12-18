# PckMerge

Leia explicitamente o [AGENTS.md central](<../../AGENTS.md>) antes de alterar este repositório, mesmo aberto sozinho no VS Code. Resolva o link a partir deste arquivo, não do diretório corrente. Se não existir, use `PW_WORKSPACE_ROOT/AGENTS.md` quando a variável estiver definida, ou procure `Programas PW/AGENTS.md` entre ancestrais e seus irmãos. Informe se o catálogo estiver indisponível e continue nas partes independentes.

## Arquitetura

Aplicação Windows x64, C#/.NET 10 e WPF para preservar personalizações PCK entre versões. Consulte o README para o fluxo completo e limites.

- `src/PckMerge.App/`: UI e apresentação; `src/PckMerge.Core/`: regras determinísticas e validação do plano.
- `src/PckMerge.Infrastructure/`: referência contínua, backups, publicação/recuperação e worker.
- `src/PckMerge.Worker/`: processo separado, P/Invoke e requisições/respostas JSON.
- `external/WinPCK/`: submódulo fixado; `native/source.json` registra revisão, `native/provenance.json` registra a DLL.
- `scripts/build.ps1`: build nativo/gerenciado; `tests/PckMerge.Tests/`: runner sem NuGet externo; `docs/`: documentação complementar; `artifacts/`: saídas.

Preserve a separação UI/regras/persistência/interop. Rotinas PCK não devem ser copiadas para C# nem alteradas incidentalmente no submódulo; revisão e proveniência precisam continuar coerentes.

## Invariantes do produto

- Compare conteúdo descompactado por SHA-256. O primeiro ciclo precisa de original antigo, personalizado e original novo; não deduza uma base limpa inexistente.
- A DLL recebe cópias de trabalho; o worker executa uma operação por vez. Carregue a DLL privada por caminho do worker e confira sua proveniência.
- Atualizar original gera/valida antes de substituir. Mantenha backup fixo `arquivo.pck.bkp`, referência limpa e personalizada, trava por PCK e recuperação da transação. Repetição na mesma versão não deve transformar o backup limpo em personalizado.
- Caminhos selecionados persistem; registros internos não substituem silenciosamente a escolha. Preserve referências em `%LOCALAPPDATA%/PckMerge/` e dados antigos.
- Limites atuais: entrada de 256 MiB, geração de PCK único com orçamento de 1,5 GiB; escrita multipartes/pacote vazio bloqueada. Textos têm prévia numerada e merge opcional por linhas (1 MiB/versão, 100 mil linhas, complexidade limitada, UTF-8/UTF-16 com codificação/BOM iguais); trechos sobrepostos diferentes permanecem pendentes. XML não tem merge estrutural automático. Não amplie esses limites sem validar o motor.
- Cancelamento antes da substituição preserva destino; após a troca, conferência/persistência precisam concluir ou recuperar. Não remova as verificações de destino alterado desde a comparação.

## Compilar e testar

Windows x64, SDK .NET conforme `global.json`, Visual Studio desktop C++ e Windows SDK. Na raiz:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Test
dotnet run --project tests/PckMerge.Tests -c Release
```

O primeiro comando prepara o motor, compila e testa; `-SkipNative` só reutiliza DLL/proveniência já disponíveis. Execute a UI em `artifacts/app/Release/PckMerge.exe`; no Visual Studio use `PckMerge.App`. Testes sintéticos em `artifacts/tests/` não comprovam compatibilidade de cada PCK real. Não execute uma atualização sobre dados do usuário como teste de regressão.
