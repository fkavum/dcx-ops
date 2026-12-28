import { Alert, Anchor, Badge, Button, Switch, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useBackgroundTasks, useTaskChanges, type BackgroundTask, type TaskRun } from '../../api/background'
import type { GeneralSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { formatDuration, formatSoon, formatTime, formatUntil } from '../../components/format'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { formatAge } from '../status/states'
import { useNow } from '../status/useNow'

const results: Record<TaskRun['result'], { label: string; color: string }> = {
  succeeded: { label: 'done', color: 'teal' },
  failed: { label: 'failed', color: 'red' },
  timedOut: { label: 'took too long', color: 'red' },
  interrupted: { label: 'interrupted', color: 'orange' },
}

/** Everything the app does by itself, whether or not a page is open. */
export default function BackgroundPage({ config }: GeneralSectionProps) {
  const tasks = useBackgroundTasks()
  const { run, setEnabled } = useTaskChanges()
  const now = useNow(1000)

  const columns: Column<BackgroundTask>[] = [
    {
      key: 'on',
      title: 'On',
      width: 60,
      render: (task) => (
        <Switch
          aria-label={`${task.title} on or off`}
          checked={task.enabled}
          disabled={setEnabled.isPending}
          onChange={(event) => setEnabled.mutate({ id: task.id, enabled: event.currentTarget.checked })}
        />
      ),
    },
    {
      key: 'title',
      title: 'Task',
      render: (task) => (
        <>
          <Text fz="sm" fw={500}>
            {task.project && `${config.projects.find(({ id }) => id === task.project)?.name ?? task.project} · `}
            {task.page ? (
              <Anchor component={Link} to={task.page} inherit>
                {task.title}
              </Anchor>
            ) : (
              task.title
            )}
          </Text>
          <Text c="dimmed" fz="xs">
            {task.description}
          </Text>
        </>
      ),
    },
    { key: 'schedule', title: 'When', width: 170, render: (task) => task.scheduleText },
    {
      key: 'last',
      title: 'Last run',
      width: '32%',
      render: ({ lastRun }) =>
        lastRun ? (
          <>
            <Badge color={results[lastRun.result].color} tt="none">
              {results[lastRun.result].label}
            </Badge>{' '}
            <Text span fz="xs" c="dimmed" title={formatTime(lastRun.startedAt)}>
              {formatAge(lastRun.startedAt, now)}, took {formatDuration(lastRun.startedAt, lastRun.endedAt)}
            </Text>
            <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
              {lastRun.message}
            </Text>
          </>
        ) : (
          <Text fz="xs" c="dimmed">
            never
          </Text>
        ),
    },
    {
      key: 'next',
      title: 'Next run',
      width: 150,
      render: ({ runningSince, nextRun, enabled }) =>
        runningSince ? (
          <Badge color="blue" tt="none">
            running for {formatDuration(runningSince, null)}
          </Badge>
        ) : nextRun ? (
          <span title={formatTime(nextRun)}>
            {formatSoon(nextRun)}{' '}
            <Text span fz="xs" c="dimmed">
              {formatUntil(nextRun, now)}
            </Text>
          </span>
        ) : (
          <Text fz="xs" c="dimmed">
            {enabled ? 'never' : 'off'}
          </Text>
        ),
    },
    {
      key: 'run',
      width: 90,
      align: 'right',
      render: ({ id, runningSince }) => (
        <Button size="compact-xs" variant="default" loading={!!runningSince || (run.isPending && run.variables === id)} onClick={() => run.mutate(id)}>
          Run now
        </Button>
      ),
    },
  ]

  return (
    <Page title="Background tasks">
      {tasks.data?.isOff && (
        <Alert color="orange" py="xs">
          This instance was started with DCX_OPS_BACKGROUND=off: nothing runs by itself.
        </Alert>
      )}
      <ErrorNote error={tasks.error ?? run.error ?? setEnabled.error} />
      <Panel flush title="What DCX Ops does by itself" hint="While it is running, also with no page open. A run missed meanwhile is made up for once">
        <DataTable columns={columns} rows={tasks.data?.tasks ?? []} rowKey={({ id }) => id} empty={tasks.isPending ? 'Loading…' : 'Nothing.'} />
      </Panel>
    </Page>
  )
}
