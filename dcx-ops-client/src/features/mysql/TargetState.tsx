import { Alert, Button, Group, Text } from '@mantine/core'
import { ApiError } from '../../api/client'
import { ErrorNote } from '../../components/ErrorNote'
import { stateOf, useCheck, type StatusEntry } from '../status/api'
import { stateColors, stateLabels } from '../status/states'
import { StatusDot } from '../status/StatusDot'
import { StatusReason } from '../status/StatusReason'

export function TargetState({ entry }: { entry: StatusEntry | undefined }) {
  const state = entry ? stateOf(entry) : 'unknown'
  return (
    <Group gap={6} wrap="nowrap" component="span">
      <StatusDot state={state} checking={entry?.checking} />
      <Text span fz="xs" c={entry?.result ? `var(--mantine-color-${stateColors[state]}-text)` : 'dimmed'} style={{ whiteSpace: 'nowrap' }}>
        {entry?.result ? stateLabels[state] : entry?.checking ? 'checking…' : 'not checked'}
      </Text>
    </Group>
  )
}

/** An option of a <Select> of targets. */
export function TargetOption({ label, entry }: { label: string; entry: StatusEntry | undefined }) {
  return (
    <Group justify="space-between" wrap="nowrap" flex={1} title={entry?.result?.message}>
      <span>{label}</span>
      <TargetState entry={entry} />
    </Group>
  )
}

interface TargetNoticeProps {
  entry: StatusEntry | undefined
  /** URL of the Databases page. */
  base: string
  /** Of an attempt; without it the last check is shown. */
  error?: Error | null
  onTry: () => void
}

/** In place of the content: why the target cannot be used, and what to do. */
export function TargetNotice({ entry, base, error, onTry }: TargetNoticeProps) {
  const check = useCheck()
  const problem = error instanceof ApiError ? error.problem : error ? undefined : entry?.result?.problem
  if (error && !problem) return <ErrorNote error={error} />
  const message = error?.message ?? entry?.result?.message
  if (!entry || !message) return <ErrorNote error={error} />
  return (
    <Alert color={problem === 'targetConfig' || problem === 'hostConfig' || problem === 'sshNotSetUp' ? 'orange' : 'red'} py="xs" role="alert">
      <StatusReason message={message} problem={problem} item={entry.item} databases={base}>
        <Button size="compact-xs" variant="subtle" loading={entry.checking} onClick={() => check.mutate({ ids: [entry.item.id] })}>
          Check again
        </Button>
        <Button size="compact-xs" variant="subtle" color="gray" onClick={onTry}>
          {error ? 'Try again' : 'Try anyway'}
        </Button>
      </StatusReason>
    </Alert>
  )
}
