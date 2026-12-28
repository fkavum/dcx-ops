import { ActionIcon, Alert, Badge, Button, Group, Menu, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, Route, Routes, useNavigate } from 'react-router-dom'
import { useJobs } from '../../api/hooks'
import { isFinished, type JobInfo, type LogSourceConfig, type ProjectConfig, type StartModeConfig } from '../../api/types'
import type { ProjectSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { EmptyState } from '../../components/EmptyState'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { PaneGrid } from '../../components/PaneGrid'
import { Panel } from '../../components/Panel'
import { TerminalPane } from '../../components/TerminalPane'
import { addOpenLog } from '../logs/selection'
import { NotifyBell } from '../status/NotifyBell'
import { useServices, useStart, type ServiceStatus } from './api'
import ServicesEditor, { NoServices } from './edit/ServicesEditor'
import { inSentence, modesOf, stopScript } from './scripts'
import { StartDialog } from './StartDialog'
import { StopDialog } from './StopDialog'

const stateColors = { stopped: 'gray', starting: 'blue', running: 'teal' }
const originNames = { docker: 'in Docker', process: 'by the app', outside: 'outside the app' }

export default function ServicesPage(props: ProjectSectionProps) {
  return (
    <Routes>
      <Route path="edit/*" element={<ServicesEditor {...props} />} />
      <Route path="*" element={<Services {...props} />} />
    </Routes>
  )
}

function Services({ project }: ProjectSectionProps) {
  const status = useServices(project.id)
  const jobs = useJobs({ project: project.id })
  const start = useStart(project.id)
  const navigate = useNavigate()
  const [starting, setStarting] = useState<StartModeConfig | null>(null)
  const [stopping, setStopping] = useState<string | null>(null)
  const [closed, setClosed] = useState<string[]>([])

  const services = status.data?.services ?? []
  const modes = modesOf(project)
  const panes = visibleJobs(jobs.data ?? []).filter(({ id }) => !closed.includes(id))
  const busy = (jobs.data ?? []).some(({ kind, state }) => (kind === 'service-start' || kind === 'service-stop') && !isFinished(state))

  function openLogs(service: ServiceStatus) {
    const local = localPlace(project, service)
    const source = localLogSource(local?.logSources ?? [], service)
    if (local && source) addOpenLog({ project: project.id, service: service.name, environment: local.environment, source })
    navigate(`/projects/${project.id}/logs`)
  }

  if (project.services.length === 0) {
    return (
      <Page title="Services" actions={<Button component={Link} to="edit" variant="default">Edit services</Button>}>
        <NoServices project={project.id} />
      </Page>
    )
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
      width: 270,
      render: (service) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          {project.services.find(({ name }) => name === service.name)?.environments.some(({ logSources }) => logSources.length > 0) ? (
            <Button size="compact-xs" variant="subtle" onClick={() => openLogs(service)}>
              Logs
            </Button>
          ) : null}
          {service.state === 'stopped' && service.modes.length > 0 && (
            <StartMenu
              modes={modes.filter(({ id }) => service.modes.includes(id))}
              disabled={busy || start.isPending}
              onStart={(mode) => start.mutate({ mode, service: service.name })}
            />
          )}
          {service.state !== 'stopped' && (
            <Button
              size="compact-xs"
              variant="light"
              color="red"
              disabled={service.origin === 'outside' && !service.canStopOutside}
              title={service.origin === 'outside' && !service.canStopOutside ? 'Started outside the app: stop it there, or stop the whole project' : undefined}
              onClick={() => setStopping(service.name)}
            >
              Stop
            </Button>
          )}
          <NotifyBell id={`service/${project.id}/${service.name}`} title={service.name} projects={[project.id]} />
          <Button component={Link} to={`edit/${encodeURIComponent(service.name)}`} size="compact-xs" variant="subtle" color="gray" aria-label={`Edit ${service.name}`}>
            Edit
          </Button>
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
            <Button
              key={mode.id}
              title={mode.description ?? undefined}
              disabled={busy}
              variant={mode === modes[0] ? 'filled' : 'light'}
              onClick={() => setStarting(mode)}
            >
              Start {inSentence(mode.name)}…
            </Button>
          ))}
          {project.services.length > 0 && (
            <Button color="red" variant="light" disabled={busy} onClick={() => setStopping('all')}>
              Stop…
            </Button>
          )}
          <Button component={Link} to="edit" variant="default">
            Edit services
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
          <DataTable columns={columns} rows={services} rowKey={({ name }) => name} empty={status.isLoading ? 'Loading…' : 'No answer yet.'} />
        </Panel>
      </div>
      {modes.length === 0 && (
        <Text fz="sm" c="orange">
          Nothing says yet how these services start, so there is no Start button. Use Edit on a service and choose a way under “How it starts”.
        </Text>
      )}
      {!stopScript(project) && project.stop?.kind !== 'command' && services.length > 0 && (
        <Text c="dimmed" fz="xs">
          No script stops this project: Stop ends each service on its own, and leaves containers that other projects use.
        </Text>
      )}
      <Text c="dimmed" fz="xs">
        When DCX Ops closes, services in Docker keep running and services that run in its jobs stop.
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
      <StartDialog project={project} mode={starting} onClose={() => setStarting(null)} />
      <StopDialog project={project} services={services} target={stopping} onClose={() => setStopping(null)} />
    </Page>
  )
}

function StartMenu({ modes, disabled, onStart }: { modes: StartModeConfig[]; disabled: boolean; onStart: (mode: string) => void }) {
  return (
    <Menu position="bottom-end">
      <Menu.Target>
        <Button size="compact-xs" variant="light" disabled={disabled}>
          Start ▾
        </Button>
      </Menu.Target>
      <Menu.Dropdown>
        {modes.map((mode) => (
          <Menu.Item key={mode.id} onClick={() => onStart(mode.id)}>
            {mode.name}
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

const localPlace = (project: ProjectConfig, { name }: ServiceStatus) =>
  project.services.find((service) => service.name === name)?.environments.find(({ environment }) => environment.toLowerCase() === 'local')

/** The configured source that shows what runs right now: the container, or the file a process on this PC writes. */
function localLogSource(sources: LogSourceConfig[], status: ServiceStatus) {
  const docker = sources.find(({ type }) => type === 'docker')
  const files = sources.filter(({ type }) => type === 'file')
  // Several files: the last one is that of the process, by the usual order "docker, manual".
  return (status.origin === 'process' || status.origin === 'outside' ? files.at(-1) : (docker ?? files[0]))?.name
}
