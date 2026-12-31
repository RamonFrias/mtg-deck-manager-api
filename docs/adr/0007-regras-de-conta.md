# 0007 · Regras de conta: nome de usuário, senha, e-mail e bloqueio

**Status:** aceito · 2026-12-05 · a regra de caracteres do nome de usuário foi complementada pelo [0008](0008-nome-sem-caracteres-invisiveis.md) · complementado pelo [0013](0013-confirmacao-de-email-por-codigo.md): a conta só entra depois de confirmar o e-mail, e o cadastro não faz mais login

## Contexto

O ADR 0003 decidiu usar o Identity com login por nome de usuário e cookie HttpOnly. Faltavam as regras de cada campo da conta, decididas pelo Ramon, e alguns detalhes técnicos de segurança que vêm junto.

## Decisão

### Regras de negócio (decididas pelo Ramon)

| Campo | Regra |
|---|---|
| Nome de usuário | Obrigatório, até **50 caracteres**, **qualquer caractere** (acentos, espaços no meio, emoji). Espaços no começo e no fim são removidos. |
| Unicidade do nome | **Sem diferenciar maiúsculas e minúsculas:** "Ramon", "ramon" e " RAMON " são a mesma conta. |
| Senha | Mínimo de **8 caracteres**, com pelo menos uma letra **maiúscula**, uma **minúscula**, um **número** e um **caractere especial**. |
| E-mail | **Obrigatório e único** (também sem diferenciar maiúsculas e minúsculas), pedido no cadastro. |
| Bloqueio | O padrão do Identity: **5 tentativas erradas** bloqueiam a conta por **5 minutos**. |

O login continua sendo pelo nome de usuário (ADR 0003). O e-mail fica guardado para a recuperação de senha, que entra num PR futuro.

### Detalhes técnicos (decisões de implementação)

- **Os caracteres são contados como a pessoa os vê.** Um emoji vale 1, e não 2 como no `string.Length` do .NET. A contagem é por code point (`Rune`), a mesma do `varchar` do MySQL.
- **A comparação usa a normalização do Identity** (Unicode NFC + maiúsculas invariantes): "José" digitado de duas formas diferentes no teclado vira o mesmo nome.
- **Acentos diferenciam nomes:** "jose" e "josé" são contas diferentes, porque só a diferença de maiúsculas foi decidida. As colunas normalizadas usam a collation binária `utf8mb4_0900_bin`, já que a padrão do MySQL 8 (`utf8mb4_0900_ai_ci`) também ignora acentos.
- **A senha é checada no Domain** (`AccountRules`), com as categorias do Unicode: "Ç" conta como maiúscula e "ç" não conta como caractere especial. O validador padrão do Identity só reconhece A–Z, a–z e 0–9, então foi substituído.
- **Senha com no máximo 128 caracteres.** O hash é caro de propósito; sem limite, uma senha de megabytes vira ataque de negação de serviço. No login, senha maior que isso é recusada sem calcular hash.
- **Os índices únicos ficam no banco**, inclusive o do e-mail (no Identity, o índice do e-mail não é único). Dois cadastros simultâneos com o mesmo nome ou e-mail não passam.
- **O login não revela se o usuário existe:** a mesma resposta para usuário inexistente, senha errada e **conta bloqueada** ("Nome de usuário ou senha inválidos. Depois de 5 tentativas erradas, a conta fica bloqueada por 5 minutos."). Dizer "conta bloqueada" revelaria o nome: um usuário inexistente nunca bloqueia. Quando não há senha de verdade para conferir (usuário inexistente ou bloqueado), um hash é calculado mesmo assim, para o tempo de resposta não denunciar.
- **Um login por vez para cada usuário.** Em paralelo, as tentativas erradas se perdiam no controle de concorrência do Identity (`ConcurrencyStamp`): 10 palpites simultâneos contavam como 1 e o bloqueio não acontecia. A trava é em memória, com 64 faixas fixas.
- **Limite de requisições** nas rotas de cadastro e login: 10 por minuto por IP.
- **O cadastro já faz login.**
- **Sem login, a API responde 401** em vez de redirecionar para uma página de login.

## Alternativas

- **Senha sem regra de composição, só tamanho (recomendação atual do NIST):** foi a sugestão inicial. O Ramon preferiu exigir as quatro categorias.
- **Validador padrão do Identity:** rejeitaria senhas com maiúscula acentuada e aceitaria "ç" como caractere especial.
- **Nome de usuário restrito a letras e números:** evitaria nomes parecidos (homoglifos, como "a" latino e "а" cirílico), mas o Ramon quis liberdade total. Se isso virar problema na comunidade, uma regra de "nomes confundíveis" pode entrar depois.

## Consequências

- O cadastro diz quando o nome ou o e-mail já estão em uso. Isso revela se um e-mail tem conta, o que é aceitável enquanto não houver envio de e-mail; o limite de requisições dificulta a varredura. Com envio de e-mail, o cadastro pode passar a responder sempre igual e avisar por e-mail.
- Atrás de um proxy reverso em produção, o limite por IP precisa do `ForwardedHeaders` configurado; sem isso, todos os usuários dividem o mesmo IP do proxy. Fica para o PR de deploy.
- A trava de login vale para uma instância da API. Com várias instâncias, troque por incremento atômico do contador no banco ou por uma trava distribuída.
- Resta uma diferença pequena de tempo entre senha errada (grava o contador no banco) e usuário inexistente (não grava). É da ordem de milissegundos, contra o hash de dezenas; o limite de requisições torna a medição impraticável.
- Em Development o cookie só é `Secure` quando a requisição é HTTPS, porque o Safari não guarda cookie `Secure` em `http://localhost`. Nos outros ambientes ele é sempre `Secure`.
- O app mobile (ADR 0006) vai precisar de autenticação por token ao lado do cookie. As regras de conta continuam as mesmas.
