import { ActionIcon, Alert, Badge, Button, Group, Menu, Text } from '@mantine/core'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useJobs } from '../../api/hooks'
import { isFinished, type JobInfo, type ProjectConfig } from '../../api/types'
import type { ProjectSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { EmptyState } from '../../components/EmptyState'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { PaneGrid } from '../../components/PaneGrid'
import { Panel } from '../../components/Panel'
import { TerminalPane } from '../../components/TerminalPane'
import { addOpenLog } from '../logs/selection'
import { useServices, useStart, type ServiceStatus, type StartMode } from './api'
import { runScript, stopScript } from './scripts'
import { StartDialog } from './StartDialog'
import { StopDialog } from './StopDialog'

const stateColors = { stopped: 'gray', starting: 'blue', running: 'teal' }
const originNames = { docker: 'in Docker', source: 'from source', outside: 'outside the app' }

export default function ServicesPage({ config, project }: ProjectSectionProps) {
  const status = useServices(project.id)
  const jobs = useJobs({ project: project.id })
  const start = useStart(project.id)
  const navigate = useNavigate()
  const [startOpen, setStartOpen] = useState(false)
  const [stopping, setStopping] = useState<string | null>(null)
  const [closed, setClosed] = useState<string[]>([])

  const services = status.data?.services ?? []
  const modes = (['docker', 'manual'] as const).filter((mode) => runScript(project, mode))
  const panes = visibleJobs(jobs.data ?? []).filter(({ id }) => !closed.includes(id))
  const busy = (jobs.data ?? []).some(({ kind, state }) => (kind === 'service-start' || kind === 'service-stop') && !isFinished(state))

  function openLogs(service: ServiceStatus) {
    const source = localLogSource(config.hosts, project, service)
    if (source) addOpenLog({ project: project.id, service: service.name, source })
    navigate(`/projects/${project.id}/logs`)
  }

  const columns: Column<ServiceStatus>[] = [
    { key: 'name', title: 'Service', width: 140, render: ({ name }) => <Text fw={500} fz="sm">{name}</Text> },
    {
      key: 'state',
      title: 'State',
      width: 220,
      render: ({ state, origin }) => (
        <Group gap={6} wrap="nowrap">
          <Badge color={stateColors[state]} tt="none">
            {state}
          </Badge>
          {origin && (
            <Text span c="dimmed" fz="xs">
              {originNames[origin]}
            </Text>
          )}
        </Group>
      ),
    },
    {
      key: 'ports',
      title: 'Ports',
      width: 140,
      render: ({ ports }) => (
        <Group gap={6}>
          {ports.map(({ port, listening }) => (
            <Text key={port} span fz="xs" ff="monospace" c={listening ? 'teal' : 'dimmed'} title={listening ? 'listening' : 'free'}>
              {port}
            </Text>
          ))}
        </Group>
      ),
    },
    {
      key: 'detail',
      title: 'Details',
      render: ({ detail, sharedWith }) => (
        <Text c="dimmed" fz="xs">
          {[detail, sharedWith.length > 0 && `shared with ${sharedWith.join(', ')}`].filter(Boolean).join(' · ')}
        </Text>
      ),
    },
    {
      key: 'actions',
      align: 'right',
      width: 190,
      render: (service) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          {project.services.find(({ name }) => name === service.name)?.logSources.length ? (
            <Button size="compact-xs" variant="subtle" onClick={() => openLogs(service)}>
              Logs
            </Button>
          ) : null}
          {service.state === 'stopped' && modes.length > 0 && (
            <StartMenu modes={modes} disabled={busy || start.isPending} onStart={(mode) => start.mutate({ mode, service: service.name })} />
          )}
          {service.state !== 'stopped' && (
            <Button
              size="compact-xs"
              variant="light"
              color="red"
              disabled={service.origin === 'outside'}
              title={service.origin === 'outside' ? 'Started outside the app: stop it there, or stop the whole project' : undefined}
              onClick={() => setStopping(service.name)}
            >
              Stop
            </Button>
          )}
        </Group>
      ),
    },
  ]

  return (
    <Page
      fill
      title="Services"
      actions={
        <>
          {modes.map((mode) => (
            <Button key={mode} disabled={busy} loading={start.isPending} variant={mode === modes[0] ? 'filled' : 'light'} onClick={() => start.mutate({ mode })}>
              {mode === 'docker' ? 'Start in Docker' : 'Start from source'}
            </Button>
          ))}
          {modes.length > 0 && (
            <Button variant="default" disabled={busy} onClick={() => setStartOpen(true)}>
              Options / my terminal…
            </Button>
          )}
          <Button color="red" variant="light" disabled={busy} onClick={() => setStopping('all')}>
            Stop…
          </Button>
        </>
      }
    >
      <ErrorNote error={start.error ?? status.error ?? jobs.error} />
      {status.data?.dockerError && (
        <Alert color="yellow" py="xs">
          Containers are not shown: {status.data.dockerError}
        </Alert>
      )}
      <div style={{ flexShrink: 0 }}>
        <Panel flush>
          <DataTable columns={columns} rows={services} rowKey={({ name }) => name} empty={status.isLoading ? 'Loading…' : 'No services in the config.'} />
        </Panel>
      </div>
      {!stopScript(project) && services.length > 0 && (
        <Text c="dimmed" fz="xs">
          No script with the role "stop" in the config: Stop only ends the app's jobs and this project's own containers.
        </Text>
      )}
      <Text c="dimmed" fz="xs">
        When DCX Ops closes, services in Docker keep running and services started from source stop.
      </Text>
      {panes.length === 0 ? (
        <EmptyState title="Nothing started from here">
          Each service you start gets a pane with its output. For one that runs already, use its Logs button.
        </EmptyState>
      ) : (
        <PaneGrid>
          {panes.map((job) => (
            <TerminalPane
              key={job.id}
              streamId={job.id}
              title={job.title}
              actions={
                isFinished(job.state) && (
                  <ActionIcon aria-label={`Close ${job.title}`} onClick={() => setClosed([...closed, job.id])}>
                    ✕
                  </ActionIcon>
                )
              }
            />
          ))}
        </PaneGrid>
      )}
      <StartDialog project={project} opened={startOpen} onClose={() => setStartOpen(false)} />
      <StopDialog project={project} services={services} target={stopping} onClose={() => setStopping(null)} />
    </Page>
  )
}

