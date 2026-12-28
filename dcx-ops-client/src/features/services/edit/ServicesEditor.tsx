import { Alert, Anchor, Badge, Button, Code, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, Route, Routes, useLocation, useNavigate, useParams } from 'react-router-dom'
import { useProjectChange } from '../../../api/projects'
import type { ServiceConfig, StartModeConfig } from '../../../api/types'
import type { ProjectSectionProps } from '../../../app/sections'
import { DataTable, type Column } from '../../../components/DataTable'
import { EmptyState } from '../../../components/EmptyState'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { ErrorNote } from '../../../components/ErrorNote'
import { MoveButtons } from '../../../components/MoveButtons'
import { Page } from '../../../components/Page'
import { Panel } from '../../../components/Panel'
import { RemoveDialog } from '../../projects/RemoveDialog'
import { ModeDialog } from './ModeDialog'
import { ProjectStopDialog } from './ProjectStopDialog'
import { ServiceForm } from './ServiceForm'

/** Below the Services page: what the project consists of. The page itself stays for starting and stopping. */
export default function ServicesEditor(props: ProjectSectionProps) {
  return (
    <Routes>
      <Route index element={<ServiceList {...props} />} />
      <Route path="new" element={<ServiceForm project={props.project} />} />
      <Route path=":service" element={<EditService {...props} />} />
    </Routes>
  )
}

function EditService({ project }: ProjectSectionProps) {
  const { service: name } = useParams()
  const service = project.services.find((item) => item.name === name)
  return service ? (
    <ServiceForm key={service.name} project={project} service={service} />
  ) : (
    <Page title="Services">
      <EmptyState title="No such service">
        <Anchor component={Link} to={`/projects/${project.id}/services/edit`}>
          All services of {project.name}
        </Anchor>
      </EmptyState>
    </Page>
  )
}

type Open = { kind: 'remove'; service: string } | { kind: 'mode'; mode?: StartModeConfig } | { kind: 'removeMode'; mode: StartModeConfig } | { kind: 'stop' }

