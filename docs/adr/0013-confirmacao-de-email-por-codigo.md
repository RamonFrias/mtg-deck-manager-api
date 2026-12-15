# 0013 · Confirmação de e-mail por código

**Status:** aceito · 2026-12-15 · complementa o [0007](0007-regras-de-conta.md)

## Contexto

O ADR 0007 tornou o e-mail obrigatório e único, mas nunca conferia se ele era de quem se cadastrou: qualquer um podia ocupar o e-mail de outra pessoa, e a recuperação de senha (futura) mandaria o link para um endereço nunca confirmado. O Ramon decidiu:

- a conta só entra **depois** de confirmar o e-mail: login por cookie e token do app ficam bloqueados até lá;
- a confirmação é por um **código** digitado no app (web e mobile usam a mesma tela; link exigiria abrir o navegador no celular);
- o envio é por **SMTP configurável**; em desenvolvimento o e-mail não sai: vai para uma pasta e para o log.

## Decisão

### Regras do código (Domain, `EmailConfirmationCode`)

| Regra | Valor |
|---|---|
| Formato | **6 dígitos**, com zeros à esquerda, sorteados com `RandomNumberGenerator.GetInt32` (sem o viés do `% 1000000`) |
| Validade | **15 minutos** a partir do envio |
| Tentativas | **5** por código; a 5ª errada invalida o código (só um código novo serve) |
| Reenvio | no mínimo **60 segundos** depois do último envio; o código novo **invalida o anterior** e zera as tentativas |

### Rotas

| Rota | Entrada | Saída |
|---|---|---|
| `POST /api/auth/register` | `userName`, `email`, `password` | 201 `UserResponse` com `emailConfirmed: false`, **sem cookie**; envia o código. Erros como antes (400, 409) |
| `POST /api/auth/confirm-email` | `userName`, `code` | 200 `UserResponse` com `emailConfirmed: true` **e sessão por cookie** (como o login sem "lembrar de mim"); 400 |
| `POST /api/auth/confirm-email/resend` | `userName` | **202 sempre**, sem corpo; 400 só se `userName` vier vazio |
| `POST /api/auth/login` e `POST /api/auth/token` | como antes | senha certa e e-mail não confirmado: **403** ProblemDetails, `title` "Confirme seu e-mail para entrar.", extensão `code: "email_not_confirmed"` |

- `UserResponse` ganha `emailConfirmed`. É um campo novo: o contrato continua compatível.
- **Uma resposta só para a confirmação que falha:** código errado, expirado ou esgotado, fora do formato, usuário inexistente e conta já confirmada respondem 400 com `errors.code = ["Código inválido ou expirado. Peça um novo código."]`. Assim a rota não serve para descobrir contas.
- **Conta bloqueada por senhas erradas (ADR 0007) também confirma e entra:** o bloqueio protege a senha, e quem tem o código provou que lê o e-mail da conta.
- **Conta já confirmada:** o código é apagado na confirmação, então qualquer código (até o que valia) dá o mesmo 400. Quem já confirmou entra pelo login.
- **O 403 só vem depois da senha certa.** Senha errada continua com o 401 genérico do ADR 0007, e conta bloqueada também. Quem não sabe a senha não descobre se a conta existe nem se falta confirmar.
- O reenvio não diz nada: 202 para conta inexistente, já confirmada, dentro dos 60 segundos ou enviado de fato.
- As duas rotas novas entram no limite de requisições do cadastro e do login (10 por minuto por IP).

### Identity

- `SignIn.RequireConfirmedEmail = true`, e o `EmailConfirmed` do Identity é o campo de "confirmado".
- O `SignInManager.CheckPasswordSignInAsync` recusa a conta não confirmada **antes** de conferir a senha. Usá-lo daria uma resposta diferente para quem não sabe a senha. Por isso o `AccountService` faz o mesmo passo a passo na ordem certa: bloqueio, senha (`CheckPasswordAsync`; erro conta para o bloqueio com `AccessFailedAsync`), zera o contador e só então `CanSignInAsync`, que aplica o `RequireConfirmedEmail`. Login por cookie e token usam o mesmo método, então os dois respondem o 403.

