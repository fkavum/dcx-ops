import { Anchor, Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { isFinished, type AppConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { formatBytes, formatTime } from '../../components/format'
import { Panel } from '../../components/Panel'
import { StateBadge } from '../../components/StateBadge'
import { CopyAttachCommand } from './CopyAttachCommand'
import { RunNotifyBell } from './RunNotify'
import { StopSessionDialog } from './StopSessionDialog'
import { hostLabel, runPath, useRefreshSessions, useRemoveSessions, useSessions, type RemoteSession } from './api'

interface SessionsPanelProps {
  config: AppConfig
  /** '' = this PC. */
  host: string
  /** Only these, and without the sessions of others. */
  filter?: (session: RemoteSession) => boolean
}

/** The runs on one host, with stop and clean up. */
export function SessionsPanel({ config, host, filter }: SessionsPanelProps) {
  const navigate = useNavigate()
  const list = useSessions(host)
  const refresh = useRefreshSessions()
  const remove = useRemoveSessions(host)
  const [stopping, setStopping] = useState<string>()
  const [cleaning, setCleaning] = useState(false)
  const sessions = (list.data?.sessions ?? []).filter(filter ?? (() => true))
  const finished = sessions.filter(({ state }) => isFinished(state)).map(({ name }) => name)
  const others = filter ? [] : (list.data?.others ?? [])

  const columns: Column<RemoteSession>[] = [
    { key: 'state', title: 'State', width: 120, render: ({ state, exitCode }) => <StateBadge state={state} exitCode={exitCode} /> },
    {
      key: 'title',
      title: 'Run',
      render: ({ name, label }) => (
        <>
          <Anchor component={Link} to={runPath(host, name)} fz="sm" onClick={(event) => event.stopPropagation()}>
            {label.title}
          </Anchor>
          <Text c="dimmed" fz="xs">
            {name}
          </Text>
        </>
      ),
    },
    {
      key: 'project',
      title: 'Project',
      width: 120,
      render: ({ label }) => config.projects.find(({ id }) => id === label.project)?.name ?? label.project ?? 'General',
    },
    { key: 'started', title: 'Started', width: 190, render: ({ label }) => formatTime(label.startedAt) },
    { key: 'log', title: 'Log', width: 90, align: 'right', render: ({ logBytes }) => formatBytes(logBytes) },
    {
      key: 'actions',
      width: 110,
      align: 'right',
      render: (run) =>
        !isFinished(run.state) && (
          <Group gap={6} justify="flex-end" wrap="nowrap">
            <RunNotifyBell host={host} run={run} />
            <Button
              size="compact-xs"
              variant="light"
              color="red"
              onClick={(event) => {
                event.stopPropagation()
                setStopping(run.name)
              }}
            >
              Stop
            </Button>
          </Group>
        ),
    },
  ]

  return (
    <Panel
      title={`Runs in screen on ${hostLabel(host)}`}
      hint={list.isFetching ? 'asking the host…' : undefined}
      flush
      actions={
        <>
          {finished.length > 0 && (
            <Button variant="subtle" color="gray" onClick={() => setCleaning(true)}>
              Remove finished
            </Button>
          )}
          <Button variant="default" loading={list.isFetching} onClick={() => refresh(host)}>
            Refresh
          </Button>
        </>
      }
    >
      <ErrorNote error={list.error} />
      {list.data && !list.data.screenInstalled && <ErrorNote error={new Error('The program "screen" is not installed on this host.')} />}
      {(list.data || list.isPending) && (
        <DataTable
          columns={columns}
          rows={sessions}
          rowKey={({ name }) => name}
          onRowClick={({ name }) => navigate(runPath(host, name))}
          empty={list.isPending ? 'Asking the host…' : 'No runs.'}
        />
      )}
      {others.length > 0 && (
        <DataTable
          columns={[
            { key: 'name', title: 'Other screen sessions', render: ({ name }) => name },
            { key: 'attached', width: 110, render: ({ attached }) => (attached ? 'attached' : 'detached') },
            { key: 'copy', width: 230, align: 'right', render: ({ attachCommand }) => <CopyAttachCommand command={attachCommand} /> },
          ]}
          rows={others}
          rowKey={({ attachCommand }) => attachCommand}
        />
      )}
      <StopSessionDialog host={host} session={stopping} onClose={() => setStopping(undefined)} />
      <ConfirmDialog
        opened={cleaning}
        title="Remove finished runs"
        confirmLabel="Remove"
        danger
        onConfirm={() => remove.mutateAsync(finished)}
        onClose={() => setCleaning(false)}
      >
        Deletes the logs of {finished.length} finished {finished.length === 1 ? 'run' : 'runs'} on {hostLabel(host)}.
      </ConfirmDialog>
    </Panel>
  )
}
