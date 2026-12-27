import { Button, Code, CopyButton, Group, Modal, Stack, Text } from '@mantine/core'
import type { Cell, ResultColumn } from './api'
import { isCut, rowObjects, textOf } from './cells'

interface CellDialogProps {
  columns: ResultColumn[]
  row: Cell[]
  number: number
  /** Missing: the whole row. */
  column?: number
  onClose: () => void
}

export function CellDialog({ columns, row, number, column, onClose }: CellDialogProps) {
  const cell = column === undefined ? undefined : row[column]
  return (
    <Modal opened onClose={onClose} centered size="xl" title={column === undefined ? `Row ${number}` : `${columns[column].name}, row ${number}`}>
      <Stack gap="sm">
        {cell === undefined ? (
          <div className="row-view">
            {columns.map(({ name }, i) => (
              <div key={i}>
                <Text fz="xs" c="dimmed" style={{ overflowWrap: 'anywhere' }}>
                  {name}
                </Text>
                <Value cell={row[i]} />
              </div>
            ))}
          </div>
        ) : (
          <>
            <Text c="dimmed" fz="xs">
              {describe(columns[column!], cell)}
            </Text>
            <Value cell={cell} block isJson={columns[column!].type.toLowerCase() === 'json' || isJson(cell)} />
          </>
        )}
        <Group gap="xs">
          {cell !== undefined && <Copy label="Copy value" text={textOf(cell) ?? ''} disabled={cell === null} />}
          <Copy label="Copy row as JSON" text={JSON.stringify(rowObjects({ columns, rows: [row] })[0], null, 2)} />
          <Copy label="Copy row, tab separated" text={row.map((item) => (textOf(item) ?? '').replace(/[\t\r\n]+/g, ' ')).join('\t')} />
          {(cell === undefined ? row : [cell]).some(isCut) && (
            <Text c="orange" fz="xs">
              Long values are not complete here.
            </Text>
          )}
        </Group>
      </Stack>
    </Modal>
  )
}

function Value({ cell, block, isJson }: { cell: Cell; block?: boolean; isJson?: boolean }) {
  if (cell === null) return <span className="cell-null">NULL</span>
  if (cell === '') return <span className="cell-empty">empty</span>
  const text = textOf(cell)!
  return (
    <Code block mah={block ? '60vh' : 160} style={{ overflow: 'auto', whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
      {isJson && !isCut(cell) ? pretty(text) : text}
      {isCut(cell) && '…'}
    </Code>
  )
}

function describe({ type }: ResultColumn, cell: Cell) {
  const kind = type.toLowerCase()
  if (cell === null) return kind
  if (typeof cell === 'string') return `${kind} · ${cell.length} characters`
  const unit = cell.binary ? 'bytes' : 'characters'
  return cell.cut
    ? `${kind} · the first ${(cell.binary ? (cell.text.length - 2) / 2 : cell.text.length).toLocaleString()} of ${cell.length.toLocaleString()} ${unit}. Select the column on the SQL tab to get more of it.`
    : `${kind} · ${cell.length} ${unit}`
}

function isJson(cell: Cell) {
  if (typeof cell !== 'string' || !/^\s*[[{]/.test(cell)) return false
  try {
    JSON.parse(cell)
    return true
  } catch {
    return false
  }
}

/** Only for text without numbers that JavaScript would round; else as it is. */
function pretty(text: string) {
  try {
    const value = JSON.parse(text)
    return /\d{16}/.test(text) ? text : JSON.stringify(value, null, 2)
  } catch {
    return text
  }
}

function Copy({ label, text, disabled }: { label: string; text: string; disabled?: boolean }) {
  return (
    <CopyButton value={text}>
      {({ copied, copy }) => (
        <Button size="compact-xs" variant="default" disabled={disabled} onClick={copy}>
          {copied ? 'Copied' : label}
        </Button>
      )}
    </CopyButton>
  )
}