### Onde o código fica: tabela própria

Tabela `EmailConfirmationCodes`, com chave primária `UserId` (FK para `Users`, em cascata): `CodeHash` (`binary(32)`), `SentAt`, `ExpiresAt` e `Attempts`. A linha existe só enquanto a conta não confirmou; a confirmação a apaga.

- **Um código por usuário pela chave primária:** o reenvio sobrescreve a linha, e "o código novo invalida o anterior" não depende de lembrar de apagar nada.
- **Só o hash:** HMAC-SHA256 do código com o id do usuário como chave, comparado em tempo constante (`CryptographicOperations.FixedTimeEquals`). O mesmo código em contas diferentes dá hashes diferentes.
- **Tentativas atômicas:** cada tentativa primeiro consome uma vez num `UPDATE ... SET Attempts = Attempts + 1 WHERE UserId = ? AND CodeHash = ? AND Attempts < 5` e só depois compara. Tentativas simultâneas não se perdem (no login, elas se perdiam no `ConcurrencyStamp`, ADR 0007), e a que passaria do limite nem compara. O `CodeHash` na condição garante que a tentativa vale contra o código lido, e não contra um que um reenvio acabou de gravar.
- **Reenvio atômico:** o código novo só é gravado se o anterior ainda é o lido (`WHERE CodeHash = ?`); de dois reenvios simultâneos, só um envia.
- **Confirmação:** grava `EmailConfirmed` (e um `ConcurrencyStamp` novo) direto no banco, e não pelo `UserManager.UpdateAsync`, que falharia por concorrência se um login errado mudasse o usuário no meio, depois de o código já ter sido aceito.
- As datas usam a coluna `datetime` do projeto (precisão de segundo, arredondada pelo MySQL). As bordas de 15 minutos e 60 segundos podem variar em até meio segundo.

### Envio do e-mail

- `IConfirmationCodeSender` na Application. Na Infrastructure, a implementação **põe o código numa fila em memória** (`Channel`), e um `BackgroundService` monta e envia o e-mail um por vez. O cadastro e o reenvio não esperam o SMTP e não falham se ele estiver fora do ar. Sem isso, o reenvio demoraria centenas de milissegundos (o SMTP) só quando a conta existe.
- Duas saídas, por `Email:Mode`:
  - **`Arquivo`** (padrão em Development e Testing): grava o `.eml` em `Email:PickupDirectory` (padrão `emails/` no content root, `src/MtgDecks.Api/emails/` ao rodar local, fora do Git). Só em Development o código também vai para o log.
  - **`Smtp`**: MailKit 5.1.0. Configuração `Email:From`, `Email:Smtp:Host`, `Port` (padrão 587), `UseStartTls` (padrão `true`, exige STARTTLS e falha se o servidor não oferecer; `false` é TLS direto na porta 465, e em outra porta é sem TLS, aceito só em Development e Testing, para um servidor de teste local), `UserName` e `Password`. A senha só por variável de ambiente ou user-secrets.
- **Fora de Development e Testing**, sem `Email:Mode` e `Email:From` a API não sobe. Valor inválido (modo, remetente, porta, `UseStartTls`, usuário sem senha) impede a subida em qualquer ambiente, com a mensagem do que configurar. O modo `Arquivo` explícito é aceito fora de Development (útil numa homologação), mas nunca escreve o código no log.
- O e-mail tem texto e HTML, em português, com o código, a validade e o nome de usuário (codificado no HTML); nenhum outro dado da conta. O código não vai no assunto, para não aparecer na notificação do celular.
- Falha de envio vai para o log sem o código; da recusa do SMTP, só os códigos de status, porque a mensagem do servidor costuma repetir o endereço. A pessoa pede outro código.

### Contas que já existiam

