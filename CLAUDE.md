# MTG Deck Manager API · instruções para o Claude

API do app para cadastrar decks de Magic (.NET 10 + MySQL). Repositório **público**: nada de segredo, dado pessoal ou nome de cliente no código, em commit ou em PR.

O frontend web fica em outro repositório, o [mtg-deck-manager-web](https://github.com/RamonFrias/mtg-deck-manager-web) (ADR 0006). Esta API serve o web e, no futuro, um app mobile. O contrato entre eles é o OpenAPI publicado em `/openapi/v1.json`.

## Fluxo de trabalho

- Nada entra na `main` sem PR. Fluxo: branch → commits → push da branch → PR → o Ramon revisa e faz o merge no GitHub. Nunca fazer merge, nunca ativar auto-merge, nunca push direto na `main`.
- Commits em Conventional Commits, em português: `feat(decks): ...`, `fix(auth): ...`, `chore: ...`.
- Decisão de arquitetura nova ou alterada → ADR em `docs/adr` (skill `adr`). As decisões que valem para o produto todo (regras de negócio, autenticação) ficam aqui.
- **Mudança de contrato:**
  - mudança que quebra quem já consome a API (remover ou renomear campo ou rota, trocar tipo) precisa ser avisada no PR;
  - o repositório web precisa de um PR correspondente;
  - prefira mudanças compatíveis: adicionar campo opcional ou rota nova.
- Antes de criar hooks, skills ou agents novos: listar a proposta numerada e esperar o Ramon escolher.

## Arquitetura

Clean Architecture enxuta, monólito (ADR 0001):

- `MtgDecks.Domain`: entidades e regras (limites por formato, 4 cópias, cores). Não referencia nenhum outro projeto nem pacote de framework.
- `MtgDecks.Application`: casos de uso. Referencia só o Domain. Acesso a dados por interfaces.
- `MtgDecks.Infrastructure`: EF Core + MySQL (`MySql.EntityFrameworkCore`, ADR 0002), Identity, cliente da Scryfall.
- `MtgDecks.Api`: Minimal APIs agrupadas em `Endpoints/*Endpoints.cs`, erros em ProblemDetails.

Regra de negócio sempre no Domain, nunca no endpoint nem nos clientes. Web e mobile podem repetir validações só para dar feedback rápido.

## Regras do domínio já decididas

- Cores: Branco, Azul, Preto, Vermelho, Verde (enum `[Flags]` `DeckColors`); nenhuma cor = incolor. **Calculadas pelas cartas** (ADR 0009): no Commander, a identidade do comandante; nos outros, as cores do deck principal.
- Cada deck tem um formato com regras próprias, todas no ADR 0005 (tabela de formatos). Resumo:
  - formatos de 60 cartas têm **mínimo** de 60, sideboard até 15 e até 4 cópias;
  - Commander tem exatamente 100 cartas, é singleton e não tem sideboard;
  - Limitado tem mínimo de 40; Casual não tem regras.
- Terrenos básicos são ilimitados em todos os formatos, inclusive no Commander.
- Bloqueiam o salvamento: passar de algum máximo (deck, sideboard, cópias, singleton).
- Só avisam: ficar abaixo do mínimo (deck incompleto) e o que depende da Scryfall (legalidade, Pauper só comuns, identidade de cor no Commander).
- Zonas: deck principal, sideboard e comandante (1 carta, conta nas 100 do Commander; ADR 0009).
- Deck público ou privado; só o dono edita ou exclui.
- Nome da carta com autocomplete da Scryfall, sempre via esta API (skill `scryfall`). As cartas chegam pelo nome; a API completa os dados pela Scryfall e, se ela estiver fora do ar, salva assim mesmo com aviso.
- Comunidade: lista dos decks públicos com filtros por formato, cor, nome do deck e dono (ADR 0009).
- Importar e exportar no formato de texto do MTG Arena (`ArenaDeckList`, ADR 0012): a importação passa pelas mesmas regras do cadastro.
- Conta (ADR 0007 e 0008): nome de usuário até 50 caracteres, qualquer caractere visível (invisíveis e de controle recusados, exceto os que formam emojis), sem espaços nas pontas e sem diferenciar maiúsculas (acentos diferenciam); e-mail obrigatório e único; senha com 8 ou mais caracteres, maiúscula, minúscula, número e caractere especial; 5 erros bloqueiam por 5 minutos. As regras ficam em `AccountRules` (Domain); o Identity as usa pelos validadores da Infrastructure.
- Confirmação de e-mail (ADR 0013): a conta só entra (cookie ou token) depois de confirmar o e-mail com um código de 6 dígitos (15 minutos, 5 tentativas, reenvio a cada 60 s, o novo invalida o anterior; regras em `EmailConfirmationCode`, no Domain). O cadastro não abre sessão; `POST /api/auth/confirm-email` abre. Login e token com senha certa e e-mail não confirmado respondem 403 com `code: "email_not_confirmed"`; senha errada continua com o 401 genérico. Respostas de confirmação e reenvio nunca revelam se a conta existe.
- Autenticação (ADR 0003 e 0010): web por cookie HttpOnly; app mobile por `POST /api/auth/token` (JWT de 15 min + refresh token de 30 dias, trocado a cada uso; reuso revoga a família). Os endpoints protegidos aceitam os dois (o esquema escolhe pelo cabeçalho `Authorization: Bearer`). Chave em `Jwt:SigningKey` (user-secrets ou variável de ambiente, Base64, 256 bits ou mais).

## Comandos

```bash
dotnet build MtgDecks.slnx
dotnet test --solution MtgDecks.slnx           # Microsoft.Testing.Platform (global.json)
dotnet tool run dotnet-ef migrations add <Nome> --project src/MtgDecks.Infrastructure --startup-project src/MtgDecks.Api --output-dir Persistence/Migrations
node --test .claude/hooks/tests/hooks.test.js  # testes dos hooks
```

Gotchas:

- `dotnet test` usa o Microsoft.Testing.Platform: passe `--solution`/`--project` e não use `--nologo`.
- Connection string só via `dotnet user-secrets` (chave `ConnectionStrings:MtgDecks`). O MySQL local roda na 3306; o do docker-compose, na 3307.
- Os testes de integração usam MySQL 8.4 no Testcontainers (`MySqlFixture`, compartilhado pela assembly): precisam do Docker. Use nomes únicos por teste, porque o banco é um só.
- E-mail (ADR 0013): em Development ele não sai da máquina (`Email:Mode = Arquivo`): o código aparece no log da API (`[só em Development] Código de confirmação de ...`) e o `.eml` fica em `src/MtgDecks.Api/emails/` (fora do Git). Fora de Development e Testing, a API não sobe sem `Email:Mode` (`Smtp` em produção; `Arquivo` explícito só numa homologação) e `Email:From`, nem com SMTP sem TLS; no modo Smtp, `Email:Smtp:Host` é obrigatório. Senha do SMTP só por variável de ambiente ou user-secrets.
- Nos testes, o envio do código é o `FakeConfirmationCodeSender` (`db.Factory.Emails`, guarda o último código por usuário), e as contas são criadas já confirmadas pelos helpers de `Contas` (`CadastrarConfirmado`). Para testar expiração e reenvio, use o `RelogioDeTeste` num `WithWebHostBuilder` (não troque o relógio do factory compartilhado). As datas no banco têm precisão de segundo: não teste exatamente na borda.
- Nos testes, o `ICardCatalog` é o `FakeCardCatalog` (cartas em memória; um nome com `scryfall-fora` simula a Scryfall fora do ar). O cliente de verdade é testado com as respostas gravadas em `tests/MtgDecks.Api.Tests/Fixtures/scryfall/`.
- O provider da Oracle ignora o `UseCollation` do EF na hora de gerar o SQL: use `ForMySQLHasCollation`. A collation padrão do MySQL 8 ignora acentos e maiúsculas; confira a migration com `migrations script`.
- `migrations add`/`remove` não precisam de banco, mas precisam de connection string: sem user-secrets, passe uma fictícia sem senha pela variável `ConnectionStrings__MtgDecks`; o `remove` tenta conectar se não tiver `--force`.
- A API roda em http://localhost:5080; o web em dev (porta 5173) repassa `/api` para ela.
- Deploy (ADR 0011, seção "Deploy" do README): `Dockerfile` (alvos `api` e `migracoes`) e `deploy/` (compose de produção, Caddyfile, `.env.example`). Atrás do Caddy, a API só confia em `X-Forwarded-For`/`-Proto` vindos de `ForwardedHeaders:KnownProxies`/`KnownNetworks` (`Hosting/DeployExtensions.cs`, `UseForwardedHeaders` é o primeiro middleware); nos testes, o IP remoto vem de um `IStartupFilter` (`ForwardedHeadersTests`). Migrations em produção só pelo bundle (`run --rm migracoes`), nunca no startup.

## Configuração do Claude Code neste repositório

- Hooks em `.claude/hooks` (descritos no README de lá). Bloqueiam segredos, push/commit na `main`, comandos destrutivos e edição de migration já mesclada; formatam o C# ao editar; compilam e rodam os testes do Domain ao encerrar.
- Skills em `.claude/skills`: novo-endpoint, nova-entidade, nova-migration, novo-formato, scryfall, rodar-local, entregar, adr.
- Agents em `.claude/agents`: arquiteto, qa, seguranca.
