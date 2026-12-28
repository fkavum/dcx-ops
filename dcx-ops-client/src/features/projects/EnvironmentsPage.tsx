import { Anchor, Button, Code, Group, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useProjectChange } from '../../api/projects'
import type { EndpointConfig, EnvironmentConfig } from '../../api/types'
import type { ProjectSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { ErrorNote } from '../../components/ErrorNote'
import { MoveButtons } from '../../components/MoveButtons'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { NotifyBell } from '../status/NotifyBell'
import { EndpointDialog } from './EndpointDialog'
import { EnvironmentDialog } from './EnvironmentDialog'
import { RemoveDialog } from './RemoveDialog'

type Open =
  | { kind: 'environment'; environment?: EnvironmentConfig }
  | { kind: 'endpoint'; environment: string; endpoint?: EndpointConfig }
  | { kind: 'remove'; environment: string; endpoint?: string }

/** Where the project runs, and the addresses that tell whether it does. */
export default function EnvironmentsPage({ config, project }: ProjectSectionProps) {
  const [open, setOpen] = useState<Open>()
  const change = useProjectChange()
  const close = () => setOpen(undefined)
  const names = project.environments.map(({ name }) => name)
  const sort = (place: string[]) => (order: string[]) => change.mutate({ project: project.id, place, do: 'sort', order })

  return (
    <Page title="Environments" actions={<Button onClick={() => setOpen({ kind: 'environment' })}>Add environment…</Button>}>
      <Text c="dimmed" fz="sm" maw={760}>
        The places where {project.name} runs: this PC, and the servers it is deployed to. Services, log sources, scripts and databases belong to one of them.
      </Text>
      <ErrorNote error={change.error} />
      {project.environments.map((environment) => {
        const isLocal = environment.name.toLowerCase() === 'local'
        const place = ['environments', environment.name, 'endpoints']
        const keys = environment.endpoints.map(({ name }) => name)
        const columns: Column<EndpointConfig>[] = [
          { key: 'name', title: 'Endpoint', width: 180, render: ({ name }) => name },
          { key: 'target', title: 'Address', render: ({ kind, url, address }) => <Code>{kind === 'http' ? url : address}</Code> },
          { key: 'expected', title: 'Expects', width: 150, render: ({ kind, expectedStatus }) => (kind === 'tcp' ? 'an open port' : (expectedStatus ?? 'any 2xx')) },
          {
            key: 'actions',
            width: 240,
            align: 'right',
            render: (endpoint) => (
              <Group gap={4} justify="flex-end" wrap="nowrap">
                <NotifyBell id={`endpoint/${project.id}/${environment.name}/${endpoint.name}`} title={endpoint.name} projects={[project.id]} />
                {keys.length > 1 && <MoveButtons keys={keys} item={endpoint.name} disabled={change.isPending} onSort={sort(place)} />}
                <Button size="compact-xs" variant="subtle" aria-label={`Edit endpoint ${endpoint.name}`} onClick={() => setOpen({ kind: 'endpoint', environment: environment.name, endpoint })}>
                  Edit…
                </Button>
                <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove endpoint ${endpoint.name}`} onClick={() => setOpen({ kind: 'remove', environment: environment.name, endpoint: endpoint.name })}>
                  Remove…
                </Button>
              </Group>
            ),
          },
        ]
        return (
          <Panel
            key={environment.name}
            title={<EnvironmentTag name={environment.name} look={environment} />}
            hint={[
              isLocal || environment.host === 'local' ? 'this PC' : environment.host ? `on ${environment.host}` : 'no host chosen: no logs or scripts there',
              !environment.deployed && 'not deployed yet: listed, not checked',
              environment.description,
            ]
              .filter(Boolean)
              .join(' · ')}
            actions={
              <>
                {names.length > 1 && <MoveButtons keys={names} item={environment.name} disabled={change.isPending} onSort={sort(['environments'])} />}
                <Button variant="default" aria-label={`Edit ${environment.name}`} onClick={() => setOpen({ kind: 'environment', environment })}>
                  Edit…
                </Button>
                {!isLocal && (
                  <Button variant="light" color="red" aria-label={`Remove ${environment.name}`} onClick={() => setOpen({ kind: 'remove', environment: environment.name })}>
                    Remove…
                  </Button>
                )}
              </>
            }
          >
            <Stack gap="xs">
              {isLocal && (
                <Text c="dimmed" fz="xs">
                  “local” is this PC. Every project has it, because services start and stop here, so it can be edited but not renamed or removed.
                </Text>
              )}
              {environment.endpoints.length > 0 && <DataTable columns={columns} rows={environment.endpoints} rowKey={({ name }) => name} />}
              <Group gap="xs">
                <Button size="compact-xs" variant="default" aria-label={`Add endpoint to ${environment.name}`} onClick={() => setOpen({ kind: 'endpoint', environment: environment.name })}>
                  Add endpoint…
                </Button>
                {environment.endpoints.length === 0 && (
                  <Text c="dimmed" fz="xs">
                    {isLocal ? 'Not needed for services on this PC: their state is on the Status page anyway.' : 'An address to check, like a health route. The Status page then shows whether it is online.'}
                  </Text>
                )}
              </Group>
            </Stack>
          </Panel>
        )
      })}
      {project.environments.length === 1 && (
        <Text c="dimmed" fz="sm" maw={760}>
          Only this PC so far. Add an environment for each server the project is deployed to, for example “dev” and “prod”: then its logs can be followed and its addresses
          checked from here. A server is first added as a host on{' '}
          <Anchor component={Link} to="/general/hosts" inherit>
            Hosts / SSH
          </Anchor>
          ; the form can do that too.
        </Text>
      )}

      {open?.kind === 'environment' && <EnvironmentDialog config={config} project={project} environment={open.environment} onClose={close} />}
      {open?.kind === 'endpoint' && <EndpointDialog project={project} environment={open.environment} endpoint={open.endpoint} onClose={close} />}
      {open?.kind === 'remove' && (
        <RemoveDialog
          project={project.id}
          place={['environments', open.environment, ...(open.endpoint === undefined ? [] : ['endpoints', open.endpoint])]}
          what={open.endpoint === undefined ? `the environment ${open.environment}` : `the endpoint ${open.endpoint}`}
          onClose={close}
        >
          {open.endpoint === undefined ? 'It is taken out of the project here. Nothing changes on the server.' : 'It is not checked any more.'}
        </RemoveDialog>
      )}
    </Page>
  )
}
