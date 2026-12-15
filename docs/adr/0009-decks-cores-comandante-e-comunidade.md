# 0009 · Decks: cores calculadas, zona do comandante e comunidade

**Status:** aceito · 2026-12-15 · complementa o [0005](0005-regras-por-formato.md)

## Contexto

O ADR 0005 decidiu as regras de cada formato. Para implementar os decks faltavam algumas regras de negócio, decididas pelo Ramon em 2026-12-15:

- como as cores do deck são definidas;
- como o comandante é indicado;
- o que a comunidade mostra.

Também faltavam os detalhes técnicos de como as cartas chegam à API.

## Decisão

### Regras de negócio (decididas pelo Ramon)

| Assunto | Regra |
|---|---|
| Cores do deck | **Calculadas pelas cartas.** No Commander, valem as cores da identidade do comandante. Nos outros formatos, as cores das cartas do deck principal. Terrenos são incolores, então não pintam o deck. Nenhuma cor = incolor. O usuário não marca as cores. |
| Comandante | **Zona própria.** Além de deck principal e sideboard, existe a zona "comandante", com 1 carta que conta nas 100. Mais de 1 comandante bloqueia o salvamento. Sem comandante, o deck salva com aviso. Carta que não é criatura lendária gera só um aviso, como as outras checagens da Scryfall. |
| Comunidade | **Lista com filtros:** decks públicos, mais recentes primeiro, paginada. Filtros por formato, cor, nome do deck e nome do dono. Mais a página de visualização do deck. Copiar deck e curtidas ficam fora por enquanto. |

### Detalhes técnicos (decisões de implementação)

- **As cartas chegam pelo nome.** A API completa cada carta com os dados da Scryfall (`ICardCatalog`) e grava o nome oficial. Nome que a Scryfall não reconhece responde 400, apontando a linha (`cards[i].name`).
- **Scryfall fora do ar ao salvar:** o deck salva assim mesmo (ADR 0005).
  - Os terrenos básicos são reconhecidos pelo nome.
  - As outras cartas ficam sem ScryfallId e geram o aviso "não foi possível conferir".
  - Na leitura, sem a Scryfall, o deck aparece sem imagens e com o aviso de que a legalidade não foi conferida.
- **Linhas repetidas na mesma zona são somadas.** Exemplo: "Mountain 10" e "mountain 10" viram uma linha de 20.
- **Limites técnicos contra abuso:** até 250 linhas por deck e até 250 cópias por linha, e corpo da requisição de até 64 KB. Não são regra do Magic.
  - Nome do deck: até 100 caracteres.
  - Descrição: até 2000.
  - Nome da carta: até 200.
- **O deck guarda as contagens e as cores calculadas,** para a lista e os filtros da comunidade não precisarem ler as cartas.
- **Avisos recalculados na leitura,** com os dados atuais da Scryfall (cache de 12 horas).
- **Acesso:**
  - deck privado de outra pessoa responde 404, para não revelar que existe;
  - deck público de outra pessoa responde 403 para editar ou excluir;
  - excluir a conta não apaga decks em silêncio (a chave estrangeira é `Restrict`).
- **Edição troca o deck inteiro** (PUT). O deck tem uma `Version` que muda a cada gravação e serve de controle de concorrência: duas edições ao mesmo tempo não se sobrepõem, e a segunda responde 409. O cliente não manda a versão; o conflito protege só a janela entre ler e gravar no servidor.
- **Contrato:**
  - formatos e zonas vão no JSON como texto (`"commander"`, `"sideboard"`);
  - cores vão como símbolos do Magic (`["W", "U"]`);
  - `GET /api/formats` publica os limites, para os clientes não repetirem os números;
  - violação de regra responde 422 com `ruleErrors` e `warnings` (cada item com `code`, `message` e `cardName`), e os códigos são estáveis.

## Alternativas

- **Cores escolhidas pelo usuário:** mais livres, mas poderiam não bater com as cartas e confundiriam o filtro da comunidade.
- **Cores pela identidade de cor em todos os formatos:** um terreno básico de outra cor (ou um terreno com ícone de mana) pintaria um deck mono-vermelho de azul.
- **Comandante como marca numa carta do deck principal:** um campo a mais no deck, apontando para uma carta. A zona própria deixa a contagem e o singleton mais simples.
- **Recusar o deck quando a Scryfall não responde:** ninguém salvaria nada enquanto ela estivesse fora do ar (o ADR 0005 já descartou).

## Consequências

- A contagem de cópias é pelo nome da carta. Impressões diferentes são a mesma carta.
- Fora do MVP, além do que o ADR 0005 já lista:
  - cartas com limite próprio diferente de 4 (Seven Dwarves, até 7) são tratadas como as outras;
  - copiar decks e curtidas na comunidade;
  - busca por carta dentro dos decks.
- Uma carta banida depois de salva só gera aviso: o deck antigo continua abrindo e editando.
