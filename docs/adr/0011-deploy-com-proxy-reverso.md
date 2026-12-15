# 0011 · Deploy com Docker Compose e Caddy como proxy reverso

**Status:** aceito · 2026-12-15

## Contexto

O ADR 0006 decidiu que, em produção, web e API ficam no mesmo domínio (web em `/`, API em `/api`) atrás de um proxy reverso. O ADR 0003 depende disso: o cookie de sessão é `HttpOnly`, `Secure` e `SameSite=Strict`, então exige HTTPS e uma origem só. O ADR 0007 deixou para o deploy o `ForwardedHeaders`: sem ele, a API enxerga todas as requisições com o IP do proxy, e o limite de 10 cadastros ou logins por minuto por IP vira um limite para o site inteiro.

Ainda não há provedor escolhido. O Ramon pediu só a preparação: imagens, compose de produção, proxy com HTTPS e um guia, genéricos para qualquer VPS com Docker. Publicar fica com ele.

## Decisão

### Topologia

Um `docker compose` (`deploy/docker-compose.prod.yml`) numa VPS, com quatro serviços:

| Serviço | Imagem | Portas | Redes |
|---|---|---|---|
| `caddy` | `caddy:2` | 80 e 443 (TCP e UDP), as únicas publicadas | `proxy`, `estaticos` |
| `api` | `Dockerfile` deste repositório | 8080, só interna | `proxy`, `dados` |
| `web` | `Dockerfile` do repositório web (Caddy servindo o `dist/`) | 8080, só interna | `estaticos` |
| `mysql` | `mysql:8.4`, volume próprio | nenhuma | `dados` (sem saída para a internet) |

- **Caddy na frente:** certificado do Let's Encrypt automático e renovado sozinho, HTTP/2 e HTTP/3, compressão e os cabeçalhos de segurança (HSTS, CSP, `X-Content-Type-Options`, `Referrer-Policy`, `X-Frame-Options`). `/api/*` vai para a API **sem tirar o prefixo** (as rotas já são `/api/...`); o resto vai para o web.
- **Segredos só no `deploy/.env`**, fora do Git (o `.gitignore` já cobre). O compose monta a connection string a partir da senha. Nenhum segredo entra nas imagens.
- **Imagens geradas na própria VPS** (`docker compose build`), sem registry por enquanto.

### `ForwardedHeaders`

- A API lê `X-Forwarded-For` e `X-Forwarded-Proto` (`UseForwardedHeaders`, o primeiro middleware, antes de autenticação e rate limiter), com `ForwardLimit = 1`.
- Só confia nesses cabeçalhos vindos de IPs ou redes da configuração: `ForwardedHeaders:KnownProxies` e `ForwardedHeaders:KnownNetworks`. Quando há algo configurado, substitui o padrão (só loopback). Valor inválido impede a API de subir.
- No compose, a rede `proxy` tem sub-rede fixa (`172.30.10.0/24`, ajustável por `REDE_PROXY`) e só o Caddy e a API estão nela; essa é a rede confiável.
- O Caddy, sem `trusted_proxies`, descarta o `X-Forwarded-For` que vem do cliente e manda só o IP que ele viu. Então ninguém escolhe o próprio IP para fugir do limite.

### Chaves do cookie (Data Protection)

O cookie de sessão é cifrado com chaves do ASP.NET Core Data Protection. No container, elas ficariam no sistema de arquivos da própria imagem e sumiriam a cada versão, deslogando todo mundo. A API passa a gravá-las em `DataProtection:KeysPath` quando configurado; a imagem aponta para `/var/lib/mtgdecks/chaves`, num volume.

### Migrations

