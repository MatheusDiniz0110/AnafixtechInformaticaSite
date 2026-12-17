# Rotação de segredos — runbook operacional

Documento de apoio para a Fase 1. **Não contém nenhum valor real.** Nenhum segredo deve ser
colado em chat, issue, commit, log, print, teste ou documentação.

> Atenção: cada commit em `master` dispara deploy no Render. Faça toda a preparação em branch,
> configure o ambiente antes do merge e só faça o merge com OK explícito.

## 1. Preparação (antes de mexer em produção)

1. Avisar quem mais mexe no repositório e no Render que haverá janela de rotação.
2. Fazer backup do banco de produção (no próprio Render, sem exportar para arquivos locais
   desprotegidos).
3. Anotar, **apenas localmente e fora do Git**, quais variáveis serão trocadas:
   `Jwt__SecretKey`, `ConnectionStrings__DefaultConnection`, `Admin__Password`,
   `Contas__ChaveCriptografia` e tokens de API usados pela branch `feature/bot-api`.
4. Gerar cada valor novo em gerador aleatório local (por exemplo `openssl rand -base64 48`) e
   copiar **diretamente** para o campo da variável no Render. Não salvar em bloco de notas
   versionado nem enviar por e-mail.

## 2. Ordem recomendada no Render

Abra **Dashboard → seu serviço → Environment**. Para cada item:

| Variável | O que fazer | Efeito esperado |
| --- | --- | --- |
| `Jwt__SecretKey` | Gerar chave aleatória com 32+ caracteres e substituir a atual. | Todos os logins são invalidados; as pessoas entram novamente. |
| `ConnectionStrings__DefaultConnection` | Usar a **Internal Database URL** do PostgreSQL do Render. Se a senha do banco também for rotacionada, trocar primeiro no banco gerenciado e depois atualizar esta variável. | A aplicação reconecta no próximo deploy. O log mostra apenas host/porta/banco. |
| `Admin__Password` | Definir senha longa e exclusiva. `Admin__Email` pode continuar definido. | No startup, o seeder atualiza o hash da conta admin. |
| `Contas__ChaveCriptografia` | Gerar valor aleatório com 16+ caracteres e substituir. | Senhas já salvas na aba **Contas** ficam ilegíveis com a chave nova e precisam ser digitadas/salvas novamente pelos responsáveis. Avisar antes. |
| Tokens de API (`feature/bot-api`) | Revogar o token antigo no painel do fornecedor, gerar novo e guardar como variável de ambiente (ou GitHub Secret, se usado no CI). | Integração volta a funcionar sem token no código-fonte. |

Depois de alterar as variáveis:

1. Confirmar que **nenhum** valor aparece no painel de log do Render.
2. Fazer um deploy manual do serviço (ou aguardar o próximo commit aprovado em `master`).
3. Conferir no log: apenas mensagens como `PostgreSQL: <host>:<porta>/<banco>` — nunca a string
   de conexão completa.
4. Fazer um login de teste com conta fictícia de administração criada só para validação.

## 3. Limpeza do histórico do Git (proposta, não executada)

O arquivo `appsettings.json` atual está saneado, mas commits antigos ainda podem conter valores.
A limpeza reescreve o histórico e exige coordenação:

1. Congelar merges e avisar todos os colaboradores.
2. Em um clone separado (não no diretório de trabalho), criar um arquivo **local e temporário**
   `replacements.txt` com uma linha por segredo, no formato:
   `literal:VALOR_ANTIGO==>REDACTED`. Esse arquivo **não deve ser commitado**.
3. Rodar, nesse clone:
   `git filter-repo --replace-text replacements.txt --force`
4. Conferir que o código atual continua Compilando e que `appsettings.json` segue sem valores.
5. Após validação, apagar o `replacements.txt` local.
6. **Somente com OK explícito:** fazer `git push --force --all` e `git push --force --tags`,
   pedir que todo mundo refaça o clone. Sem esse OK, nada de force-push.

Alternativa mais simples, se o arquivo problemático puder desaparecer do histórico inteiro:
`git filter-repo --invert-paths --path appsettings.json` e depois readicionar uma versão saneada.
Escolher uma das duas abordagens antes de executar qualquer coisa.

## 4. Validação após a rotação

- [ ] `dotnet build --nologo` → 0 erros.
- [ ] `dotnet test --nologo` → todos os testes aprovados.
- [ ] `/` responde 200.
- [ ] `/Dashboard` sem login redireciona para `/Account/Login` (não devolve 401 em branco).
- [ ] `/sitemap.xml` usa somente o endereço configurado em `Site__BaseUrl`.
- [ ] Resposta não traz cabeçalho `Server`.
- [ ] Tabela `DataProtectionKeys` existe após a migration.
- [ ] Nenhum segredo aparece em log, commit, documentação ou print.

Testes de varredura (ZAP etc.) **somente** contra instância local com dados fictícios. Produção
não é escaneada.
