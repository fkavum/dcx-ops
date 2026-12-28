import { Checkbox, MultiSelect, Radio, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { useProjectForm } from '../../../api/projectForm'
import type { LauncherConfig, ProjectConfig, StartModeConfig } from '../../../api/types'
import { LinesField } from '../../../components/LinesField'
import { SaveBar } from '../../../components/SaveBar'
import { FormDialog } from '../../../components/FormDialog'
import { toId } from '../../projects/api'
import { inSentence } from '../scripts'
import { CommandPreview } from './CommandPreview'
import { localScripts, type Texts } from './forms'
import { More } from './RunFields'

const toLauncherForm = (launcher?: LauncherConfig | null): Texts<LauncherConfig> => ({
  outputFolder: launcher?.outputFolder ?? '',
  files: launcher?.files ?? '{number}-{service}',
  runArgs: launcher?.runArgs ?? [],
  addArgs: launcher?.addArgs ?? [],
  endLine: launcher?.endLine ?? '',
  windowsEndLine: launcher?.windowsEndLine ?? '',
  dropLines: launcher?.dropLines ?? [],
  sharedService: launcher?.sharedService ?? '',
  markerFiles: launcher?.markerFiles ?? [],
})

interface ModeDialogProps {
  project: ProjectConfig
  /** Missing: a new one. */
  mode?: StartModeConfig
  /** Takes a new one instead of saving it: for a form that saves it together with something else. */
  onAdd?: (mode: StartModeConfig) => void
  /** Ids that such a form has already. */
  taken?: string[]
  onClose: () => void
}

/** A way to start the project: a button on its Services page. */
export function ModeDialog({ project, mode, onAdd, taken = [], onClose }: ModeDialogProps) {
  const [ownId, setOwnId] = useState(!!mode)
  const scripts = localScripts(project)
  const form = useProjectForm({
    project: project.id,
    place: mode ? ['modes', mode.id] : ['modes'],
    isNew: !mode,
    initial: {
      name: mode?.name ?? '',
      id: mode?.id ?? '',
      description: mode?.description ?? '',
      runsIn: mode?.runsIn ?? ('process' as StartModeConfig['runsIn']),
      by: mode?.start?.kind ?? ('services' as 'services' | 'script' | 'launcher'),
      script: mode?.start?.script ?? '',
      ownTerminal: mode?.start?.ownTerminal ?? false,
      omitArgs: mode?.start?.omitArgs ?? [],
      launcher: toLauncherForm(mode?.start?.launcher),
    },
    toFields: ({ by, script, ownTerminal, omitArgs, launcher, ...values }) => ({
      ...values,
      start: by === 'services' ? null : { kind: by, script, ownTerminal, omitArgs, launcher: by === 'launcher' ? launcher : null },
    }),
  })
  const { values, set, errorOf } = form
  const isTaken = taken.includes(values.id.trim())
  const setLauncher = (part: Partial<typeof values.launcher>) => set({ launcher: { ...values.launcher, ...part } })
  const launcherError = (field: string) => errorOf(`start.launcher.${field}`, 'launcher')
  const args = scripts.find(({ id }) => id === values.script)?.args ?? []
  const key = mode?.id ?? (values.id.trim() || 'mode')

  return (
    <FormDialog title={mode ? `Edit “${mode.name}”` : `Add a way to start ${project.name}`} dirty={form.dirty} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          event.stopPropagation()
          if (!form.canSave || isTaken) return
          if (onAdd) {
            const start = values.by === 'services' ? null : { kind: values.by, script: values.script, ownTerminal: values.ownTerminal, omitArgs: values.omitArgs, launcher: values.by === 'launcher' ? values.launcher : null }
            onAdd({ id: values.id.trim(), name: values.name.trim(), description: values.description.trim() || null, runsIn: values.runsIn, start })
            onClose()
          } else void form.save().then(onClose, () => {})
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput
              data-autofocus
              label="Name"
              withAsterisk
              description={`The button says: Start ${inSentence(values.name.trim() || '…')}`}
              placeholder="In Docker"
              value={values.name}
              error={errorOf('name')}
              onChange={(event) => set({ name: event.currentTarget.value, ...(ownId ? {} : { id: toId(event.currentTarget.value) }) })}
              autoComplete="off"
            />
            <TextInput
              label="Id"
              withAsterisk
              description="In the file; made from the name"
              value={values.id}
              error={isTaken ? 'is already used' : errorOf('id')}
              onChange={(event) => {
                setOwnId(true)
                set({ id: event.currentTarget.value })
              }}
              autoComplete="off"
              spellCheck={false}
            />
          </SimpleGrid>
          <TextInput label="Description" description="Shown when the mouse is over the button" value={values.description} error={errorOf('description')} onChange={(event) => set({ description: event.currentTarget.value })} autoComplete="off" />
          <Radio.Group size="xs" label="What it starts" value={values.runsIn} onChange={(runsIn) => set({ runsIn: runsIn as StartModeConfig['runsIn'] })}>
            <Stack gap={6} mt={6}>
              <Radio size="xs" value="docker" label="Containers" description="They go on running when DCX Ops is closed" />
              <Radio size="xs" value="process" label="Processes of the app" description="They end when DCX Ops is closed" />
            </Stack>
          </Radio.Group>

          <More label="Advanced: one script that starts everything" opened={values.by !== 'services'}>
            <Text fz="xs" c="dimmed">
              Only for a project that already has a script of its own for this. Otherwise leave it: each service says how it starts, and the button starts them one after the other.
            </Text>
            <Select
              label="Started by"
              allowDeselect={false}
              data={[
                { value: 'services', label: 'each service on its own (usual)' },
                { value: 'script', label: 'a script, as one job' },
                { value: 'launcher', label: 'a launcher: a script that writes one script per service' },
              ]}
              value={values.by}
              onChange={(by) => set({ by: by as typeof values.by })}
            />
            {values.by !== 'services' && (
              <>
                <Select
                  label="Script"
                  withAsterisk
                  description={scripts.length === 0 ? 'Add the script on the Scripts page first' : 'One of the project’s scripts that run on this PC'}
                  data={scripts.map(({ id, name }) => ({ value: id, label: name }))}
                  value={values.script || null}
                  error={errorOf('start.script', 'script')}
                  onChange={(script) => set({ script: script ?? '', omitArgs: [] })}
                />
                {args.length > 0 && (
                  <MultiSelect label="Arguments to leave out" description="Not asked for in the start form, and not passed" data={args.map(({ name }) => name)} value={values.omitArgs} error={errorOf('start.omitArgs', 'omitArgs')} onChange={(omitArgs) => set({ omitArgs })} />
                )}
                <Checkbox label="Can open terminal windows itself" description="Offers “In my terminal” too: then the script runs as from a shell, with a keyboard" checked={values.ownTerminal} onChange={(event) => set({ ownTerminal: event.currentTarget.checked })} />
              </>
            )}
            {values.by === 'launcher' && (
              <>
                <Text fz="xs" c="dimmed">
                  A launcher prepares everything and writes a script for each service instead of starting it. The app then runs each as a job, so that every service has its own output, start and stop.
                </Text>
                <SimpleGrid cols={2} spacing="sm">
                  <TextInput label="Writes them to" withAsterisk description="Folder, relative to the launcher" placeholder="generated" value={values.launcher.outputFolder} error={launcherError('outputFolder')} onChange={(event) => setLauncher({ outputFolder: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
                  <TextInput label="Their names" withAsterisk description="{service} is the name of a service, {number} the order" value={values.launcher.files} error={launcherError('files')} onChange={(event) => setLauncher({ files: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
                  <LinesField label="Extra arguments" description="That make it write only, one on each line" value={values.launcher.runArgs} error={launcherError('runArgs')} onChange={(runArgs) => setLauncher({ runArgs })} />
                  <LinesField label="The same, for adding one service" description="When others run already. Empty: as on the left" value={values.launcher.addArgs} error={launcherError('addArgs')} onChange={(addArgs) => setLauncher({ addArgs })} />
                  <TextInput label="Last line for the app" description="This line of a script and what follows is only for a window. Empty: use all" value={values.launcher.endLine} error={launcherError('endLine')} onChange={(event) => setLauncher({ endLine: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
                  <TextInput label="The same in a .cmd file" value={values.launcher.windowsEndLine} error={launcherError('windowsEndLine')} onChange={(event) => setLauncher({ windowsEndLine: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
                  <LinesField label="Lines to leave out" description="That begin like this, for example “trap ”" value={values.launcher.dropLines} error={launcherError('dropLines')} onChange={(dropLines) => setLauncher({ dropLines })} />
                  <TextInput label="Shared service" description="Always started too, and left running by Stop: others use it" value={values.launcher.sharedService} error={launcherError('sharedService')} onChange={(event) => setLauncher({ sharedService: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
                </SimpleGrid>
                <LinesField label="Only a launcher when next to it is" description="File names; without any of them it runs as a plain script. Empty: always a launcher" value={values.launcher.markerFiles} error={launcherError('markerFiles')} onChange={(markerFiles) => setLauncher({ markerFiles })} />
              </>
            )}
          </More>
          {(values.by === 'services' ? mode : values.script) && <CommandPreview project={project.id} title="Starting everything this way" request={{ mode: key, modes: { [key]: form.form } }} />}
          <SaveBar problem={form.problem(['name', 'id', 'description', 'runsIn', 'start'])} canSave={form.canSave && !isTaken} saving={form.saving} label={mode ? 'Save' : 'Add'} onCancel={onClose} />
        </Stack>
      </form>
    </FormDialog>
  )
}
