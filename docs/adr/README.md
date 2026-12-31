# Decisões de arquitetura (ADRs)

Cada decisão importante vira um arquivo curto: contexto, decisão, alternativas e consequências. ADR aceito não é reescrito; se a decisão mudar, cria-se outro que o substitui.

| # | Decisão | Status |
|---|---|---|
| [0001](0001-monolito-clean-architecture.md) | Monólito com Clean Architecture enxuta | Aceito |
| [0002](0002-mysql-provider-oficial.md) | MySQL com o provider oficial da Oracle | Aceito |
| [0003](0003-autenticacao-identity-cookie.md) | Identity com login por usuário e cookie HttpOnly | Aceito (token do mobile no 0010) |
| [0004](0004-react-vite.md) | Frontend em React + Vite | Movido para o repositório web |
| [0005](0005-regras-por-formato.md) | Regras de limite por formato de deck | Aceito |
| [0006](0006-repositorios-separados.md) | API e web em repositórios separados | Aceito |
| [0007](0007-regras-de-conta.md) | Regras de conta: nome de usuário, senha, e-mail e bloqueio | Aceito (nome complementado pelo 0008; confirmação de e-mail no 0013) |
| [0008](0008-nome-sem-caracteres-invisiveis.md) | Nome de usuário sem caracteres invisíveis | Aceito |
| [0009](0009-decks-cores-comandante-e-comunidade.md) | Decks: cores calculadas, zona do comandante e comunidade | Aceito |
| [0010](0010-token-para-mobile.md) | Token JWT com refresh token para o app mobile | Aceito |
| [0011](0011-deploy-com-proxy-reverso.md) | Deploy com Docker Compose e Caddy como proxy reverso | Aceito |
| [0012](0012-importar-exportar-formato-arena.md) | Importar e exportar no formato do MTG Arena | Aceito |
| [0013](0013-confirmacao-de-email-por-codigo.md) | Confirmação de e-mail por código | Aceito |
