import { ActionIcon, Button, Group, Loader, Select, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { ErrorNote } from '../../../components/ErrorNote'
import { useCount, useRows, useStructure, type FilterOperator, type RowFilter, type ViewerTable } from './api'
import { ResultGrid } from './ResultGrid'

interface DataTabProps {
  target: string
  database: string
  table: ViewerTable
  pageSize: number
}

const operators: { value: FilterOperator; label: string }[] = [
  { value: 'contains', label: 'contains' },
  { value: 'equal', label: '=' },
  { value: 'notEqual', label: '≠' },
  { value: 'less', label: '<' },
  { value: 'lessOrEqual', label: '≤' },
  { value: 'greater', label: '>' },
  { value: 'greaterOrEqual', label: '≥' },
  { value: 'isNull', label: 'is NULL' },
  { value: 'isNotNull', label: 'is not NULL' },
]
const needsValue = (operator: FilterOperator) => operator !== 'isNull' && operator !== 'isNotNull'

/** Up to this many rows (as the server estimates) are counted without asking. */
const COUNT_BY_ITSELF = 200_000

/** Give it the table as key. */
export function DataTab({ target, database, table, pageSize }: DataTabProps) {
  const [offset, setOffset] = useState(0)
  const [sort, setSort] = useState<{ column: string | null; descending: boolean }>({ column: null, descending: false })
  const [filters, setFilters] = useState<RowFilter[]>([])
  const [draft, setDraft] = useState<RowFilter[]>([])
  const [countAnyway, setCountAnyway] = useState(false)
  const columns = useStructure(target, database, table.name).data?.columns.map(({ name }) => name) ?? []
  const rows = useRows(target, { database, table: table.name, offset, limit: pageSize, sort: sort.column, descending: sort.descending, filters })
  const count = useCount(target, database, table.name, filters, countAnyway || (table.rows !== null && table.rows < COUNT_BY_ITSELF))

  const apply = (next: RowFilter[]) => {
    setDraft(next)
    setFilters(next)
    setOffset(0)
    setCountAnyway(false)
  }
  const edit = (index: number, part: Partial<RowFilter>) => setDraft(draft.map((filter, i) => (i === index ? { ...filter, ...part } : filter)))
  const changed = JSON.stringify(draft) !== JSON.stringify(filters)

  function sortBy(column: string) {
    // Up, down, then as the table has it.
    setSort(sort.column !== column ? { column, descending: false } : sort.descending ? { column: null, descending: false } : { column, descending: true })
    setOffset(0)
  }

  const shown = rows.data?.rows.length ?? 0
  return (
    <>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          apply(draft)
        }}
      >
        <Group gap="xs">
          {draft.map((filter, i) => (
            <Group key={i} gap={2} wrap="nowrap" role="group" aria-label={`Filter ${i + 1}`}>
              <Select aria-label="Column" w={140} searchable allowDeselect={false} data={columns} value={filter.column} onChange={(column) => column && edit(i, { column })} />
              <Select aria-label="Condition" w={100} allowDeselect={false} data={operators} value={filter.operator} onChange={(operator) => operator && edit(i, { operator })} />
              {needsValue(filter.operator) && (
                <TextInput aria-label="Value" w={150} autoFocus value={filter.value} onChange={(event) => edit(i, { value: event.currentTarget.value })} />
              )}
              <ActionIcon aria-label="Remove this filter" onClick={() => apply(draft.filter((_, index) => index !== i))}>
                ×
              </ActionIcon>
            </Group>
          ))}
          <Button size="compact-xs" variant="default" disabled={columns.length === 0} onClick={() => setDraft([...draft, { column: columns[0], operator: 'contains', value: '' }])}>
            Add filter
          </Button>
          {draft.length > 0 && (
            <Button size="compact-xs" type="submit" disabled={!changed}>
              Apply
            </Button>
          )}
          <Group gap={6} ml="auto" wrap="nowrap">
            {rows.isFetching && <Loader size={14} />}
            <Text fz="sm">{shown === 0 ? 'No rows' : `${(offset + 1).toLocaleString()}–${(offset + shown).toLocaleString()}`}</Text>
            {count.data ? (
              <Text fz="sm" c="dimmed" title={`Counted in ${count.data.milliseconds} ms`}>
                of {count.data.rows.toLocaleString()}
              </Text>
            ) : (
              <Button size="compact-xs" variant="subtle" loading={count.isFetching} onClick={() => (countAnyway ? void count.refetch() : setCountAnyway(true))}>
                {table.rows !== null && filters.length === 0 ? `of ~${table.rows.toLocaleString()}, count` : 'Count'}
              </Button>
            )}
            <Button size="compact-xs" variant="default" disabled={offset === 0} onClick={() => setOffset(Math.max(0, offset - pageSize))}>
              Previous
            </Button>
            <Button size="compact-xs" variant="default" disabled={!rows.data?.more || rows.isPlaceholderData} onClick={() => setOffset(offset + pageSize)}>
              Next
            </Button>
          </Group>
        </Group>
      </form>
      <ErrorNote error={rows.error ?? count.error} />
      {rows.data && <ResultGrid key={`${offset}/${sort.column}`} result={rows.data} offset={rows.isPlaceholderData ? 0 : offset} sort={sort} onSort={sortBy} />}
    </>
  )
}
