import { Alert, Button, Checkbox, Code, Group, SegmentedControl, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { api } from '../../../api/client'
import { useProjectForm } from '../../../api/projectForm'
import type { AppConfig, LogSourceConfig, ProjectConfig } from '../../../api/types'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { ErrorNote } from '../../../components/ErrorNote'
import { FolderField } from '../../../components/FolderField'
import { SaveBar } from '../../../components/SaveBar'
import { FormDialog } from '../../../components/FormDialog'
import { useProjectFolder } from '../../projects/api'
import { renameOpenLogs } from '../selection'
import { ContainerField } from './ContainerField'
import { dateFormats, fillDate, generalize, hasDate, toToken } from './dates'

interface LogSourceDialogProps {
  config: AppConfig
  project: ProjectConfig
  environment: string
  service: string
  /** Missing: a new one. */
  source?: LogSourceConfig
  onClose: () => void
}

// Twin of LogTest in Features/Logs/LogService.cs.
interface LogTest {
  ok: boolean
  message: string
  where: string
  files: string[]
  lines: string[]
}

/** What one service writes in one environment: the output of a container, or a file. */
export function LogSourceDialog({ config, project, source, onClose, ...start }: LogSourceDialogProps) {
  const [service, setService] = useState(start.service)
  const [environmentName, setEnvironment] = useState(start.environment)
  const environment = project.environments.find(({ name }) => name.toLowerCase() === environmentName.toLowerCase())
  const isLocal = environmentName.toLowerCase() === 'local' || environment?.host === 'local'
  const host = isLocal ? null : (environment?.host ?? undefined)
  const place = project.services.find(({ name }) => name === service)?.environments.find((item) => item.environment.toLowerCase() === environmentName.toLowerCase())
  const taken = place?.logSources.map(({ name }) => name) ?? []

  const list = ['services', service, 'environments', place?.environment ?? environmentName, 'logSources']
  const form = useProjectForm({
    project: project.id,
    place: source ? [...list, source.name] : list,
    isNew: !source,
    initial: {
      name: source?.name ?? '',
      type: source?.type ?? ('docker' as LogSourceConfig['type']),
      container: source?.container ?? '',
      path: source?.path ?? '',
      newestOnly: source?.newestOnly ?? false,
    },
    // What the other type needs is not kept.
    toFields: ({ container, path, newestOnly, ...values }) => ({
      ...values,
      container: values.type === 'docker' ? container : null,
      path: values.type === 'file' ? path : null,
      newestOnly: values.type === 'file' && newestOnly,
    }),
  })
  const { values, errorOf } = form
  const isFile = values.type === 'file'
  const test = useMutation({
    mutationFn: () =>
      api.post<LogTest>('/logs/test', {
        project: project.id,
        environment: environmentName,
        source: { name: values.name || 'test', type: values.type, container: isFile ? null : values.container.trim() || null, path: isFile ? values.path.trim() : null, newestOnly: values.newestOnly },
        container: place?.container,
        lines: 8,
      }),
  })
  const set = (part: Partial<typeof values>) => {
    form.set(part)
    test.reset()
  }
  const folder = useProjectFolder(project.id)
  const remoteRoot = config.hosts.find(({ name }) => name === host)?.projectsRoot
  const everyDay = generalize(values.path)
  const pathBox = useRef<HTMLDivElement>(null)

  /** At the cursor, or at the end. */
  function insert(text: string) {
    const input = pathBox.current?.querySelector('input')
    const at = input?.selectionStart ?? values.path.length
    set({ path: values.path.slice(0, at) + text + values.path.slice(input?.selectionEnd ?? at) })
  }

  const pathField = {
    label: 'Path',
    placeholder: 'logs/web-%DATE:yyyy-MM-dd%.log',
    value: values.path,
    error: errorOf('path'),
  }

  return (
    <FormDialog
      title={
        source ? (
          <>
            Edit {source.name} of {service} <EnvironmentTag name={environmentName} look={environment} />
          </>
        ) : (
          'Add a log source'
        )
      }
      dirty={form.dirty}
      onClose={onClose}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (!form.canSave) return
          void form.save().then(() => {
            if (source) renameOpenLogs({ project: project.id, service, environment: place!.environment, source: source.name }, { source: values.name.trim() })
            onClose()
          }, () => {})
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={source ? 1 : 3} spacing="sm">
            {!source && (
              <>
                <Select
                  label="Service"
                  description="Whose log it is"
                  allowDeselect={false}
                  data={project.services.map(({ name }) => name)}
                  value={service}
                  onChange={(name) => {
                    setService(name!)
                    test.reset()
                  }}
                />
                <Select
                  label="Environment"
                  description="Where it is written"
                  allowDeselect={false}
                  data={project.environments.map(({ name }) => name)}
                  value={environmentName}
                  onChange={(name) => {
                    setEnvironment(name!)
                    test.reset()
                  }}
                />
              </>
            )}
            <TextInput data-autofocus label="Name" withAsterisk description={taken.length > 0 && !source ? `Next to ${taken.join(', ')}` : 'On its button'} placeholder={isFile ? 'file' : 'docker'} value={values.name} error={errorOf('name')} onChange={(event) => set({ name: event.currentTarget.value })} autoComplete="off" />
          </SimpleGrid>
          <SegmentedControl
            size="xs"
            style={{ alignSelf: 'flex-start' }}
            aria-label="Type"
            value={values.type}
            onChange={(type) => set({ type: type as LogSourceConfig['type'] })}
            data={[
              { value: 'docker', label: 'Output of a container' },
              { value: 'file', label: 'A log file' },
            ]}
          />
          {host === undefined && (
            <Text fz="sm" c="orange">
              The environment {environmentName} has no host yet, so its logs cannot be read. Choose its host under Environments first.
            </Text>
          )}

          {isFile ? (
            <>
              <div ref={pathBox}>
                {isLocal ? (
                  <FolderField {...pathField} description={`A file, or a pattern with * and ?. Relative to the project’s folder${folder ? ` (${folder.base})` : ''}`} relativeTo={folder} files onChange={(path) => set({ path })} />
                ) : (
                  <TextInput
                    {...pathField}
                    description={remoteRoot ? `A file, or a pattern with * and ?. Relative to ${remoteRoot} on ${host}, or from / or ~/` : `A file, or a pattern with * and ?. From / or ~/ on ${host ?? 'the host'}: it has no projects root`}
                    onChange={(event) => set({ path: event.currentTarget.value })}
                    autoComplete="off"
                    spellCheck={false}
                  />
                )}
              </div>
              {everyDay && (
                <Group gap="xs">
                  <Text fz="xs" c="orange">
                    That is the file of one day.
                  </Text>
                  <Button size="compact-xs" onClick={() => set({ path: everyDay })}>
                    Follow every day’s: {everyDay.split('/').at(-1)}
                  </Button>
                </Group>
              )}
              <div>
                <Text fz="xs" c="dimmed">
                  A new file every day? Put the date in as a placeholder. Today they are:
                </Text>
                <Group gap={4} mt={4}>
                  {dateFormats.map((format) => (
                    <Button key={format} size="compact-xs" variant="default" title={`Puts ${toToken(format)} into the path`} onClick={() => insert(toToken(format))}>
                      {fillDate(toToken(format))}
                    </Button>
                  ))}
                </Group>
                {hasDate(values.path) && (
                  <Text fz="xs" mt={6} style={{ overflowWrap: 'anywhere' }}>
                    Today that is <Code>{fillDate(values.path)}</Code>
                    {!isLocal && ', by the clock of the host'}
                  </Text>
                )}
              </div>
              <Checkbox
                label="Follow the newest matching file"
                description="Only the one written last, and on with the next as soon as there is one. Off: all matching files at once"
                checked={values.newestOnly}
                onChange={(event) => set({ newestOnly: event.currentTarget.checked })}
              />
            </>
          ) : (
            <ContainerField
              label="Container"
              description={place?.container ? `Empty: the container of the service there, ${place.container}` : 'Its name in “docker ps”'}
              placeholder={place?.container ?? 'my-shop-web'}
              host={host}
              value={values.container}
              error={errorOf('container', 'name')}
              onChange={(container) => set({ container })}
            />
          )}

          <ErrorNote error={test.error} />
          {test.data && !test.isPending && <TestNote test={test.data} />}
          <SaveBar problem={form.problem(['name', 'container', 'path'])} canSave={form.canSave} saving={form.saving} label={source ? 'Save' : 'Add'} onCancel={onClose}>
            <Button variant="default" disabled={host === undefined || (isFile ? !values.path.trim() : !values.container.trim() && !place?.container)} loading={test.isPending} title="Looks once, saved or not" onClick={() => test.mutate()}>
              Test
            </Button>
          </SaveBar>
        </Stack>
      </form>
    </FormDialog>
  )
}

function TestNote({ test: { ok, message, where, files, lines } }: { test: LogTest }) {
  return (
    <Alert color={ok ? 'teal' : 'orange'} py="xs" role="status" title={message}>
      <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
        Looked at {where}
      </Text>
      {files.length > 1 && (
        <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
          Newest last: {files.map((file) => file.split(/[/\\]/).at(-1)).join(', ')}
        </Text>
      )}
      {lines.length > 0 && (
        <Code block mt={6} fz="xs" mah={180} style={{ overflow: 'auto' }}>
          {lines.join('\n')}
        </Code>
      )}
    </Alert>
  )
}
