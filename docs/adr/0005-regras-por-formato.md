# 0005 · Regras de limite por formato de deck

**Status:** aceito · 2026-12-05 · complementado pelo [0009](0009-decks-cores-comandante-e-comunidade.md) (cores, comandante e comunidade)

## Contexto

Cada deck tem um formato, e cada formato do Magic tem regras próprias de tamanho, sideboard e cópias. O pedido inicial falava em "no máximo 60 cartas no deck e 15 no sideboard". Pelas regras oficiais, porém, os formatos de 60 cartas exigem um **mínimo** de 60, sem máximo.

Algumas regras dependem de dados da carta que vêm da Scryfall:

- se a carta é legal no formato;
- se teve impressão comum (Pauper);
- a identidade de cor (Commander).

A Scryfall é um serviço externo e pode estar fora do ar.

## Decisão

Seguir as regras oficiais. Essas regras ficam no Domain, no `FormatCatalog` (skill `novo-formato`).

| Formato | Deck principal | Sideboard | Cópias por carta |
|---|---|---|---|
| Standard, Pioneer, Modern, Legacy, Vintage | mínimo 60, sem máximo | até 15 | até 4 |
| Pauper | mínimo 60, sem máximo | até 15 | até 4 |
| Commander | exatamente 100, contando o comandante | não tem | 1 (singleton) |
| Limitado (Draft/Sealed) | mínimo 40, sem máximo | sem limite | sem limite |
| Casual | sem regras | sem regras | sem regras |

Regras gerais:

- **Terrenos básicos** não têm limite de cópias em nenhum formato, inclusive no Commander: Plains, Island, Swamp, Mountain, Forest, Wastes e as versões Snow-Covered.
- **Cartas com "A deck can have any number of cards named..."** (ex.: Relentless Rats) também não têm limite.
- **Contagem de cópias:** soma o deck principal e o sideboard.
- **Commander:** tem 1 comandante.

**O que bloqueia o salvamento e o que só avisa:**

| Bloqueia (erro, HTTP 422) | Só avisa (o deck salva com alertas) |
|---|---|
| Passar do máximo do deck principal (Commander: mais de 100) | Ficar abaixo do mínimo (deck "incompleto") |
| Passar do máximo do sideboard (16 ou mais; qualquer carta no Commander) | Carta banida ou não legal no formato |
| Passar do limite de cópias ou do singleton | Carta restrita no Vintage com mais de 1 cópia |
| | No Pauper, carta que nunca teve impressão comum |
| | No Commander, carta fora da identidade de cor do comandante |

O mínimo só avisa porque quem cadastra um deck costuma salvar no meio da montagem. Um deck abaixo do mínimo aparece marcado como incompleto.

## Alternativas

- **Máximo de 60 (o pedido inicial):** não corresponde a nenhum formato oficial e impediria registrar decks reais com 61 ou mais cartas.
- **Bloquear também o que depende da Scryfall:** se a Scryfall cair ou mudar um dado, ninguém conseguiria salvar o deck. Além disso, a lista de banidas muda com o tempo e um deck antigo passaria a ser recusado.
- **Bloquear abaixo do mínimo:** obrigaria a montar o deck inteiro de uma vez.

## Consequências

- **Dados da carta:** o `DeckCard` guarda `ScryfallId`, se é terreno básico e se é exceção ao limite de cópias. Isso é preenchido pelo backend com os dados da Scryfall ao salvar.
  - Se a Scryfall estiver fora do ar, o backend reconhece os básicos pela lista de nomes acima e não aplica as exceções.
- **Avisos recalculados:** a legalidade é lida dos dados atuais da carta, então um deck pode ganhar um aviso quando uma carta for banida.
- **Fora do MVP:**
  - parceiros (Partner, Background) e companheiros no Commander;
  - a lista de restritas como bloqueio no Vintage;
  - outros formatos (Historic, Brawl, Oathbreaker...).

  Cada um entra com a skill `novo-formato` e um ADR novo.
