import { Anchor, Badge, Button, Group, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { formatBytes, formatDuration, formatSoon, formatTime } from '../../../components/format'
import { formatAge } from '../../status/states'
import type { BackupInfo, BackupRun } from './api'

const results: Record<BackupRun['result'], { label: string; color: string }> = {
  succeeded: { label: 'done', color: 'teal' },
  failed: { label: 'failed', color: 'red' },
  skipped: { label: 'skipped', color: 'orange' },
}

/** "3 days ago", where hours say little. */
function ageOf(iso: string, now: number) {
  const days = Math.floor((now - Date.parse(iso)) / 86_400_000)
  return days >= 2 ? `${days} days ago` : formatAge(iso, now)
}

interface BackupCellProps {
  info: BackupInfo | undefined
  /** Nothing runs by itself in this instance. */
  isOff: boolean
  now: number
  isStarting: boolean
  /** URL of the Databases page. */
  base: string
  onEdit: () => void
  onRun: () => void
}

/** The schedule of a target, its last backup and the next one. */
export function BackupCell({ info, isOff, now, isStarting, base, onEdit, onRun }: BackupCellProps) {
  if (!info) return null
  const { target, backup, last, lastGood } = info
  if (!backup) {
    return (
      <Button size="compact-xs" variant="subtle" color="gray" aria-label={`Schedule backups of ${target}`} onClick={onEdit}>
        Schedule…
      </Button>
    )
  }

  const job = last?.parts.find((part) => part.error && part.jobId)?.jobId ?? last?.parts.find((part) => part.jobId)?.jobId
  return (
    <>
      <Group gap={6}>
        <Anchor component="button" type="button" fz="sm" ta="left" title={`${info.rules}\nClick to change`} aria-label={`Change the backups of ${target}`} onClick={onEdit}>
          {info.scheduleText}
        </Anchor>
        {!backup.enabled && <Badge color="gray" tt="none">off</Badge>}
        {info.isOverdue && (
          <Badge color="red" tt="none" title={`There should have been a good one by ${formatTime(info.overdueAt!)}`}>
            overdue
          </Badge>
        )}
      </Group>
      {last ? (
        <Text fz="xs" c="dimmed" title={`${formatTime(last.startedAt)}\n${last.message}`}>
          <Text span inherit c={results[last.result].color}>
            {results[last.result].label}
          </Text>{' '}
          {ageOf(last.endedAt, now)}
          {last.result === 'succeeded' && ` · ${formatBytes(last.size)}`}
          {job && (
            <>
              {' · '}
              <Anchor component={Link} to={`${base}/jobs/${job}`} inherit>
                output
              </Anchor>
            </>
          )}
        </Text>
      ) : (
        <Text fz="xs" c="dimmed">
          no backup yet
        </Text>
      )}
      {last && last.result !== 'succeeded' && (
        <Text fz="xs" c={results[last.result].color} lineClamp={2} title={last.message} style={{ overflowWrap: 'anywhere' }}>
          {last.message}
        </Text>
      )}
      {last && last.result !== 'succeeded' && (
        <Text fz="xs" c="dimmed">
          {lastGood ? `last good one ${ageOf(lastGood.endedAt, now)} · ${formatBytes(lastGood.size)}` : 'no good one yet'}
        </Text>
      )}
      {last?.cleanupProblem && (
        <Text fz="xs" c="orange" lineClamp={2} title={last.cleanupProblem}>
          Old ones could not be removed: {last.cleanupProblem}
        </Text>
      )}
      {backup.enabled && (
        <Anchor component="button" type="button" fz="xs" c="dimmed" ta="left" display="block" title="Click to change" aria-label={`Messages about the backups of ${target}`} onClick={onEdit}>
          {!backup.notify?.enabled ? 'no message when a backup fails' : backup.notifySuccess ? 'message after each backup' : 'message when a backup fails'}
        </Anchor>
      )}
      <Group gap={6}>
        <Text fz="xs" c="dimmed">
          {info.runningSince ? `running for ${formatDuration(info.runningSince, null)}` : info.nextRun ? `next ${formatSoon(info.nextRun)}` : backup.enabled && isOff ? 'nothing runs by itself in this instance' : ''}
        </Text>
        <Button size="compact-xs" variant="subtle" loading={isStarting || !!info.runningSince} aria-label={`Back up ${target} now`} onClick={onRun}>
          Run now
        </Button>
      </Group>
    </>
  )
}