- **Bundle do EF Core** (`dotnet ef migrations bundle`), gerado num estágio do mesmo `Dockerfile` (`--target migracoes`): um executável que aplica só as migrations pendentes, com trava no banco (`__EFMigrationsLock`).
- Roda como **serviço avulso do compose** (perfil `migracoes`): `docker compose -f docker-compose.prod.yml run --rm migracoes`, **depois do backup** e antes de subir a nova versão da API.
- **A API não aplica migration ao subir.** Motivos: com mais de uma instância, elas disputariam a migração; a API precisaria de permissão de alterar o esquema o tempo todo; e uma migration que falha derrubaria a API num laço de reinício, em vez de falhar num passo visível, com o backup recém-feito.

### Imagens

- **API:** multi-stage, `sdk:10.0` → `aspnet:10.0-noble-chiseled-extra`. Chiseled não tem shell nem gerenciador de pacotes e já roda como o usuário não-root `app`. O "extra" traz o ICU, de que a normalização Unicode dos nomes de usuário precisa (ADR 0007). Porta 8080.
- **Web:** `node:24-slim` para `npm ci && npm run build` → `caddy:2-alpine` com usuário próprio, servindo os estáticos. Arquivos de `/assets` (nome com hash) com cache de um ano `immutable`; `index.html` e o resto com `no-cache`. Rota do React Router cai no `index.html`; arquivo de `/assets` inexistente responde 404.
- O CI dos dois repositórios só **builda** as imagens, sem publicar.

### OpenAPI e Scalar

A API só mapeia `/openapi` e `/scalar` em Development (`Program.cs`). A imagem roda em Production, e esses caminhos nem passam pelo `/api/*` do Caddy: em produção eles caem no web.

## Alternativas

- **nginx:** o mais conhecido, mas o certificado exige certbot e renovação à parte, e a configuração de proxy, cabeçalhos e HTTP/3 é bem mais longa.
- **Traefik:** configuração por labels nos containers, ótimo com muitos serviços e descoberta automática. Para três serviços fixos, o Caddyfile é mais curto e fácil de revisar.
- **PaaS (Azure App Service, Fly.io, Render, Railway):** HTTPS e deploy prontos, mas web e API no mesmo domínio exigem um proxy de qualquer jeito, o MySQL gerenciado custa à parte e o projeto fica preso ao provedor. Pode ser revisto quando houver provedor escolhido.
- **Confiar no `X-Forwarded-For` de qualquer IP:** mais simples, mas qualquer um que alcançasse a API escolheria o próprio IP e anularia o limite de requisições.
- **Migration automática no startup da API:** um passo a menos, com os problemas descritos acima.
- **Script SQL idempotente (`migrations script --idempotent`) aplicado pelo cliente do MySQL:** dá para revisar o SQL antes, mas exige mais um passo de geração e não tem a trava do bundle. Continua útil para revisar o que uma migration vai fazer.
- **Imagem `aspnet` comum (com shell):** facilita depurar dentro do container e permitiria um `HEALTHCHECK` com `curl`, ao custo de uma superfície de ataque maior.

## Consequências

- Tudo que vai para a VPS está versionado e roda com um `docker compose`; trocar de VPS é copiar o `.env` e os backups.
- O deploy de uma versão nova tem três passos (build, backup + migrations, `up -d`), descritos no README. Esquecer as migrations deixa a API com o esquema antigo: os erros aparecem nos logs.
- As chaves do Data Protection ficam sem criptografia no volume `api-chaves`. Quem tem acesso ao disco da VPS já tem acesso ao banco; se isso mudar (ex.: backup do volume fora da VPS), cifre as chaves com certificado.
- Com IPv6 na VPS, o proxy de portas do Docker pode entregar ao Caddy o IP do gateway em vez do IP do cliente. Nesse caso, ative IPv6 no Docker ou desative o `userland-proxy`.
- A trava de login e o rate limiter são por instância (ADR 0007). Escalar a API para mais de um container exige revisar os dois, as chaves (já compartilháveis pelo volume) e a rede confiável.
- Quando o app passar a mostrar imagens externas (cartas da Scryfall), a CSP do `deploy/Caddyfile` precisa liberar o domínio em `img-src`.
- Com um registry no futuro, o compose troca `build` por `image` com a tag publicada, e o CI passa a publicar.
