import { Select, Text, TextInput, UnstyledButton } from '@mantine/core'
import { useState } from 'react'
import { ErrorNote } from '../../../components/ErrorNote'
import { formatBytes } from '../../../components/format'
import type { RoutineKind, ViewerObjects, ViewerServer } from './api'

export type Selection = { table: string } | { routine: string; kind: RoutineKind }

interface ObjectListProps {
  server: ViewerServer | undefined
  database: string
  objects: ViewerObjects | undefined
  isLoading: boolean
  error: Error | null
  selected: Selection | undefined
  onDatabase: (database: string) => void
  onSelect: (selection: Selection) => void
}

const kinds: { kind: RoutineKind; title: string }[] = [
  { kind: 'trigger', title: 'Triggers' },
  { kind: 'procedure', title: 'Procedures' },
  { kind: 'function', title: 'Functions' },
  { kind: 'event', title: 'Events' },
]

export function ObjectList({ server, database, objects, isLoading, error, selected, onDatabase, onSelect }: ObjectListProps) {
  const [filter, setFilter] = useState('')
  const matches = ({ name }: { name: string }) => name.toLowerCase().includes(filter.trim().toLowerCase())
  const names = (isSystem: boolean) => server?.databases.filter((item) => item.isSystem === isSystem).map(({ name }) => name) ?? []
  const own = names(false)
  const all = objects?.tables ?? []
  const parts = [
    { title: 'Tables', items: all.filter((table) => !table.isView && matches(table)) },
    { title: 'Views', items: all.filter((table) => table.isView && matches(table)) },
  ]

  return (
    <nav className="object-list" aria-label="Tables">
      <Select
        aria-label="Database"
        searchable
        allowDeselect={false}
        data={[
          { group: 'Databases', items: own.includes(database) || names(true).includes(database) ? own : [database, ...own] },
          { group: "MySQL's own", items: names(true) },
        ]}
        value={database}
        onChange={(value) => value && onDatabase(value)}
      />
      <TextInput aria-label="Filter" placeholder="Filter" value={filter} onChange={(event) => setFilter(event.currentTarget.value)} />
      <div className="object-list-items">
        <ErrorNote error={error} />
        {isLoading && (
          <Text c="dimmed" fz="sm">
            Loading…
          </Text>
        )}
        {parts.map(
          ({ title, items }) =>
            items.length > 0 && (
              <section key={title}>
                <Text c="dimmed" fz="xs" fw={600} px={6}>
                  {title} ({items.length})
                </Text>
                {items.map((table) => (
                  <UnstyledButton
                    key={table.name}
                    className="object-list-item"
                    aria-current={selected && 'table' in selected && selected.table === table.name}
                    title={[table.name, table.comment, table.rows !== null && `about ${table.rows.toLocaleString()} rows, ${formatBytes(table.bytes)}`].filter(Boolean).join('\n')}
                    onClick={() => onSelect({ table: table.name })}
                  >
                    <span>{table.name}</span>
                    {table.rows !== null && <small>~{compact.format(table.rows)}</small>}
                  </UnstyledButton>
                ))}
              </section>
            ),
        )}
        {kinds.map(({ kind, title }) => {
          const items = objects?.routines.filter((routine) => routine.kind === kind && matches(routine)) ?? []
          return (
            items.length > 0 && (
              <section key={kind}>
                <Text c="dimmed" fz="xs" fw={600} px={6}>
                  {title} ({items.length})
                </Text>
                {items.map((routine) => (
                  <UnstyledButton
                    key={routine.name}
                    className="object-list-item"
                    aria-current={selected && 'routine' in selected && selected.kind === kind && selected.routine === routine.name}
                    title={`${routine.name}\n${routine.info}`}
                    onClick={() => onSelect({ routine: routine.name, kind })}
                  >
                    <span>{routine.name}</span>
                  </UnstyledButton>
                ))}
              </section>
            )
          )
        })}
        {objects && all.length === 0 && (
          <Text c="dimmed" fz="sm" px={6}>
            This database is empty.
          </Text>
        )}
      </div>
    </nav>
  )
}

const compact = new Intl.NumberFormat(undefined, { notation: 'compact' })
