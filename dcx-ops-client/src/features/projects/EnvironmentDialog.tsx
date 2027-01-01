import { Button, Checkbox, Group, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { useProjectForm } from '../../api/projectForm'
import type { AppConfig, EnvironmentConfig, EnvironmentKind, ProjectConfig } from '../../api/types'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { SaveBar } from '../../components/SaveBar'
import { FormDialog } from '../../components/FormDialog'
import { renameOpenLogs } from '../logs/selection'
import { useSshStatus } from '../ssh/api'
import { HostDialog } from '../ssh/HostDialog'
import { nameWithLabelOf } from '../ssh/names'

const kinds: { value: EnvironmentKind; label: string }[] = [
  { value: 'development', label: 'Development' },
  { value: 'staging', label: 'Staging' },
  { value: 'production', label: 'Production' },
  { value: 'other', label: 'Other' },
]
const colors = ['gray', 'red', 'pink', 'grape', 'violet', 'indigo', 'blue', 'cyan', 'teal', 'green', 'lime', 'yellow', 'orange']

/** Only a first choice, as long as none was made: nothing in the app goes by the name. */
const kindFor = (name: string): EnvironmentKind => (/^(prod|live)/i.test(name) ? 'production' : /^(stag|test|qa|uat|pre)/i.test(name) ? 'staging' : 'development')

interface EnvironmentDialogProps {
  config: AppConfig
  project: ProjectConfig
  /** Missing: a new one. */
  environment?: EnvironmentConfig
  onClose: () => void
}

export function EnvironmentDialog({ config, project, environment, onClose }: EnvironmentDialogProps) {
  const isLocal = environment?.name.toLowerCase() === 'local'
  const [kindChosen, setKindChosen] = useState(!!environment)
  const [addingHost, setAddingHost] = useState<string[]>()
  const keys = useSshStatus().data?.keys ?? []
  const form = useProjectForm({
    project: project.id,
    place: environment ? ['environments', environment.name] : ['environments'],
    isNew: !environment,
    initial: {
      name: environment?.name ?? '',
      kind: environment?.kind ?? ('development' as EnvironmentKind),
      color: environment?.color ?? '',
      host: environment?.host ?? '',
      description: environment?.description ?? '',
      deployed: environment?.deployed ?? true,
    },
  })
  const { values, set, errorOf } = form
  // One that is gone still shows, so that saving does not change it unnoticed.
  const hosts = [...new Set([...config.hosts.filter(({ kind }) => kind === 'remote').map(({ name }) => name), ...(values.host && values.host !== 'local' ? [values.host] : [])])]

  return (
    <FormDialog title={environment ? `Edit ${environment.name}` : `Add an environment to ${project.name}`} dirty={form.dirty} covered={!!addingHost} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          event.stopPropagation()
          if (!form.canSave) return
          void form.save().then(() => {
            if (environment) renameOpenLogs({ project: project.id, environment: environment.name }, { environment: values.name.trim() })
            onClose()
          }, () => {})
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput
              data-autofocus
              label="Name"
              withAsterisk
              description={isLocal ? 'This PC; it keeps its name' : environment ? 'What refers to it follows a new name' : 'Short, as you call it: dev, prod'}
              disabled={isLocal}
              value={values.name}
              error={errorOf('name')}
              onChange={(event) => {
                const name = event.currentTarget.value
                set(kindChosen ? { name } : { name, kind: kindFor(name) })
              }}
              autoComplete="off"
              spellCheck={false}
            />
            {isLocal ? (
              <TextInput label="Kind" description="Always local" value="Local" disabled readOnly />
            ) : (
              <Select
                label="Kind"
                description="Decides the colour; production also gets warnings"
                allowDeselect={false}
                data={kinds}
                value={values.kind}
                error={errorOf('kind')}
                onChange={(kind) => {
                  setKindChosen(true)
                  set({ kind: kind as EnvironmentKind })
                }}
              />
            )}
            {!isLocal && (
              <Select
                label="Host"
                description="The server it runs on: its logs and scripts are reached there"
                allowDeselect={false}
                data={[{ value: '', label: 'Not known yet' }, ...hosts.map((name) => ({ value: name, label: nameWithLabelOf(config.hosts, name) })), { value: 'local', label: 'This PC' }]}
                value={values.host}
                error={errorOf('host')}
                onChange={(host) => set({ host: host ?? '' })}
              />
            )}
            <Select
              label="Colour"
              description="Empty: by the kind"
              clearable
              placeholder="by the kind"
              data={colors}
              value={values.color || null}
              error={errorOf('color')}
              onChange={(color) => set({ color: color ?? '' })}
            />
          </SimpleGrid>
          <Group gap="xs">
            <Text fz="xs" c="dimmed">
              Shown as
            </Text>
            <EnvironmentTag name={values.name || 'name'} look={{ kind: values.kind, color: values.color || null }} />
            {!isLocal && (
              <Button ml="auto" size="compact-xs" variant="default" onClick={() => setAddingHost(config.hosts.map(({ name }) => name))}>
                Add a host…
              </Button>
            )}
          </Group>
          <TextInput label="Description" value={values.description} error={errorOf('description')} onChange={(event) => set({ description: event.currentTarget.value })} autoComplete="off" />
          <Checkbox
            label="Deployed"
            description="Off while nothing runs there yet: its endpoints are listed, but not checked"
            checked={values.deployed}
            onChange={(event) => set({ deployed: event.currentTarget.checked })}
          />
          <SaveBar problem={form.problem(['name', 'kind', 'host', 'color', 'description'])} canSave={form.canSave} saving={form.saving} label={environment ? 'Save' : 'Add'} onCancel={onClose} />
        </Stack>
      </form>
      <HostDialog
        opened={!!addingHost}
        keys={keys}
        onClose={() => setAddingHost(undefined)}
        onSaved={(name) => set({ host: name })}
      />
    </FormDialog>
  )
}
