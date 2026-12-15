# 0010 · Token JWT com refresh token para o app mobile

**Status:** aceito · 2026-12-15 · complementa o [0003](0003-autenticacao-identity-cookie.md)

## Contexto

O ADR 0003 escolheu sessão em cookie HttpOnly para o web, servido na mesma origem da API. Ele e o ADR 0006 já previam que, quando surgisse o app mobile, a API ganharia autenticação por token **ao lado do cookie**: app nativo não lida bem com cookie, não está na mesma origem e pode guardar um segredo no armazenamento seguro do aparelho (Keychain, Keystore).

As regras de conta do ADR 0007 continuam valendo para o app: mesma resposta para usuário inexistente, senha errada e conta bloqueada, bloqueio depois de 5 erros, um login por vez por usuário, senha acima de 128 caracteres recusada sem hash e limite de requisições por IP.

## Decisão

### Dois tokens

- **Access token:** JWT assinado com HS256, válido por **15 minutos**, enviado em `Authorization: Bearer <token>`. Claims mínimas:
  - `sub`: id do usuário;
  - `name`: nome de usuário;
  - `jti`: id único do token;
  - `sst`: SHA-256 do security stamp do Identity;
  - `iss`, `aud`, `iat`, `nbf` e `exp`.
- **Refresh token:** 32 bytes aleatórios em Base64 URL, opaco (não é JWT), válido por **30 dias** a partir da última troca. O banco guarda só o SHA-256, na tabela `RefreshTokens`.

### Rotas

| Rota | Entrada | Saída |
|---|---|---|
| `POST /api/auth/token` | `userName`, `password` | 200 `{ tokenType, accessToken, expiresIn, refreshToken }`; 400; 401 igual ao login por cookie; 429 |
| `POST /api/auth/token/refresh` | `refreshToken` | 200 com um par novo; 400; 401 |
| `POST /api/auth/token/revoke` | `refreshToken` | 204, mesmo para token desconhecido; 400 |

- O formato da resposta é o do `AccessTokenResponse` do Identity. `expiresIn` vem em segundos, para o app não depender do relógio do aparelho.
- As respostas com token levam `Cache-Control: no-store`.
- `/token` reaproveita o `AccountService` do login por cookie (`CheckCredentialsAsync`), com todas as proteções do ADR 0007, e divide com o cadastro e o login o mesmo limite de requisições.
- O 401 do refresh é um só, qualquer que seja o motivo (token desconhecido, expirado, revogado ou reusado): em todos os casos, o app pede usuário e senha de novo.

### Rotação e reuso

- Cada refresh marca o token como usado e entrega outro da **mesma família**. A família nasce em cada `/token`: celular e tablet têm famílias diferentes.
- Usar de novo um token já trocado é **reuso**, sinal de que ele vazou. A família inteira é revogada, e quem estiver com ela (o app legítimo ou o ladrão) precisa entrar de novo.
- A troca é atômica: um `UPDATE ... WHERE UsedAt IS NULL` decide quem ganha. Duas trocas simultâneas do mesmo token contam como reuso.
- Família revogada é família com algum token revogado. Um token criado numa troca que correu em paralelo com a revogação também não vale.
- `/revoke` é o logout do app: revoga a família do token. O access token continua valendo até expirar (no máximo 15 minutos).

### Security stamp

- O refresh token guarda o hash do security stamp de quando foi emitido. Se o stamp mudou (o Identity o troca na troca e na recuperação de senha), a troca é recusada e a família, revogada.
- O access token é conferido contra o banco a cada requisição: o usuário precisa existir e o `sst` precisa bater com o stamp atual. Sem isso, uma senha trocada deixaria o token antigo valendo por até 15 minutos.
- O JWT leva só o hash do stamp. O payload de um JWT é legível por quem tem o token, e o stamp em si alimenta os códigos de segurança do Identity.
- **Gancho para a troca de senha**, que ainda não existe: o `TokenService.RevokeAllAsync(userId)` revoga todos os refresh tokens do usuário. O endpoint de troca ou recuperação de senha deve chamá-lo depois de mudar a senha. O stamp já impede o uso dos tokens antigos; a chamada deixa isso explícito no banco.