function StartMenu({ modes, disabled, onStart }: { modes: StartMode[]; disabled: boolean; onStart: (mode: StartMode) => void }) {
  return (
    <Menu position="bottom-end">
      <Menu.Target>
        <Button size="compact-xs" variant="light" disabled={disabled}>
          Start ▾
        </Button>
      </Menu.Target>
      <Menu.Dropdown>
        {modes.map((mode) => (
          <Menu.Item key={mode} onClick={() => onStart(mode)}>
            {mode === 'docker' ? 'In Docker' : 'From source'}
          </Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  )
}

/** What runs now, and what went wrong since the last start or stop. Older history is under General / Jobs. */
function visibleJobs(jobs: JobInfo[]): JobInfo[] {
  const own = jobs.filter(({ kind }) => kind.startsWith('service'))
  const lastAction = own.find(({ kind }) => kind !== 'service') // newest first
  const isRecent = (job: JobInfo) => !lastAction || job.createdAt >= lastAction.createdAt
  const visible = own.filter(
    (job) =>
      !isFinished(job.state) ||
      (isRecent(job) && (job.state === 'failed' || (job.kind === 'service' && job.state === 'succeeded'))),
  )
  // After a stop, what it did is more useful than an empty page.
  if (visible.length === 0 && lastAction?.kind === 'service-stop') return [lastAction]
  return visible.sort((a, b) => a.createdAt.localeCompare(b.createdAt))
}

/** The configured source that shows what runs right now: the container, or the file a process on this PC writes. */
function localLogSource(hosts: { name: string; kind: string }[], project: ProjectConfig, status: ServiceStatus) {
  const sources = project.services
    .find(({ name }) => name === status.name)!
    .logSources.filter(({ host }) => !host || hosts.some(({ name, kind }) => name === host && kind === 'local'))
  const docker = sources.find(({ type }) => type === 'docker')
  const file = sources.find(({ type, name }) => type === 'file' && name === 'manual') ?? sources.find(({ type }) => type === 'file')
  return (status.origin === 'source' || status.origin === 'outside' ? file : (docker ?? file))?.name
}