A migration `ConfirmacaoDeEmail` marca como confirmadas todas as contas existentes. O app ainda não foi publicado; só há contas de teste, que perderiam o acesso. O `Down` apaga a tabela, mas não desfaz a marcação.

## Alternativas

- **Colunas novas na tabela `Users`:** sem tabela nova, mas mistura um estado temporário com o usuário do Identity e deixa colunas vazias para sempre depois da confirmação. Na tabela própria, a linha some ao confirmar e a chave primária garante um código por usuário.
- **Token do Identity (`GenerateEmailConfirmationTokenAsync` ou o `UserTokens`):** o token padrão é longo (link, não código) e não tem contador de tentativas; o provedor de 6 dígitos (TOTP) depende do security stamp e de janelas de tempo, sem limite de tentativas nem "o novo invalida o anterior".
- **Link em vez de código:** no celular, o link abre o navegador, e não o app. O código serve aos dois clientes com a mesma tela.
- **Envio síncrono no request:** mais simples de testar, mas o cadastro falharia (ou demoraria) com o SMTP lento ou fora do ar, e o tempo do reenvio revelaria se a conta existe.
- **Fila persistente (tabela de saída ou broker):** não perde envios quando a API reinicia, mas é infraestrutura a mais para um e-mail que a pessoa pode pedir de novo em 60 segundos.
- **Hash com uma chave secreta do servidor (pepper):** 6 dígitos são só um milhão de possibilidades; quem ler o banco descobre o código pelo hash de qualquer jeito, com ou sem o id do usuário na chave. Uma chave secreta impediria isso, mas o código vale 15 minutos, e quem lê o banco já tem acesso a muito mais.

## Consequências

- Uma conta nova não entra até confirmar o e-mail. O cliente web e o mobile precisam da tela do código: depois do cadastro e quando o login ou o token responderem 403 com `email_not_confirmed`.
- **Mudança de comportamento** no cadastro: ele não abre mais sessão. O contrato (campos e rotas) continua compatível, mas o web que esperava o cookie depois do cadastro precisa do PR correspondente.
- **Tempo de resposta:** a confirmação e o reenvio fazem mais consultas ao banco quando a conta existe e está pendente (alguns milissegundos), como a diferença entre senha errada e usuário inexistente aceita no ADR 0007. O limite por IP torna a medição impraticável; o envio, que é o que demora, fica fora da requisição.
- **Atrapalhar a confirmação de outra pessoa:** o nome de usuário é público (aparece na comunidade), e qualquer um pode pedir um código novo a cada 60 segundos ou esgotar as 5 tentativas do código atual, e o dono precisa pedir outro. Não dá acesso à conta. Se virar abuso, limitar reenvios e tentativas por conta, e não só por IP.
- Força bruta do código: 5 tentativas por código e um código por minuto dão no máximo 7.200 palpites por dia numa conta não confirmada (cerca de 0,7% de chance por dia, contra um milhão de códigos), além do limite por IP. O ganho é pequeno (uma conta recém-criada, sem decks), e cada código novo vai para o e-mail do dono. Se incomodar, limitar os reenvios por dia ou bloquear a conta depois de N códigos esgotados.
- Contas nunca confirmadas ocupam o nome e o e-mail para sempre. Falta uma limpeza periódica das não confirmadas depois de alguns dias (job futuro, junto com o dos refresh tokens).
- O cadastro continua dizendo quando o nome ou o e-mail já estão em uso (ADR 0007). Com o envio de e-mail pronto, ele pode passar a responder sempre igual e avisar por e-mail; fica para depois.
- A fila é em memória: o que estiver nela quando a API parar se perde, e com várias instâncias cada uma tem a sua (tudo bem: o código está no banco, e qualquer instância confere). Se o volume crescer, trocar por uma tabela de saída.
- Em produção, a API precisa de saída para o servidor SMTP (no compose, pela rede `proxy`) e de um remetente autorizado no provedor (SPF e DKIM), senão o e-mail cai no spam.
- A recuperação de senha (futura) pode reaproveitar o envio e o modelo do código, com outro propósito.
