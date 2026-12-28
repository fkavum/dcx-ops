import { Anchor, Badge, Modal, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { DataTable, type Column } from '../../../components/DataTable'
import { ErrorNote } from '../../../components/ErrorNote'
import { formatTime } from '../../../components/format'
import { logLink } from '../selection'
import { useMatches, type AlertMatch, type MatchOutcome } from './api'

const outcomes: Record<MatchOutcome, { label: string; color: string; title: string }> = {
  alerted: { label: 'message', color: 'red', title: 'Led to a message' },
  summary: { label: 'summary', color: 'red', title: 'The message at the end of the silence; this was the last line' },
  counted: { label: 'counted', color: 'gray', title: 'Not enough lines yet for a message' },
  held: { label: 'silence', color: 'blue', title: 'In the silence after a message: only counted' },
  muted: { label: 'muted', color: 'orange', title: 'The rule, the project or everything was muted' },
  notSent: { label: 'not sent', color: 'gray', title: 'This rule sends no messages, or there is no channel' },
}

/** The lines that a rule has found lately. */
export function MatchesDialog({ project, rule, onClose }: { project: string; rule: string; onClose: () => void }) {
  const matches = useMatches(project, rule)
  const columns: Column<AlertMatch>[] = [
    { key: 'time', title: 'Time', width: 180, render: ({ time }) => <Text fz="xs">{formatTime(time)}</Text> },
    {
      key: 'outcome',
      title: 'Result',
      width: 120,
      render: ({ outcome, count }) => (
        <Badge color={outcomes[outcome].color} tt="none" title={outcomes[outcome].title}>
          {outcomes[outcome].label}
          {count > 1 && ` · ${count}×`}
        </Badge>
      ),
    },
    {
      key: 'line',
      title: 'Line',
      render: ({ line, file }) => (
        <Text ff="monospace" fz="xs" style={{ overflowWrap: 'anywhere' }} title={file ?? undefined}>
          {line}
        </Text>
      ),
    },
    {
      key: 'log',
      title: 'Log',
      width: 170,
      render: ({ service, environment, source, line }) => (
        <Anchor component={Link} fz="xs" to={logLink({ project, service, environment, source }, line)} title="Open the log at this line, if it is still there">
          {service} · {source} ({environment})
        </Anchor>
      ),
    },
  ]
  return (
    <Modal opened onClose={onClose} title={`Matches of ${rule}`} size="80rem" centered>
      <ErrorNote error={matches.error} />
      <Text fz="xs" c="dimmed" mb="xs">
        The newest 200; in a flood only some of the lines are listed.
      </Text>
      <DataTable columns={columns} rows={matches.data ?? []} rowKey={({ time, line, service, source }) => `${time}${service}${source}${line}`} empty={matches.isPending ? 'Loading…' : 'Nothing has matched yet.'} />
    </Modal>
  )
}
