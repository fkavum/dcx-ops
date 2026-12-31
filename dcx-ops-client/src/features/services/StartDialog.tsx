import { Button, Group, Modal, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { ProjectConfig, StartModeConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { maskSecrets, withLists } from '../scripts/api'
import { useStart } from './api'
import { ArgFields } from './ArgFields'
import { CommandPreview } from './edit/CommandPreview'
import { argsOf, inSentence, runScript } from './scripts'

interface StartDialogProps {
  project: ProjectConfig
  /** Null: closed. */
  mode: StartModeConfig | null
  onClose: () => void
}

/** Starting the whole project: shows what will run, asks for its options, and only then starts. */
export function StartDialog({ project, mode, onClose }: StartDialogProps) {
  return (
    <Modal opened={mode !== null} onClose={onClose} title={mode ? `Start ${project.name} ${inSentence(mode.name)}?` : ''} size="lg" centered>
      {mode && <Body key={mode.id} project={project} mode={mode} onClose={onClose} />}
    </Modal>
  )
}

function Body({ project, mode, onClose }: { project: ProjectConfig; mode: StartModeConfig; onClose: () => void }) {
  const [values, setValues] = useState<Record<string, string>>({})
  const start = useStart(project.id)
  const args = argsOf(runScript(project, mode), mode.start?.omitArgs)
  const run = (ownTerminal: boolean) => start.mutate({ mode: mode.id, args: values, ownTerminal }, { onSuccess: onClose })

  return (
    <Stack gap="sm">
      <ArgFields args={withLists(args, project.lists)} values={values} onChange={setValues} />
      <CommandPreview project={project.id} title={mode.start ? 'This runs' : 'This runs, one after the other'} request={{ mode: mode.id, args: maskSecrets(args, values) }} />
      {mode.start?.ownTerminal && (
        <Text c="dimmed" fz="xs">
          "In my terminal" opens the windows the script opens when you run it yourself. Use it when you need the keyboard, e.g. for a hot
          reload. Those services are not jobs of this app.
        </Text>
      )}
      <ErrorNote error={start.error} />
      <Group justify="flex-end" gap="xs">
        <Button variant="default" onClick={onClose}>
          Cancel
        </Button>
        {mode.start?.ownTerminal && (
          <Button variant="default" loading={start.isPending} onClick={() => run(true)}>
            In my terminal
          </Button>
        )}
        <Button data-autofocus loading={start.isPending} onClick={() => run(false)}>
          Start
        </Button>
      </Group>
    </Stack>
  )
}
