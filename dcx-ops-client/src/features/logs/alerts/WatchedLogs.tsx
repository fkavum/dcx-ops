import { Badge, Button, Text } from '@mantine/core'
import { DataTable, type Column } from '../../../components/DataTable'
import { formatSoon } from '../../../components/format'
import { Panel } from '../../../components/Panel'
import { formatAge } from '../../status/states'
import { useNow } from '../../status/useNow'
import { refKey } from '../selection'
import { useAlertChanges, type AlertOverview, type WatchedLog } from './api'

const states: Record<WatchedLog['state'], { label: string; color: string }> = {
  connecting: { label: 'connecting', color: 'blue' },
  connected: { label: 'connected', color: 'teal' },
  waiting: { label: 'waiting', color: 'orange' },
  failed: { label: 'failed', color: 'red' },
}

/** Every log that is followed because of a rule, and how that goes. */
export function WatchedLogs({ overview, project, nameOf }: { overview: AlertOverview; /** Only of this one. */ project?: string; nameOf: (project: string) => string }) {
  const now = useNow(5000)
  const { retry } = useAlertChanges()
  const logs = overview.logs.filter((log) => !project || log.project === project)
  const columns: Column<WatchedLog>[] = [
    {
      key: 'log',
      title: 'Log',
      render: ({ project: id, service, environment, source }) => (
        <>
          {!project && `${nameOf(id)} · `}
          <b>{service}</b> · {source} ({environment})
        </>
      ),
    },
    { key: 'host', title: 'On', width: 130, render: ({ host }) => host ?? 'this PC' },
    {
      key: 'state',
      title: 'State',
      width: '34%',
      render: ({ state, reason, since, nextTry }) => (
        <>
          <Badge color={states[state].color} tt="none">
            {states[state].label}
          </Badge>{' '}
          <Text span fz="xs" c="dimmed">
            {formatAge(since, now)}
          </Text>
          {reason && (
            <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
              {reason.replace(/\.?$/, '.')}
              {nextTry && Date.parse(nextTry) > now + 30_000 && ` Next try at ${formatSoon(nextTry)}.`}
            </Text>
          )}
        </>
      ),
    },
    { key: 'lines', title: 'Lines read', width: 90, align: 'right', render: ({ lines }) => lines.toLocaleString() },
    { key: 'last', title: 'Last line', width: 110, render: ({ lastLine }) => <Text fz="xs">{lastLine ? formatAge(lastLine, now) : 'none yet'}</Text> },
    {
      key: 'rules',
      title: 'Alerts',
      width: 170,
      render: ({ rules, suspended }) => (
        <Text fz="xs">
          {rules.join(', ')}
          {suspended.length > 0 && (
            <Text span inherit c="red">
              {' '}
              (too slow here, not used: {suspended.join(', ')})
            </Text>
          )}
        </Text>
      ),
    },
  ]
  const isWaiting = logs.some(({ state }) => state === 'waiting' || state === 'failed')
  return (
    <Panel
      flush
      title="Watched logs"
      hint="Followed all the time while DCX Ops runs, also with no page open"
      actions={
        isWaiting && (
          <Button size="compact-xs" variant="default" loading={retry.isPending} onClick={() => retry.mutate()}>
            Try again now
          </Button>
        )
      }
    >
      <DataTable
        columns={columns}
        rows={logs}
        rowKey={refKey}
        empty={overview.isOff ? 'This instance was started with DCX_OPS_BACKGROUND=off: it watches nothing.' : overview.paused ? 'Paused.' : 'None: a log is watched when an alert that is on is about it.'}
      />
    </Panel>
  )
}
