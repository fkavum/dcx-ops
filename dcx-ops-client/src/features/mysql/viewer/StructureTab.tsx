import { Badge, Button, Code, CopyButton, Text } from '@mantine/core'
import { DataTable } from '../../../components/DataTable'
import { ErrorNote } from '../../../components/ErrorNote'
import { Panel } from '../../../components/Panel'
import { useRoutine, useStructure, type RoutineKind, type ViewerColumn } from './api'

const mono = (text: string) => (
  <Text fz="xs" ff="monospace" style={{ overflowWrap: 'anywhere' }}>
    {text}
  </Text>
)
const keys: Record<string, string> = { PRI: 'primary', UNI: 'unique', MUL: 'index' }

export function StructureTab({ target, database, table }: { target: string; database: string; table: string }) {
  const { data, error } = useStructure(target, database, table)
  if (!data) return error ? <ErrorNote error={error} /> : <Text c="dimmed" fz="sm">Loading…</Text>

  return (
    <div className="viewer-scroll">
      <Panel flush title="Columns">
        <DataTable
          rows={data.columns}
          rowKey={({ name }) => name}
          columns={[
            {
              key: 'name',
              title: 'Name',
              render: ({ name, key, comment }) => (
                <>
                  <Text span fz="sm" fw={500} mr={6}>
                    {name}
                  </Text>
                  {key && <Badge color="gray" tt="none">{keys[key] ?? key}</Badge>}
                  {comment && (
                    <Text c="dimmed" fz="xs">
                      {comment}
                    </Text>
                  )}
                </>
              ),
            },
            { key: 'type', title: 'Type', render: ({ type }) => mono(type) },
            { key: 'nullable', title: 'NULL', width: 60, render: ({ nullable }) => (nullable ? 'yes' : 'no') },
            { key: 'default', title: 'Default', render: describeDefault },
            { key: 'extra', title: 'Extra', render: ({ extra, expression }) => mono([extra, expression && `(${expression})`].filter(Boolean).join(' ')) },
            { key: 'collation', title: 'Collation', render: ({ collation }) => collation && mono(collation) },
          ]}
        />
      </Panel>
      {!data.isView && (
        <>
          <Panel flush title="Indexes">
            <DataTable
              rows={data.indexes}
              rowKey={({ name }) => name}
              empty="None."
              columns={[
                { key: 'name', title: 'Name', render: ({ name }) => name },
                { key: 'columns', title: 'Columns', render: ({ columns }) => mono(columns.join(', ')) },
                { key: 'unique', title: 'Unique', width: 80, render: ({ unique }) => (unique ? 'yes' : 'no') },
                { key: 'type', title: 'Type', width: 100, render: ({ type }) => type },
              ]}
            />
          </Panel>
          <Panel flush title="Foreign keys">
            <DataTable
              rows={data.foreignKeys}
              rowKey={({ name }) => name}
              empty="None."
              columns={[
                { key: 'name', title: 'Name', render: ({ name }) => name },
                { key: 'columns', title: 'Columns', render: ({ columns }) => mono(columns.join(', ')) },
                { key: 'references', title: 'References', render: (key) => mono(`${key.table} (${key.references.join(', ')})`) },
                { key: 'update', title: 'On update', width: 110, render: ({ onUpdate }) => onUpdate },
                { key: 'delete', title: 'On delete', width: 110, render: ({ onDelete }) => onDelete },
              ]}
            />
          </Panel>
        </>
      )}
      <SqlText title={data.isView ? 'SHOW CREATE VIEW' : 'SHOW CREATE TABLE'} sql={data.createSql} />
    </div>
  )
}

export function RoutineView({ target, database, kind, name }: { target: string; database: string; kind: RoutineKind; name: string }) {
  const { data, error } = useRoutine(target, database, kind, name)
  return (
    <div className="viewer-scroll">
      <ErrorNote error={error} />
      {data && <SqlText title={`${kind} ${name}`} sql={data.sql} />}
    </div>
  )
}

function SqlText({ title, sql }: { title: string; sql: string }) {
  return (
    <Panel
      flush
      title={title}
      actions={
        <CopyButton value={sql}>
          {({ copied, copy }) => (
            <Button size="compact-xs" variant="default" onClick={copy}>
              {copied ? 'Copied' : 'Copy'}
            </Button>
          )}
        </CopyButton>
      }
    >
      <Code block style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
        {sql}
      </Code>
    </Panel>
  )
}

function describeDefault(column: ViewerColumn) {
  if (column.default !== null) return column.default === '' ? <span className="cell-empty">empty</span> : mono(column.default)
  return column.nullable && !column.expression ? <span className="cell-null">NULL</span> : ''
}