### Cookie ou Bearer

- O esquema padrão é um *policy scheme* que escolhe pelo cabeçalho `Authorization`:
  - com `Bearer`, vale só o JWT: a requisição não lê nem renova o cookie, e sem login responde 401 com `WWW-Authenticate: Bearer`, sem redirecionar;
  - sem o cabeçalho, vale o cookie do web, como antes.
- Os endpoints protegidos (`RequireAuthorization()`) aceitam os dois.
- O token vira o mesmo `ClaimsPrincipal` do cookie (`IUserClaimsPrincipalFactory`): os endpoints leem o usuário do mesmo jeito (`ClaimTypes.NameIdentifier`).

### Chave de assinatura

- Vem de `Jwt:SigningKey`, em Base64, com no mínimo 256 bits, só por user-secrets ou variável de ambiente (`Jwt__SigningKey`). Nunca no repositório.
- Fora de Development e Testing, a API não sobe sem a chave, com chave curta ou com chave fora do Base64.
- Em Development e Testing sem chave, a API gera uma aleatória a cada subida: os access tokens deixam de valer quando ela reinicia. Os refresh tokens ficam no banco e continuam valendo.
- `Jwt:Issuer`, `Jwt:Audience`, `Jwt:AccessTokenMinutes` e `Jwt:RefreshTokenDays` são configuráveis. Os padrões são `mtg-deck-manager-api`, `mtg-deck-manager-mobile`, 15 e 30.
- A tolerância de relógio na validação é de 30 segundos; o padrão do .NET, de 5 minutos, é um terço da vida do token.

## Alternativas

- **Bearer token opaco do Identity (`AddBearerToken`, o do `MapIdentityApi`):** pronto e com refresh, mas o token é cifrado com o Data Protection, então as chaves do Data Protection precisam ser persistidas e compartilhadas entre instâncias. O refresh token não fica no banco: não há rotação com detecção de reuso nem como revogar um aparelho. O formato também é proprietário do ASP.NET.
- **JWT sem refresh token:** mais simples, mas força escolher entre token longo (roubado, vale por dias) e login frequente no app.
- **Refresh token em JWT:** dispensa o banco na validação, mas não pode ser revogado nem ter o reuso detectado sem guardar estado. Guardando estado, um valor aleatório e o hash dele bastam.
- **Assinatura assimétrica (RS256/ES256):** útil quando outros serviços validam o token só com a chave pública. Aqui quem emite e quem valida é a mesma API. Se surgir outro serviço, troca-se a chave sem mudar o app.
- **Não conferir o access token contra o banco:** um acesso a menos por requisição, ao custo de uma senha trocada não derrubar o token na hora. A consulta é pela chave primária; se pesar, um cache curto resolve.
- **Limite de requisições também no refresh e no revoke:** o refresh token tem 256 bits, então adivinhar é inviável. Um limite por IP derrubaria usuários atrás do mesmo NAT de operadora, que renovam a cada 15 minutos.

## Consequências

- O app mobile passa a ter login próprio sem mudar nada no web: as rotas são novas, o contrato é compatível e o cookie continua igual.
- O app precisa guardar o refresh token no armazenamento seguro do aparelho e **serializar as renovações**. Duas renovações em paralelo com o mesmo token contam como reuso e derrubam a sessão.
- Cada requisição com Bearer faz uma consulta ao banco (usuário e stamp). É o mesmo custo do `/me`.
- A tabela `RefreshTokens` cresce a cada login e a cada troca. Falta uma limpeza periódica das linhas expiradas ou revogadas há mais de 30 dias (job futuro).
- Com várias instâncias, todas precisam da mesma `Jwt:SigningKey`. A troca de chave derruba os access tokens em uso (no máximo 15 minutos); os refresh tokens continuam valendo.
- A detecção de reuso tem falso positivo se o app perder a resposta de um refresh (queda de rede depois de a API trocar o token): o app tenta de novo com o token antigo e precisa entrar de novo. É o preço da detecção; se incomodar, um período de graça curto para o token anterior pode entrar depois.
- Quando o app for publicado, as rotas passam a ser versionadas (`/api/v1`), como prevê o ADR 0006.
