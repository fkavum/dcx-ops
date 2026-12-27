import { Button, Text } from '@mantine/core'
import { useState } from 'react'
import type { Cell, QueryResult } from './api'
import { CellDialog } from './CellDialog'

interface ResultGridProps {
  result: QueryResult
  /** Number of the first row. */
  offset?: number
  sort?: { column: string | null; descending: boolean }
  /** Given: the headings sort. */
  onSort?: (column: string) => void
}

const PREVIEW = 200
const STEP = 500

/** Rows of a query. A click on a value shows all of it; a click on the row number shows the row. */
export function ResultGrid({ result, offset = 0, sort, onSort }: ResultGridProps) {
  const [open, setOpen] = useState<{ row: number; column?: number }>()
  const [shown, setShown] = useState(STEP)
  const { columns, rows } = result

  return (
    <div className="result-grid">
      <table>
        <thead>
          <tr>
            <th aria-label="Row" />
            {columns.map((column, i) => {
              const direction = sort?.column === column.name ? (sort.descending ? 'descending' : 'ascending') : undefined
              const title = (
                <>
                  {column.name}
                  {direction && (direction === 'ascending' ? ' ▲' : ' ▼')}
                </>
              )
              return (
                <th key={i} className={column.numeric ? 'numeric' : undefined} aria-sort={direction} title={column.type.toLowerCase()}>
                  {onSort ? <button onClick={() => onSort(column.name)}>{title}</button> : title}
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody
          onClick={(event) => {
            const cell = (event.target as HTMLElement).closest('td')
            const line = cell?.closest('tr')
            if (cell && line?.dataset.row && !getSelection()?.toString()) {
              setOpen({ row: Number(line.dataset.row), column: cell.cellIndex === 0 ? undefined : cell.cellIndex - 1 })
            }
          }}
        >
          {rows.slice(0, shown).map((row, i) => (
            <tr key={i} data-row={i}>
              <td className="row-number">
                <button aria-label={`Show row ${offset + i + 1}`}>{offset + i + 1}</button>
              </td>
              {row.map((cell, j) => (
                <td key={j} className={columns[j].numeric ? 'numeric' : undefined}>
                  <CellPreview cell={cell} />
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      {rows.length === 0 && (
        <Text c="dimmed" fz="sm" p="sm">
          No rows.
        </Text>
      )}
      {rows.length > shown && (
        <Button size="compact-xs" variant="default" m="xs" onClick={() => setShown(shown + STEP)}>
          Show {Math.min(STEP, rows.length - shown)} more of {rows.length} rows
        </Button>
      )}
      {open && rows[open.row] && (
        <CellDialog columns={columns} row={rows[open.row]} number={offset + open.row + 1} column={open.column} onClose={() => setOpen(undefined)} />
      )}
    </div>
  )
}

function CellPreview({ cell }: { cell: Cell }) {
  if (cell === null) return <span className="cell-null">NULL</span>
  if (cell === '') return <span className="cell-empty">empty</span>
  const text = typeof cell === 'string' ? cell : cell.text
  const isShort = text.length <= PREVIEW && (typeof cell === 'string' || !cell.cut)
  return isShort ? text : `${text.slice(0, PREVIEW)}…`
}
