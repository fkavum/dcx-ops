import { Table, Text } from '@mantine/core'
import type { ReactNode } from 'react'

export interface Column<T> {
  key: string
  title?: ReactNode
  render: (row: T) => ReactNode
  width?: number | string
  align?: 'left' | 'right'
}

interface DataTableProps<T> {
  columns: Column<T>[]
  rows: T[]
  rowKey: (row: T) => string
  /** Makes rows clickable. Buttons inside a row need event.stopPropagation(); also give one cell a real link for keyboards. */
  onRowClick?: (row: T) => void
  /** Shown instead of rows. */
  empty?: ReactNode
}

export function DataTable<T>({ columns, rows, rowKey, onRowClick, empty = 'Nothing here.' }: DataTableProps<T>) {
  return (
    <Table.ScrollContainer minWidth={500}>
      <Table highlightOnHover={!!onRowClick && rows.length > 0}>
        <Table.Thead>
          <Table.Tr>
            {columns.map(({ key, title, width, align }) => (
              <Table.Th key={key} w={width} ta={align}>
                {title}
              </Table.Th>
            ))}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.length === 0 && (
            <Table.Tr>
              <Table.Td colSpan={columns.length}>
                <Text c="dimmed" fz="sm">
                  {empty}
                </Text>
              </Table.Td>
            </Table.Tr>
          )}
          {rows.map((row) => (
            <Table.Tr
              key={rowKey(row)}
              onClick={onRowClick && (() => onRowClick(row))}
              style={onRowClick && { cursor: 'pointer' }}
            >
              {columns.map(({ key, render, align }) => (
                <Table.Td key={key} ta={align}>
                  {render(row)}
                </Table.Td>
              ))}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  )
}
