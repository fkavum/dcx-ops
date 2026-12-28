import { Checkbox, Select, Stack, Textarea } from '@mantine/core'
import { useProjectForm } from '../../../api/projectForm'
import type { ProjectConfig, ProjectStopConfig } from '../../../api/types'
import { SaveBar } from '../../../components/SaveBar'
import { FormDialog } from '../../../components/FormDialog'
import { CommandPreview } from './CommandPreview'
import { fromCommandForm, localScripts, toCommandForm } from './forms'
import { CommandFields } from './RunFields'

/** How "Stop…" of the Services page ends the whole project. */
export function ProjectStopDialog({ project, onClose }: { project: ProjectConfig; onClose: () => void }) {
  const scripts = localScripts(project)
  const form = useProjectForm({
    project: project.id,
    place: ['stop'],
    initial: {
      kind: project.stop?.kind ?? ('services' as ProjectStopConfig['kind']),
      script: project.stop?.script ?? '',
      command: toCommandForm(project.stop?.command),
      freePorts: project.stop?.freePorts ?? false,
      note: project.stop?.note ?? '',
    },
    toFields: ({ command, script, ...values }) => ({
      ...values,
      script: values.kind === 'script' ? script : null,
      command: values.kind === 'command' ? fromCommandForm(command) : null,
    }),
  })
  const { values, set, errorOf } = form

  return (
    <FormDialog title={`How ${project.name} is stopped`} dirty={form.dirty} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) void form.save().then(onClose, () => {})
        }}
      >
        <Stack gap="sm">
          <Select
            label="Stopped by"
            description="After the app’s own jobs have ended"
            allowDeselect={false}
            data={[
              { value: 'services', label: 'each service on its own (usual)' },
              { value: 'script', label: 'a script of the project' },
              { value: 'command', label: 'a command' },
            ]}
            value={values.kind}
            onChange={(kind) => set({ kind: kind as ProjectStopConfig['kind'] })}
          />
          {values.kind === 'script' && (
            <Select
              label="Script"
              withAsterisk
              description={scripts.length === 0 ? 'Add the script on the Scripts page first' : 'Its arguments are asked for when you stop'}
              data={scripts.map(({ id, name }) => ({ value: id, label: name }))}
              value={values.script || null}
              error={errorOf('script')}
              onChange={(script) => set({ script: script ?? '' })}
            />
          )}
          {values.kind === 'command' && <CommandFields project={project.id} value={values.command} onChange={(command) => set({ command })} errorOf={(field) => errorOf(`command.${field}`)} />}
          <Checkbox label="Then free the ports of the services" description="Ends whatever still listens on them, except Docker" checked={values.freePorts} onChange={(event) => set({ freePorts: event.currentTarget.checked })} />
          <Textarea label="Note" description="Shown when asked to stop, for example what keeps running" autosize minRows={1} value={values.note} error={errorOf('note')} onChange={(event) => set({ note: event.currentTarget.value })} />
          <CommandPreview project={project.id} title="Stopping it all" request={{ stop: true, project: { stop: form.form } }} />
          <SaveBar problem={form.problem(['kind', 'script', 'command', 'note'])} canSave={form.canSave} saving={form.saving} onCancel={onClose} />
        </Stack>
      </form>
    </FormDialog>
  )
}
