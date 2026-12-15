# 0003 · Identity com login por usuário e cookie HttpOnly

**Status:** aceito · 2026-12-04 · complementado pelo [0010](0010-token-para-mobile.md), que soma o token do app mobile ao cookie

## Contexto

Cada jogador tem conta própria, entra com nome de usuário e senha, e só pode alterar os próprios decks. O front web é um SPA (em outro repositório, ADR 0006) servido na mesma origem da API: proxy do Vite em dev, proxy reverso em produção.

## Decisão

- ASP.NET Core Identity para usuários, hash de senha e bloqueio após tentativas erradas.
- Endpoints próprios de cadastro e login por **nome de usuário** (o `MapIdentityApi` pronto exige e-mail).
- Sessão em cookie `HttpOnly`, `Secure`, `SameSite=Strict`.
- Autorização por recurso: só o dono edita ou exclui o deck; deck privado só o dono vê.

## Alternativas

- **JWT no localStorage:** qualquer XSS lê o token. Faz mais sentido com app mobile ou várias APIs, o que não é o caso agora.
- **JWT em memória + refresh token em cookie:** seguro, mas com mais peças (rotação, renovação) sem ganho para um SPA de uma API só.
- **Provedor externo (Google, Discord):** bom para a comunidade no futuro; pode ser somado ao Identity depois.

## Consequências

- O JavaScript não tem acesso à sessão, o que reduz o estrago de um XSS.
- Exige mesma origem entre front e API (proxy em dev; em produção, servir os dois no mesmo domínio).
- Se surgir app mobile, adicionar autenticação por token ao lado do cookie.
