// A cell: quoted, with quotes doubled inside, or bare up to the next comma or line break.
const cell = /("(?:[^"]|"")*"|[^,\r\n]*)(,|\r?\n|$)/g;

/** The rows of a CSV file as written by a spreadsheet: commas between cells, and quotes around one that holds any. */
export function rowsOf(text: string): string[][] {
  const rows: string[][] = [];
  let row: string[] = [];
  for (const [whole, held, after] of text.matchAll(cell)) {
    // The match of nothing that ends the text is a cell only after a comma.
    if (!whole && row.length === 0) {
      continue;
    }

    row.push(held!.startsWith('"') ? held!.slice(1, -1).replaceAll('""', '"') : held!);
    if (after !== ',') {
      rows.push(row);
      row = [];
    }
  }

  return rows;
}
