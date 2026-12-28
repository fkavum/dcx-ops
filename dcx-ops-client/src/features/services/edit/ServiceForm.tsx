import { Anchor, Button, Checkbox, Group, SegmentedControl, Select, SimpleGrid, Stack, Table, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { toNotifyFields, useProjectForm } from '../../../api/projectForm'
import type { ProjectConfig, ServiceConfig, ServiceStartConfig, ServiceStopConfig, StartModeConfig } from '../../../api/types'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { NotifyToggle } from '../../../components/NotifyToggle'
import { Page } from '../../../components/Page'
import { Panel } from '../../../components/Panel'
import { SaveBar } from '../../../components/SaveBar'
import { useUnsavedChanges } from '../../../components/useUnsavedChanges'
import { ContainerField } from '../../logs/edit/ContainerField'
import { renameOpenLogs } from '../../logs/selection'
import { inSentence } from '../scripts'
import { CommandPreview } from './CommandPreview'
import { fromCommandForm, toCommandForm, toComposeForm, usualModes } from './forms'
import { ModeDialog } from './ModeDialog'
import { CommandFields, ComposeFields, More } from './RunFields'

interface ServiceFormProps {
  project: ProjectConfig
  /** Missing: a new one. */
  service?: ServiceConfig
}

type StopKind = ServiceStopConfig['kind']

/** "8080, 8081" as the API wants it. What is no number is sent as it is, for the backend to say so. */
const toPorts = (text: string) => text.split(/[\s,;]+/).filter(Boolean).map((word) => (/^\d+$/.test(word) ? Number(word) : word))
const toNumber = (text: string) => (/^\d+$/.test(text.trim()) ? Number(text) : text.trim() || null)

const toStartForm = (start: Partial<ServiceStartConfig> & { mode: string }) => ({
  mode: start.mode,
  kind: start.kind ?? ('command' as const),
  compose: toComposeForm(start.compose),
  command: toCommandForm(start.command),
  readyPort: String(start.readyPort ?? ''),
  readySeconds: String(start.readySeconds ?? 60),
})
type StartForm = ReturnType<typeof toStartForm>

function initialValues(project: ProjectConfig, service?: ServiceConfig) {
  const stored = service?.environments ?? []
  return {
    name: service?.name ?? '',
    description: service?.description ?? '',
    notify: service?.notify ?? null,
    // Every environment has a line; under the name the service uses for it.
    places: project.environments.map(({ name }) => {
      const place = stored.find(({ environment }) => environment.toLowerCase() === name.toLowerCase())
      return { environment: place?.environment ?? name, container: place?.container ?? '', ports: place?.ports.join(', ') ?? '', logs: place?.logSources.length ?? 0, isStored: !!place }
    }),
    start: (service?.start ?? []).map(toStartForm),
    /** Ways to start that the project does not have yet; saved together with the service. */
    newModes: [] as StartModeConfig[],
    stopKind: service?.stop?.kind ?? ('job' as StopKind),
    freePorts: service?.stop?.freePorts ?? false,
    ownStopCompose: !!service?.stop?.compose,
    stopCompose: toComposeForm(service?.stop?.compose),
    stopCommand: toCommandForm(service?.stop?.command),
  }
}
type Values = ReturnType<typeof initialValues>

const sentPlaces = ({ places }: Values) => places.filter(({ container, ports, isStored }) => isStored || container.trim() || ports.trim())

function toFields(values: Values) {
  const isCompose = values.stopKind === 'composeStop' || values.stopKind === 'composeDown'
  const startsByCompose = values.start.some(({ kind }) => kind === 'compose')
  return {
    name: values.name,
    description: values.description,
    notify: toNotifyFields(values.notify),
    environments: sentPlaces(values).map(({ environment, container, ports }) => ({ environment, container, ports: toPorts(ports) })),
    start: values.start.map(({ mode, kind, compose, command, readyPort, readySeconds }) => ({
      mode,
      kind,
      compose: kind === 'compose' ? compose : null,
      command: kind === 'command' ? fromCommandForm(command) : null,
      readyPort: toNumber(readyPort),
      readySeconds: toNumber(readySeconds),
    })),
    newModes: values.newModes.filter(({ id }) => values.start.some(({ mode }) => mode === id)),
    stop:
      values.stopKind === 'job' && !values.freePorts
        ? null
        : {
            kind: values.stopKind,
            compose: isCompose && (values.ownStopCompose || !startsByCompose) ? values.stopCompose : null,
            command: values.stopKind === 'command' ? fromCommandForm(values.stopCommand) : null,
            freePorts: values.freePorts,
          },
  }
}

const shownFields = ['name', 'description', 'environments', 'start', 'stop']

/** Everything about one service. The commands it leads to are shown while it is typed. */
export function ServiceForm({ project, service }: ServiceFormProps) {
  const navigate = useNavigate()
  const list = `/projects/${project.id}/services/edit`
  const [addingMode, setAddingMode] = useState(false)
  const form = useProjectForm({
    project: project.id,
    place: service ? ['services', service.name] : ['services'],
    isNew: !service,
    initial: initialValues(project, service),
    toFields,
    onSaved: () => {
      const name = values.name.trim()
      if (service) renameOpenLogs({ project: project.id, service: service.name }, { service: name })
      leave()
      void navigate(list, { state: { saved: name, isNew: !service } })
    },
  })
  const { values, set, errorOf } = form
  const { question, leave } = useUnsavedChanges(form.dirty)
  const key = service?.name ?? (values.name.trim() || 'service')
  const modes = [...project.modes, ...values.newModes]
  const isNewMode = (id: string) => values.newModes.some((mode) => mode.id === id)
  const { newModes: _, ...serviceFields } = form.form
  const draft = { services: { [key]: serviceFields }, ...(values.newModes.length > 0 ? { modes: Object.fromEntries(values.newModes.map((mode) => [mode.id, mode])) } : {}) }

  const setPlace = (environment: string, part: Partial<Values['places'][number]>) =>
    set({ places: values.places.map((place) => (place.environment === environment ? { ...place, ...part } : place)) })
  const setStart = (mode: string, part: Partial<StartForm>) => set({ start: values.start.map((start) => (start.mode === mode ? { ...start, ...part } : start)) })
  const startIn = ({ id, runsIn }: StartModeConfig) => [...values.start, toStartForm({ mode: id, kind: runsIn === 'docker' ? 'compose' : 'command' })]
  const addMode = (mode: StartModeConfig) => set({ newModes: [...values.newModes, mode], start: startIn(mode) })
  const placeError = (environment: string, field: string) => {
    const index = sentPlaces(values).findIndex((place) => place.environment === environment)
    return index < 0 ? undefined : errorOf(`environments[${index}].${field}`, 'places')
  }
  const hostOf = (name: string) => {
    const environment = project.environments.find((item) => item.name.toLowerCase() === name.toLowerCase())
    if (!environment) return undefined
    if (environment.name.toLowerCase() === 'local' || environment.host === 'local') return null
    return environment.host ?? undefined
  }
  const local = values.places.find(({ environment }) => environment.toLowerCase() === 'local')
  const startsByCompose = values.start.some(({ kind }) => kind === 'compose')
  const stopsByCompose = values.stopKind === 'composeStop' || values.stopKind === 'composeDown'

  return (
    <Page
      title={service ? `Edit ${service.name}` : 'Add a service'}
      actions={
        <Button component={Link} to={list} variant="default">
          Back to the list
        </Button>
      }
    >
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) form.save().catch(() => {})
        }}
      >
        <Stack gap="sm" maw={900}>
          <Panel title="Service" hint="One part of the project that can be started: a web server, a client, a database">
            <SimpleGrid cols={2} spacing="sm">
              <TextInput
                autoFocus={!service}
                label="Name"
                withAsterisk
                description={service ? 'Scripts that name it follow. A launcher script must call it by the new name too' : 'Letters, digits, dots and dashes'}
                placeholder="web"
                value={values.name}
                error={errorOf('name')}
                onChange={(event) => set({ name: event.currentTarget.value })}
                autoComplete="off"
                spellCheck={false}
              />
              <TextInput label="Description" description="Only for you" value={values.description} error={errorOf('description')} onChange={(event) => set({ description: event.currentTarget.value })} autoComplete="off" />
              <NotifyToggle label="Notify me when it goes down on this PC" description="Also when you stop it yourself" value={values.notify} onChange={(notify) => set({ notify })} />
            </SimpleGrid>
          </Panel>

          <Panel title="How it starts" hint="On this PC">
            <Stack gap="md">
              {modes.length === 0 && (
                <Text fz="sm">Pick how you run it. That becomes a Start button on the Services page; other services can use the same one.</Text>
              )}
              {modes.map((mode) => {
                const index = values.start.findIndex((start) => start.mode === mode.id)
                const start = values.start[index]
                const fieldError = (part: string) => (field: string) => errorOf(`start[${index}].${part}.${field}`, 'start')
                return (
                  <Stack key={mode.id} gap="sm">
                    <Checkbox
                      label={`Starts ${inSentence(mode.name)}`}
                      description={
                        mode.start
                          ? 'This way has a script that starts all services. Tick it only for a service the script does not start'
                          : [mode.description, isNewMode(mode.id) && `New: its Start button is added together with this service`].filter(Boolean).join('. ') || undefined
                      }
                      checked={!!start}
                      onChange={(event) => set({ start: event.currentTarget.checked ? startIn(mode) : values.start.filter((item) => item.mode !== mode.id) })}
                    />
                    {start && (
                      <Stack gap="sm" pl={26}>
                        <SegmentedControl
                          size="xs"
                          style={{ alignSelf: 'flex-start' }}
                          aria-label={`Started ${inSentence(mode.name)} with`}
                          value={start.kind}
                          onChange={(kind) => setStart(mode.id, { kind: kind as StartForm['kind'] })}
                          data={[
                            { value: 'compose', label: 'Docker compose' },
                            { value: 'command', label: 'A command' },
                          ]}
                        />
                        {start.kind === 'compose' ? (
                          <ComposeFields project={project.id} value={start.compose} onChange={(compose) => setStart(mode.id, { compose })} errorOf={fieldError('compose')} />
                        ) : (
                          <CommandFields project={project.id} value={start.command} onChange={(command) => setStart(mode.id, { command })} errorOf={fieldError('command')} />
                        )}
                        <More label="More: wait until it is ready" opened={!!start.readyPort}>
                          <SimpleGrid cols={2} spacing="sm">
                            <TextInput label="Ready when this port is open" description="Starting the whole project waits for it before the next service. Empty: no waiting" placeholder="8080" inputMode="numeric" value={start.readyPort} error={errorOf(`start[${index}].readyPort`, 'start')} onChange={(event) => setStart(mode.id, { readyPort: event.currentTarget.value })} autoComplete="off" />
                            <TextInput label="Seconds to wait" description="Then the start counts as failed" inputMode="numeric" value={start.readySeconds} error={errorOf(`start[${index}].readySeconds`, 'start')} onChange={(event) => setStart(mode.id, { readySeconds: event.currentTarget.value })} autoComplete="off" />
                          </SimpleGrid>
                        </More>
                        <CommandPreview project={project.id} title="This runs" request={{ mode: mode.id, service: key, ...draft }} />
                      </Stack>
                    )}
                  </Stack>
                )
              })}
              <Group gap="xs">
                {usualModes
                  .filter(({ id }) => modes.length < 2 && !modes.some((mode) => mode.id === id))
                  .map((mode) => (
                    <Button
                      key={mode.id}
                      size={modes.length === 0 ? 'xs' : 'compact-xs'}
                      variant="default"
                      title={mode.description}
                      onClick={() => addMode({ ...mode, start: null })}
                    >
                      {modes.length === 0 ? mode.name : `Also ${inSentence(mode.name)}`}
                    </Button>
                  ))}
                <Button size={modes.length === 0 ? 'xs' : 'compact-xs'} variant={modes.length === 0 ? 'subtle' : 'default'} onClick={() => setAddingMode(true)}>
                  Another way to start…
                </Button>
              </Group>
            </Stack>
          </Panel>

          <Panel title="Where it runs" hint="So that the app can show its state and its logs">
            <Table verticalSpacing={6}>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th w={130}>Environment</Table.Th>
                  <Table.Th>Container</Table.Th>
                  <Table.Th w={220}>Ports</Table.Th>
                  <Table.Th w={110}>Logs</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {values.places.map((place) => (
                  <Table.Tr key={place.environment} style={{ verticalAlign: 'top' }}>
                    <Table.Td>
                      <EnvironmentTag name={place.environment} projects={[project.id]} />
                    </Table.Td>
                    <Table.Td>
                      <ContainerField aria-label={`Container in ${place.environment}`} placeholder="none" host={hostOf(place.environment)} value={place.container} error={placeError(place.environment, 'container')} onChange={(container) => setPlace(place.environment, { container })} />
                    </Table.Td>
                    <Table.Td>
                      <TextInput aria-label={`Ports in ${place.environment}`} placeholder="8080, 8081" value={place.ports} error={placeError(place.environment, 'ports')} onChange={(event) => setPlace(place.environment, { ports: event.currentTarget.value })} autoComplete="off" />
                    </Table.Td>
                    <Table.Td>
                      <Text fz="xs" c="dimmed">
                        {place.logs === 0 ? 'none' : place.logs === 1 ? '1 source' : `${place.logs} sources`}
                      </Text>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
            <Text c="dimmed" fz="xs" mt="xs">
              On this PC, a service counts as running when its container runs or something listens on its ports; with neither of them, while the process that the app started runs. The container is its name in “docker ps”: container_name in the
              compose file, otherwise usually project-service-1. After the first start it can be picked here.
              {values.places.length === 1 && (
                <>
                  {' '}
                  For servers,{' '}
                  <Anchor component={Link} to={`/projects/${project.id}/environments`} inherit>
                    add an environment
                  </Anchor>
                  .
                </>
              )}
            </Text>
            {startsByCompose && !local?.container.trim() && !local?.ports.trim() && (
              <Text c="orange" fz="xs" mt={4}>
                Without a container or a port for local, the app cannot see that it runs, nor stop it later.
              </Text>
            )}
          </Panel>

          <Panel title="How it stops" hint="On this PC">
            <Stack gap="sm">
              <Select
                label="Stop it by"
                maw={420}
                allowDeselect={false}
                data={[
                  { value: 'job', label: 'ending its process, or stopping its container (usual)' },
                  { value: 'composeStop', label: 'docker compose stop' },
                  { value: 'composeDown', label: 'docker compose down: also removes the container' },
                  { value: 'command', label: 'a command of its own' },
                ]}
                value={values.stopKind}
                onChange={(kind) => set({ stopKind: kind as StopKind })}
              />
              {stopsByCompose && startsByCompose && !values.ownStopCompose && (
                <Text fz="xs" c="dimmed">
                  With the compose settings of its start.{' '}
                  <Anchor component="button" type="button" inherit onClick={() => set({ ownStopCompose: true })}>
                    Use other ones
                  </Anchor>
                </Text>
              )}
              {stopsByCompose && (values.ownStopCompose || !startsByCompose) && (
                <ComposeFields project={project.id} value={values.stopCompose} onChange={(stopCompose) => set({ stopCompose })} errorOf={(field) => errorOf(`stop.compose.${field}`, 'stopCompose')} />
              )}
              {values.stopKind === 'command' && (
                <CommandFields project={project.id} value={values.stopCommand} onChange={(stopCommand) => set({ stopCommand })} errorOf={(field) => errorOf(`stop.command.${field}`, 'stopKind')} />
              )}
              <Checkbox label="Then free its ports" description="Ends whatever still listens on them, also what was started outside the app" checked={values.freePorts} onChange={(event) => set({ freePorts: event.currentTarget.checked })} />
              <CommandPreview project={project.id} title="Stopping it" request={{ stop: true, service: key, ...draft }} />
            </Stack>
          </Panel>

          <Panel>
            <SaveBar problem={form.problem(shownFields)} canSave={form.canSave} saving={form.saving} label={service ? 'Save' : 'Add the service'} onCancel={() => navigate(list)} />
          </Panel>
        </Stack>
      </form>
      {question}
      {addingMode && <ModeDialog project={project} taken={modes.map(({ id }) => id)} onAdd={addMode} onClose={() => setAddingMode(false)} />}
    </Page>
  )
}
