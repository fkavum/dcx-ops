import { ActionIcon, Group, Text } from '@mantine/core'
import { DataTable, type Column } from '../../components/DataTable'
import { formatTime } from '../../components/format'
import { stateOf, useCheck, type StatusEntry } from './api'
import { NotifyBell } from './NotifyBell'
import { formatAge, stateColors, stateLabels } from './states'
import { StatusDot } from './StatusDot'
import { StatusReason } from './StatusReason'
import { useNow } from './useNow'

interface StatusTableProps {
  entries: StatusEntry[]
  /** Name shown in front of the title, e.g. the project. */
  prefix?: (entry: StatusEntry) => string | undefined
  inPopover?: boolean
  /** Id of the item that a link leads to. */
  marked?: string
}

/** Outside of the component: one that is new on every render would scroll on every render. */
const scrollIntoView = (element: HTMLElement | null) => element?.scrollIntoView({ block: 'center' })

export function StatusTable({ entries, prefix, inPopover, marked }: StatusTableProps) {
  const now = useNow()
  const check = useCheck()
  const columns: Column<StatusEntry>[] = [
    {
      key: 'state',
      title: 'State',
      width: 125,
      render: (entry) => (
        <Group gap={6} wrap="nowrap">
          <StatusDot state={stateOf(entry)} checking={entry.checking} />
          <Text fz="sm" c={entry.result ? `var(--mantine-color-${stateColors[stateOf(entry)]}-text)` : 'dimmed'}>
            {entry.result ? stateLabels[stateOf(entry)] : entry.checking ? 'checking…' : 'not checked'}
          </Text>
        </Group>
      ),
    },
    {
      key: 'title',
      title: 'What',
      width: '30%',
      render: (entry) => (
        <div className={entry.item.id === marked ? 'status-marked' : undefined} ref={entry.item.id === marked ? scrollIntoView : undefined}>
          <Text fz="sm" fw={500}>
            {[prefix?.(entry), entry.item.title].filter(Boolean).join(' · ')}
          </Text>
          <Text c="dimmed" fz="xs" style={{ overflowWrap: 'anywhere' }}>
            {entry.item.target}
          </Text>
        </div>
      ),
    },
    {
      key: 'message',
      title: 'Result',
      width: '40%',
      render: ({ item, result }) => result && <StatusReason message={result.message} problem={result.problem} item={item} />,
    },
    {
      key: 'latency',
      title: 'Latency',
      width: 80,
      align: 'right',
      render: ({ result }) => (result?.latencyMs == null ? '' : `${result.latencyMs} ms`),
    },
    {
      key: 'checked',
      title: 'Checked',
      width: 90,
      align: 'right',
      render: ({ result }) =>
        result && (
          <Text fz="xs" c="dimmed" title={formatTime(result.checkedAt)}>
            {formatAge(result.checkedAt, now)}
          </Text>
        ),
    },
    {
      key: 'notify',
      width: 40,
      render: (entry) => <NotifyBell id={entry.item.id} title={[prefix?.(entry), entry.item.title].filter(Boolean).join(' · ')} projects={entry.item.projects} simple={inPopover} />,
    },
    {
      key: 'again',
      width: 40,
      render: ({ item, checking }) => (
        <ActionIcon aria-label={`Check ${item.title} again`} title="Check again" loading={checking} onClick={() => check.mutate({ ids: [item.id] })}>
          ↻
        </ActionIcon>
      ),
    },
  ]
  // Only a certificate has an end, so only a table with endpoints gets the column.
  if (entries.some(({ item }) => item.group === 'endpoint')) {
    columns.splice(4, 0, {
      key: 'certificate',
      title: 'Certificate',
      width: 90,
      align: 'right',
      render: ({ result }) => (result?.certificateDays == null ? '' : `${result.certificateDays} days`),
    })
  }
  return <DataTable columns={columns} rows={entries} rowKey={({ item }) => item.id} />
}
