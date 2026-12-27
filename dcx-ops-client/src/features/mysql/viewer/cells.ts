import type { Cell, QueryResult, ResultColumn } from './api'

/** What a value looks like as text; null stays null. */
export const textOf = (cell: Cell) => (cell === null || typeof cell === 'string' ? cell : cell.text)

const quote = (text: string) => (text === '' || /[",\r\n]/.test(text) || text !== text.trim() ? `"${text.replaceAll('"', '""')}"` : text)

/** NULL is an empty field, an empty string is "". */
export const toCsv = ({ columns, rows }: QueryResult) =>
  [columns.map(({ name }) => quote(name)), ...rows.map((row) => row.map((cell) => (cell === null ? '' : quote(textOf(cell)!))))]
    .map((fields) => fields.join(','))
    .join('\r\n') + '\r\n'

/** A number only when JavaScript writes the same digits; otherwise a string, so that a big one is not rounded. */
function jsonValue(cell: Cell, column: ResultColumn) {
  const text = textOf(cell)
  return text !== null && column.numeric && String(Number(text)) === text ? Number(text) : text
}

export function rowObjects({ columns, rows }: Pick<QueryResult, 'columns' | 'rows'>) {
  // Two columns of a join may have the same name.
  const names: string[] = []
  for (const { name } of columns) {
    let unique = name
    for (let n = 2; names.includes(unique); n++) unique = `${name}_${n}`
    names.push(unique)
  }
  return rows.map((row) => Object.fromEntries(row.map((cell, i) => [names[i], jsonValue(cell, columns[i])])))
}

export const toJson = (result: QueryResult) => JSON.stringify(rowObjects(result), null, 2) + '\n'

export const isCut = (cell: Cell) => cell !== null && typeof cell === 'object' && cell.cut

export function download(name: string, type: string, content: string) {
  const url = URL.createObjectURL(new Blob([content], { type: `${type};charset=utf-8` }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
