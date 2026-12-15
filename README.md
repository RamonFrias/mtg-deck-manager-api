# MTG Deck Manager · API

API do MTG Deck Manager, um app para cadastrar seus decks de Magic: The Gathering, lembrar o que tem em cada um e, em breve, compartilhar com a sua comunidade para todo mundo ver os decks de todo mundo.

O frontend web fica em [mtg-deck-manager-web](https://github.com/RamonFrias/mtg-deck-manager-web). Esta API também vai atender um app mobile no futuro.

> Projeto em construção. Veja o [roadmap](#roadmap).

## Stack

| Camada | Tecnologia |
|---|---|
| API | ASP.NET Core 10 (Minimal APIs), OpenAPI + Scalar |
| Dados | EF Core 10 + MySQL 8 (provider oficial `MySql.EntityFrameworkCore`) |
| Autenticação | ASP.NET Core Identity, login por nome de usuário, cookie HttpOnly |
| Testes | xUnit v3, WebApplicationFactory e MySQL de verdade nos testes de integração (Testcontainers) |
| CI | GitHub Actions |

As decisões e o porquê de cada uma estão em [docs/adr](docs/adr).

## Estrutura

```
src/
  MtgDecks.Domain          regras de negócio (deck, formatos, limites)
  MtgDecks.Application     casos de uso
  MtgDecks.Infrastructure  EF Core, MySQL, Identity, Scryfall
  MtgDecks.Api             endpoints HTTP
tests/
docs/adr/                  decisões de arquitetura
docker-compose.yml         MySQL opcional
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

### 2. Connection string (fica fora do Git)

```bash
dotnet user-secrets set "ConnectionStrings:MtgDecks" "Server=localhost;Port=3306;Database=mtgdecks;User=mtgdecks;Password=<sua senha>" --project src/MtgDecks.Api
```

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

### Testes

```bash
dotnet test --solution MtgDecks.slnx
```

Os testes de integração sobem um MySQL 8.4 num container, então precisam do Docker rodando. Não usam o seu banco local.

## Roadmap

- [x] Fundação: solução .NET, CI
- [x] Autenticação: cadastro, login e logout por nome de usuário
- [x] Decks: criar, editar, excluir e ver; formatos com regras de limite; deck público ou privado
- [x] Cartas: autocomplete e validação pela Scryfall
- [x] Comunidade: ver os decks públicos de outros jogadores
- [ ] Autenticação por token para o app mobile
- [ ] Deploy: proxy reverso com HTTPS e `ForwardedHeaders` (o limite de requisições por IP depende disso)
- [ ] Importar e exportar lista no formato do MTG Arena

## Contribuindo

Toda mudança entra por pull request na `main`, com o CI verde. Mensagens de commit seguem [Conventional Commits](https://www.conventionalcommits.org/pt-br/).

## Aviso legal

MTG Deck Manager é um projeto de fãs, sem vínculo com a Wizards of the Coast. Magic: The Gathering é marca registrada da Wizards of the Coast LLC. Dados de cartas fornecidos pela [Scryfall](https://scryfall.com).

## Licença

[MIT](LICENSE)
