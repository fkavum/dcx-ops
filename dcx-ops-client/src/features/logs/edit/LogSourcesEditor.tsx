import { Button, Code, Group, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useProjectChange } from '../../../api/projects'
import type { LogSourceConfig } from '../../../api/types'
import type { ProjectSectionProps } from '../../../app/sections'
import { DataTable, type Column } from '../../../components/DataTable'
import { EmptyState } from '../../../components/EmptyState'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { ErrorNote } from '../../../components/ErrorNote'
import { MoveButtons } from '../../../components/MoveButtons'
import { Page } from '../../../components/Page'
import { Panel } from '../../../components/Panel'
import { RemoveDialog } from '../../projects/RemoveDialog'
import { AlertDialog } from '../alerts/AlertDialog'
import { LogSourceDialog } from './LogSourceDialog'

interface Row {
  service: string
  /** As the service writes it. */
  environment: string
  container: string | null
  source: LogSourceConfig
  /** The names next to it, in their order. */
  keys: string[]
}

/** All log sources of a project. Links open the form with ?add=<environment>&service=<service>. */
export default function LogSourcesEditor({ config, project }: ProjectSectionProps) {
  const [params, setParams] = useSearchParams()
  const change = useProjectChange()
  const [editing, setEditing] = useState<{ environment: string; service: string; source?: LogSourceConfig }>()
  const [removing, setRemoving] = useState<Row>()
  const [watching, setWatching] = useState<Row>()
  const services = project.services.map(({ name }) => name)
  const nameOf = (environment: string) => project.environments.find(({ name }) => name.toLowerCase() === environment.toLowerCase())?.name

  const asked = params.get('add')
  const linked = asked !== null && services.length > 0 ? { environment: nameOf(asked) ?? 'local', service: services.find((name) => name === params.get('service')) ?? services[0], source: undefined } : undefined
  const open = editing ?? linked
  const close = () => {
    setEditing(undefined)
    if (asked !== null) setParams({}, { replace: true })
  }

  if (services.length === 0) {
    return (
      <Page title="Edit log sources">
        <EmptyState title="First a service">
          A log source belongs to a service: say first what the project consists of.
          <Group justify="center" mt="sm">
            <Button component={Link} to={`/projects/${project.id}/services/edit/new`}>
              Add a service
            </Button>
          </Group>
        </EmptyState>
      </Page>
    )
  }

  const columns: Column<Row>[] = [
    {
      key: 'move',
      width: 60,
      render: ({ service, environment, source, keys }) =>
        keys.length > 1 && (
          <MoveButtons keys={keys} item={source.name} disabled={change.isPending} onSort={(order) => change.mutate({ project: project.id, place: ['services', service, 'environments', environment, 'logSources'], do: 'sort', order })} />
        ),
    },
    { key: 'service', title: 'Service', width: 140, render: ({ service }) => service },
    { key: 'name', title: 'Log', width: 140, render: ({ source }) => <b>{source.name}</b> },
    {
      key: 'what',
      title: 'What is followed',
      render: ({ source, container }) =>
        source.type === 'docker' ? (
          <>
            container <Code>{source.container ?? container}</Code>
          </>
        ) : (
          <>
            {source.newestOnly ? 'newest of ' : 'file '}
            <Code style={{ overflowWrap: 'anywhere' }}>{source.path}</Code>
          </>
        ),
    },
    {
      key: 'actions',
      align: 'right',
      width: 210,
      render: (row) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="subtle" aria-label={`Add an alert for ${row.service} ${row.source.name}`} title="A message when a line of this log matches" onClick={() => setWatching(row)}>
            Alert…
          </Button>
          <Button size="compact-xs" variant="subtle" aria-label={`Edit ${row.service} ${row.source.name}`} onClick={() => setEditing(row)}>
            Edit…
          </Button>
          <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${row.service} ${row.source.name}`} onClick={() => setRemoving(row)}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <Page
      title="Edit log sources"
      actions={
        <>
          <Button component={Link} to={`/projects/${project.id}/logs`} variant="default">
            Back to Logs
          </Button>
          <Button onClick={() => setEditing({ environment: 'local', service: services[0] })}>Add log source</Button>
        </>
      }
    >
      <ErrorNote error={change.error} />
      {project.environments.map((environment) => {
        const rows = project.services.flatMap((service) =>
          service.environments
            .filter((place) => place.environment.toLowerCase() === environment.name.toLowerCase())
            .flatMap((place) => place.logSources.map((source): Row => ({ service: service.name, environment: place.environment, container: place.container, source, keys: place.logSources.map(({ name }) => name) }))),
        )
        const isLocal = environment.name.toLowerCase() === 'local'
        return (
          <Panel
            key={environment.name}
            flush={rows.length > 0}
            title={<EnvironmentTag name={environment.name} look={environment} />}
            hint={isLocal || environment.host === 'local' ? 'this PC' : (environment.host ?? 'no host chosen')}
            actions={
              <Button size="compact-xs" variant="default" aria-label={`Add log source in ${environment.name}`} onClick={() => setEditing({ environment: environment.name, service: services[0] })}>
                Add…
              </Button>
            }
          >
            {rows.length > 0 ? (
              <DataTable columns={columns} rows={rows} rowKey={({ service, source }) => `${service}/${source.name}`} />
            ) : (
              <Text c="dimmed" fz="sm">
                {isLocal ? 'None yet: the output of a container, or a log file that a service writes on this PC.' : 'None yet. A container or a log file on that server can be followed live from here, over ssh.'}
              </Text>
            )}
          </Panel>
        )
      })}
      {project.environments.length === 1 && (
        <Stack gap={4}>
          <Text c="dimmed" fz="xs">
            For logs on a server, add an environment for it under Environments.
          </Text>
        </Stack>
      )}
      {open && <LogSourceDialog key={`${open.environment}/${open.service}/${open.source?.name}`} config={config} project={project} environment={open.environment} service={open.service} source={open.source} onClose={close} />}
      {watching && <AlertDialog config={config} project={project.id} start={{ service: watching.service, environment: watching.environment, source: watching.source.name }} onClose={() => setWatching(undefined)} />}
      {removing && (
        <RemoveDialog
          project={project.id}
          place={['services', removing.service, 'environments', removing.environment, 'logSources', removing.source.name]}
          what={`the log source ${removing.source.name} of ${removing.service}`}
          onClose={() => setRemoving(undefined)}
        >
          It is not shown on the Logs page any more. The log itself stays.
        </RemoveDialog>
      )}
    </Page>
  )
}