function ServiceList({ project }: ProjectSectionProps) {
  const base = `/projects/${project.id}`
  const navigate = useNavigate()
  const change = useProjectChange()
  const [open, setOpen] = useState<Open>()
  const close = () => setOpen(undefined)
  const { state } = useLocation()
  const { saved, isNew } = (state ?? {}) as { saved?: string; isNew?: boolean }
  const savedService = project.services.find(({ name }) => name === saved)
  const sort = (place: string[]) => (order: string[]) => change.mutate({ project: project.id, place, do: 'sort', order })
  const modeName = (id: string) => project.modes.find((mode) => mode.id === id)?.name ?? id
  const names = project.services.map(({ name }) => name)
  const modeIds = project.modes.map(({ id }) => id)

  const serviceColumns: Column<ServiceConfig>[] = [
    { key: 'move', width: 60, render: ({ name }) => <MoveButtons keys={names} item={name} disabled={change.isPending} onSort={sort(['services'])} /> },
    {
      key: 'name',
      title: 'Service',
      render: ({ name, description }) => (
        <>
          <Anchor component={Link} to={encodeURIComponent(name)} fz="sm" fw={500}>
            {name}
          </Anchor>
          <Text c="dimmed" fz="xs">
            {description}
          </Text>
        </>
      ),
    },
    {
      key: 'start',
      title: 'Starts by itself',
      render: ({ start }) =>
        start.length > 0 ? (
          <Group gap={4}>
            {start.map(({ mode, kind }) => (
              <Badge key={mode} color="gray" tt="none">
                {modeName(mode)}: {kind === 'compose' ? 'compose' : 'command'}
              </Badge>
            ))}
          </Group>
        ) : (
          <Text c="dimmed" fz="xs">
            {project.modes.some((mode) => mode.start) ? 'by the script of the project' : 'no way to start yet'}
          </Text>
        ),
    },
    {
      key: 'places',
      title: 'Where',
      render: ({ environments }) => (
        <Group gap={6}>
          {environments.map(({ environment, container, ports, logSources }) => (
            <span key={environment} title={[container && `container ${container}`, ports.length > 0 && `ports ${ports.join(', ')}`, `${logSources.length} log sources`].filter(Boolean).join(' · ')}>
              <EnvironmentTag name={environment} projects={[project.id]} />
            </span>
          ))}
        </Group>
      ),
    },
    {
      key: 'actions',
      align: 'right',
      width: 170,
      render: ({ name }) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          <Button component={Link} to={encodeURIComponent(name)} size="compact-xs" variant="subtle" aria-label={`Edit ${name}`}>
            Edit
          </Button>
          <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${name}`} onClick={() => setOpen({ kind: 'remove', service: name })}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  const modeColumns: Column<StartModeConfig>[] = [
    { key: 'move', width: 60, render: ({ id }) => <MoveButtons keys={modeIds} item={id} disabled={change.isPending} onSort={sort(['modes'])} /> },
    { key: 'name', title: 'Button', render: ({ name, description }) => (<>{name}<Text c="dimmed" fz="xs">{description}</Text></>) },
    { key: 'runsIn', title: 'Starts', render: ({ runsIn }) => (runsIn === 'docker' ? 'containers' : 'processes of the app') },
    {
      key: 'by',
      title: 'By',
      render: ({ id, start }) => {
        const count = project.services.filter((service) => service.start.some(({ mode }) => mode === id)).length
        if (start) return <>the {start.kind} <Code>{start.script}</Code>{count > 0 && ` and ${count} on their own`}</>
        return count > 0 ? `${count} of ${project.services.length} services, each on its own` : <Text span c="dimmed" fz="sm">no service uses it yet, so there is no button</Text>
      },
    },
    {
      key: 'actions',
      align: 'right',
      width: 170,
      render: (mode) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="subtle" aria-label={`Edit ${mode.name}`} onClick={() => setOpen({ kind: 'mode', mode })}>
            Edit…
          </Button>
          <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${mode.name}`} onClick={() => setOpen({ kind: 'removeMode', mode })}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <Page
      title="Edit services"
      actions={
        <>
          <Button component={Link} to={`${base}/services`} variant="default">
            Back to Services
          </Button>
          <Button component={Link} to="new">
            Add service
          </Button>
        </>
      }
    >
      {savedService && (
        <Alert color="teal" py="xs" role="status">
          <Text fz="sm">
            {isNew ? `${saved} was added. ` : `${saved} is saved. `}
            {isNew && (
              <>
                Next:{' '}
                <Anchor component={Link} to={`${base}/services`} inherit>
                  start it
                </Anchor>
                , or{' '}
                <Anchor component={Link} to={`${base}/logs/edit?${new URLSearchParams({ add: 'local', service: saved! })}`} inherit>
                  add a log source
                </Anchor>{' '}
                to follow what it writes.
              </>
            )}
          </Text>
        </Alert>
      )}
      <ErrorNote error={change.error} />
      {project.services.length === 0 ? (
        <NoServices project={project.id} />
      ) : (
        <Panel flush title="Services" hint="Started in this order">
          <DataTable columns={serviceColumns} rows={project.services} rowKey={({ name }) => name} />
        </Panel>
      )}

      {(project.services.length > 0 || project.modes.length > 0) && (
        <>
          <Panel
            flush
            title="Ways to start"
            hint="Each is a Start button on the Services page. Most projects need one or two"
            actions={
              <Button variant="default" onClick={() => setOpen({ kind: 'mode' })}>
                Add a way…
              </Button>
            }
          >
            <DataTable columns={modeColumns} rows={project.modes} rowKey={({ id }) => id} empty="None yet. The form of a service offers the usual ones." />
          </Panel>
          <Panel
            title="Stopping the whole project"
            actions={
              <Button variant="default" onClick={() => setOpen({ kind: 'stop' })}>
                Edit…
              </Button>
            }
          >
            <Text fz="sm">
              {project.stop?.kind === 'script' ? (
                <>
                  By the script <Code>{project.stop.script}</Code>.
                </>
              ) : project.stop?.kind === 'command' ? (
                'By a command.'
              ) : (
                'Every service is stopped the way it says itself. Containers that other projects use too are left alone.'
              )}
              {project.stop?.freePorts && ' Then what still listens on the ports is ended.'}
            </Text>
          </Panel>
        </>
      )}

      {open?.kind === 'remove' && (
        <RemoveDialog project={project.id} place={['services', open.service]} what={`the service ${open.service}`} onRemoved={() => navigate('.', { replace: true, state: null })} onClose={close}>
          It is taken out of the project here, with its log sources. Its container, files and data stay. If it runs, it goes on running: stop it first if you do not want that.
        </RemoveDialog>
      )}
      {open?.kind === 'removeMode' && (
        <RemoveDialog project={project.id} place={['modes', open.mode.id]} what={`the way to start “${open.mode.name}”`} onClose={close}>
          Its button goes away. Services and scripts stay.
        </RemoveDialog>
      )}
      {open?.kind === 'mode' && <ModeDialog project={project} mode={open.mode} onClose={close} />}
      {open?.kind === 'stop' && <ProjectStopDialog project={project} onClose={close} />}
    </Page>
  )
}

/** For a project without any, here and on the Services page. */
export function NoServices({ project }: { project: string }) {
  return (
    <EmptyState title="No services yet">
      A service is one part of the project that can be started on this PC: a web server, a client, a database. Say once how it starts, with docker compose or any command; then
      it has a Start and a Stop button here, its state, and its output.
      <Group justify="center" mt="sm">
        <Button component={Link} to={`/projects/${project}/services/edit/new`}>
          Add the first service
        </Button>
      </Group>
    </EmptyState>
  )
}
