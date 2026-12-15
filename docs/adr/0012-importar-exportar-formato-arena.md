# 0012 · Importar e exportar no formato do MTG Arena

**Status:** aceito · 2026-12-15

## Contexto

O roadmap previa importar e exportar a lista do deck no formato do MTG Arena. É o texto que os jogadores já copiam e colam entre o Arena, os sites de decks e o Discord. O Ramon pediu para construir os passos do roadmap; os detalhes abaixo são decisões de implementação.

## Decisão

- **Formato lido:**
  - uma carta por linha, `quantidade nome`, com `x` opcional (`4x`);
  - coleção e número da impressão são aceitos e ignorados (`4 Lightning Bolt (M10) 146`), inclusive marcas como `*F*`;
  - seções `Commander`, `Deck` e `Sideboard`. Sem seções, uma linha em branco depois das cartas separa o sideboard (o formato antigo do Arena);
  - `About` + `Name ...` dá o nome do deck quando a requisição não traz um;
  - a seção `Companion` é ignorada: o companheiro também aparece no sideboard, e companheiros estão fora do MVP (ADR 0005);
  - linhas com `//` ou `#` são comentários.
- **Importar** (`POST /api/decks/import`) cria um deck novo e passa pelas mesmas regras e avisos do cadastro (ADR 0005 e 0009).
  - Linha que não dá para ler responde 400 com o número da linha.
  - Carta que a Scryfall não reconhece responde 400.
  - Os dois erros vêm no campo `text`.
  - O texto tem limite de 20 000 caracteres.
- **Exportar** (`GET /api/decks/{id}/export`) devolve `text/plain`, com a mesma visibilidade do deck.
  - As seções vêm na ordem Commander, Deck, Sideboard, com as cartas em ordem alfabética.
  - Vai sem coleção e sem número, e o Arena escolhe a impressão.
- **Nome da carta no Arena:**
  - nas cartas divididas, o Arena usa o nome completo ("Fire // Ice");
  - nas de duas faces, aventura e afins, só a frente ("Delver of Secrets");
  - a exportação decide pelo `layout` da Scryfall. Sem a Scryfall, mantém o nome completo.
- **Nome só da frente na importação:** o `/cards/collection` da Scryfall só acha o nome completo. O catálogo tenta de novo pelo `/cards/named?exact=`, que acha pela face, até 20 nomes por lista.

## Alternativas

- **Guardar a coleção e o número da impressão:** a exportação traria a mesma arte, mas isso exige mais colunas e mais regras. Pode entrar depois sem quebrar o formato.
- **Busca aproximada (`fuzzy`) na importação:** corrigiria erros de digitação, mas poderia trocar uma carta por outra sem avisar.
- **Importar ignorando as cartas não encontradas:** o deck sairia diferente do colado, e a pessoa poderia não perceber.

## Consequências

- Importar e exportar de novo dá o mesmo deck. Há teste disso.
- A importação de uma lista grande, com muitos nomes só da frente, faz até 20 chamadas a mais à Scryfall. O limite de taxa (skill scryfall) segura o ritmo, e o cache evita repetir.
