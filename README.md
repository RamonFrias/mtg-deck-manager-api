# MTG Deck Manager · API

API do MTG Deck Manager, um app para cadastrar seus decks de Magic: The Gathering, lembrar o que tem em cada um e, em breve, compartilhar com a sua comunidade para todo mundo ver os decks de todo mundo.

O frontend web fica em [mtg-deck-manager-web](https://github.com/RamonFrias/mtg-deck-manager-web). Esta API também vai atender um app mobile no futuro.

> Projeto em construção. Veja o [roadmap](#roadmap).

## Stack

| Camada | Tecnologia |
|---|---|
| API | ASP.NET Core 10 (Minimal APIs), OpenAPI + Scalar |
| Dados | EF Core 10 + MySQL 8 (provider oficial `MySql.EntityFrameworkCore`) |
| Autenticação | ASP.NET Core Identity, login por nome de usuário: cookie HttpOnly no web, JWT com refresh token no app mobile; e-mail confirmado por código |
| E-mail | MailKit (SMTP); em desenvolvimento, arquivos `.eml` numa pasta local |
| Testes | xUnit v3, WebApplicationFactory e MySQL de verdade nos testes de integração (Testcontainers) |
| CI | GitHub Actions |

As decisões e o porquê de cada uma estão em [docs/adr](docs/adr).

## Estrutura

```
src/
  MtgDecks.Domain          regras de negócio (deck, formatos, limites)
  MtgDecks.Application     casos de uso
  MtgDecks.Infrastructure  EF Core, MySQL, Identity, Scryfall, e-mail
  MtgDecks.Api             endpoints HTTP
tests/
docs/adr/                  decisões de arquitetura
docker-compose.yml         MySQL opcional para desenvolvimento
Dockerfile                 imagens da API e do bundle de migrations
deploy/                    compose de produção, Caddyfile e .env.example
```

## Rodando localmente

Pré-requisitos: [.NET SDK 10](https://dotnet.microsoft.com/download) e MySQL 8 (instalado ou pelo Docker).

### 1. Banco de dados

Com MySQL instalado, crie o banco e um usuário:

```sql
CREATE DATABASE mtgdecks;
CREATE USER 'mtgdecks'@'localhost' IDENTIFIED BY '<uma senha>';
GRANT ALL PRIVILEGES ON mtgdecks.* TO 'mtgdecks'@'localhost';
```

Ou suba pelo Docker (porta 3307): copie `.env.example` para `.env`, preencha as senhas e rode `docker compose up -d`.

### 2. Segredos (ficam fora do Git)

Connection string:

```bash
dotnet user-secrets set "ConnectionStrings:MtgDecks" "Server=localhost;Port=3306;Database=mtgdecks;User=mtgdecks;Password=<sua senha>" --project src/MtgDecks.Api
```

Chave de assinatura do token do app mobile (`Jwt:SigningKey`, ADR 0010): 32 bytes aleatórios (256 bits) em Base64. Gere a sua e grave direto no user-secrets, sem copiar a chave para lugar nenhum:

```bash
# bash (Linux, macOS, Git Bash)
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 32)" --project src/MtgDecks.Api
```

```powershell
# PowerShell
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) --project src/MtgDecks.Api
```

Em Development a chave é opcional: sem ela, a API gera uma aleatória a cada subida, e os access tokens emitidos antes deixam de valer quando ela reinicia. Fora de Development a API não sobe sem a chave; em produção, use a variável de ambiente `Jwt__SigningKey` (a mesma em todas as instâncias).

### 3. Tabelas

```bash
dotnet tool restore
dotnet tool run dotnet-ef database update --project src/MtgDecks.Infrastructure --startup-project src/MtgDecks.Api
```

### 4. API

```bash
dotnet run --project src/MtgDecks.Api
```

A API sobe em http://localhost:5080:

- documentação interativa: http://localhost:5080/scalar;
- contrato OpenAPI: http://localhost:5080/openapi/v1.json.

Para usar pelo navegador, rode também o [frontend web](https://github.com/RamonFrias/mtg-deck-manager-web).

### E-mail

A conta só entra depois de confirmar o e-mail com um código de 6 dígitos ([ADR 0013](docs/adr/0013-confirmacao-de-email-por-codigo.md)). Em Development nenhum e-mail sai da sua máquina (`Email:Mode` = `Arquivo`, o padrão):

- o código aparece no log da API: `[só em Development] Código de confirmação de <usuário>: 123456`;
- o e-mail inteiro fica em `src/MtgDecks.Api/emails/*.eml` (fora do Git), que abre em qualquer cliente de e-mail.

Para testar o envio de verdade em dev, aponte para um servidor SMTP de teste (por exemplo, o [Mailpit](https://mailpit.axllent.org) no Docker, porta 1025, sem TLS):

```bash
dotnet user-secrets set "Email:Mode" "Smtp" --project src/MtgDecks.Api
dotnet user-secrets set "Email:Smtp:Host" "localhost" --project src/MtgDecks.Api
dotnet user-secrets set "Email:Smtp:Port" "1025" --project src/MtgDecks.Api
dotnet user-secrets set "Email:Smtp:UseStartTls" "false" --project src/MtgDecks.Api
```

| Configuração | Padrão | Uso |
|---|---|---|
| `Email:Mode` | `Arquivo` em Development; **obrigatório** nos outros ambientes | `Smtp` (produção) ou `Arquivo` (fora de Development, só numa homologação: ninguém recebe o código) |
| `Email:From` | `nao-responda@localhost` em Development; **obrigatório** nos outros | remetente, ex.: `MTG Deck Manager <nao-responda@seu-dominio>` |
| `Email:PickupDirectory` | `emails` (relativo ao content root) | pasta dos `.eml` no modo Arquivo |
| `Email:Smtp:Host` | **obrigatório** no modo Smtp | servidor SMTP |
| `Email:Smtp:Port` | `587` | porta |
| `Email:Smtp:UseStartTls` | `true` | `true` exige STARTTLS; `false` é TLS direto na porta 465, ou sem TLS em outra porta (só aceito em Development, para servidor de teste) |
| `Email:Smtp:UserName` e `Email:Smtp:Password` | sem autenticação | a senha só por user-secrets ou variável de ambiente (`Email__Smtp__Password`), nunca no `appsettings` |

Fora de Development, sem essa configuração (ou com valor inválido) a API não sobe e diz o que falta.

### Testes

```bash
dotnet test --solution MtgDecks.slnx
```

Os testes de integração sobem um MySQL 8.4 num container, então precisam do Docker rodando. Não usam o seu banco local.

## Deploy

Pensado para qualquer VPS Linux com Docker e Docker Compose. Web e API ficam no mesmo domínio, atrás do [Caddy](https://caddyserver.com), que cuida do HTTPS: web em `/`, API em `/api`. O porquê de cada escolha está no [ADR 0011](docs/adr/0011-deploy-com-proxy-reverso.md).

```
internet ──443──► caddy ──/api/*──► api ──► mysql
                    └─────── /* ──► web (estáticos)
```

### 1. Servidor e DNS

- Uma VPS com Docker, portas 80 e 443 liberadas no firewall (a 80 é usada pelo Let's Encrypt e redireciona para a 443).
- Um registro DNS `A` (e `AAAA`, se houver IPv6) do domínio apontando para o IP da VPS. O certificado só sai depois que o DNS propagar.

### 2. Código

Clone os dois repositórios lado a lado (o compose procura o web em `../../mtg-deck-manager-web`):

```bash
git clone https://github.com/RamonFrias/mtg-deck-manager-api.git
git clone https://github.com/RamonFrias/mtg-deck-manager-web.git
cd mtg-deck-manager-api/deploy
```

### 3. Configuração

```bash
cp .env.example .env
chmod 600 .env
```

Edite o `.env`: o `DOMINIO`, o SMTP do seu provedor de e-mail (`EMAIL_REMETENTE`, `SMTP_HOST`, `SMTP_USUARIO`, `SMTP_SENHA`; opcionais `SMTP_PORTA` e `SMTP_STARTTLS`) e as duas senhas do MySQL (só letras e números, por exemplo `openssl rand -hex 32`). O `.env` não vai para o Git e é o único lugar com segredos. Sem o SMTP a API não sobe: ela envia o código de confirmação da conta por e-mail ([ADR 0013](docs/adr/0013-confirmacao-de-email-por-codigo.md)). Autorize o remetente no provedor (SPF e DKIM do domínio), senão os e-mails caem no spam. **Troque as senhas antes da primeira subida:** os valores do exemplo são públicos e o compose os aceitaria, e o MySQL grava a senha no volume na primeira vez (trocar depois exige `ALTER USER`).

### 4. Build, migrations e subida

```bash
docker compose -f docker-compose.prod.yml --profile migracoes build
docker compose -f docker-compose.prod.yml run --rm migracoes   # sobe o MySQL e aplica as migrations pendentes
docker compose -f docker-compose.prod.yml up -d
```

Confira com `docker compose -f docker-compose.prod.yml ps` e abra `https://<seu domínio>/api/health`.

A API **não** aplica migrations sozinha ao subir: o serviço `migracoes` (bundle do EF Core) roda só quando chamado, e só aplica o que estiver pendente. Para ver o SQL antes, gere um script na sua máquina: `dotnet tool run dotnet-ef migrations script --idempotent --project src/MtgDecks.Infrastructure --startup-project src/MtgDecks.Api`.

### 5. Nova versão

```bash
git -C .. pull && git -C ../../mtg-deck-manager-web pull
docker compose -f docker-compose.prod.yml --profile migracoes build
# backup (passo 6) antes das migrations
docker compose -f docker-compose.prod.yml run --rm migracoes
docker compose -f docker-compose.prod.yml up -d
```

### 6. Backup do MySQL

O banco fica no volume `mtgdecks_mysql-dados`. Backup lógico, sem parar nada (a senha é lida do próprio container, não aparece no comando):

```bash
docker compose -f docker-compose.prod.yml exec -T mysql \
  sh -c 'exec mysqldump -u root -p"$MYSQL_ROOT_PASSWORD" --single-transaction --routines --triggers mtgdecks' \
  | gzip > backup-mtgdecks-$(date +%F).sql.gz
```

Restaurar:

```bash
gunzip -c backup-mtgdecks-AAAA-MM-DD.sql.gz | docker compose -f docker-compose.prod.yml exec -T mysql \
  sh -c 'exec mysql -u root -p"$MYSQL_ROOT_PASSWORD" mtgdecks'
```

Guarde os backups fora da VPS. Os volumes `mtgdecks_api-chaves` (chaves do cookie de sessão) e `mtgdecks_caddy-dados` (certificados) não precisam de backup: se sumirem, os usuários entram de novo e o Caddy pede outro certificado.

### O que fica protegido

- Só o Caddy publica portas; MySQL, API e web ficam em redes internas do Docker, e o MySQL não tem saída para a internet. A API sai para a internet só pela rede do proxy (é por ela que chega ao servidor SMTP).
- A API lê o IP e o esquema reais do cliente (`X-Forwarded-For`, `X-Forwarded-Proto`) só vindos da rede do proxy. O limite de requisições por IP do login e do cadastro funciona por cliente, não pelo IP do Caddy.
- `/openapi` e `/scalar` não existem em produção (a API só os publica em Development).
- Cabeçalhos de segurança (HSTS, CSP, `nosniff`, `Referrer-Policy`, `X-Frame-Options`) e compressão no `deploy/Caddyfile`.

## Roadmap

- [x] Fundação: solução .NET, CI
- [x] Autenticação: cadastro, login e logout por nome de usuário
- [x] Decks: criar, editar, excluir e ver; formatos com regras de limite; deck público ou privado
- [x] Cartas: autocomplete e validação pela Scryfall
- [x] Comunidade: ver os decks públicos de outros jogadores
- [x] Autenticação por token para o app mobile (JWT + refresh token, ADR 0010)
- [x] Deploy preparado: imagens Docker, proxy reverso com HTTPS (Caddy) e `ForwardedHeaders` (veja [Deploy](#deploy); ainda não publicado)
- [x] Importar e exportar lista no formato do MTG Arena
- [x] Confirmação de e-mail por código, com envio por SMTP (ADR 0013)
- [ ] Recuperação de senha por e-mail

## Contribuindo

Toda mudança entra por pull request na `main`, com o CI verde. Mensagens de commit seguem [Conventional Commits](https://www.conventionalcommits.org/pt-br/).

## Aviso legal

MTG Deck Manager é um projeto de fãs, sem vínculo com a Wizards of the Coast. Magic: The Gathering é marca registrada da Wizards of the Coast LLC. Dados de cartas fornecidos pela [Scryfall](https://scryfall.com).

## Licença

[MIT](LICENSE)
