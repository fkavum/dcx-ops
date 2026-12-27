import { Button, Group, Modal, SegmentedControl, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { ProjectConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { useStart, type StartMode } from './api'
import { ArgFields } from './ArgFields'
import { argsOf, runScript } from './scripts'

interface StartDialogProps {
  project: ProjectConfig
  opened: boolean
  onClose: () => void
}

/** Start with options, in the app or in terminal windows. */
export function StartDialog({ project, opened, onClose }: StartDialogProps) {
  return (
    <Modal opened={opened} onClose={onClose} title={`Start ${project.name}`} centered>
      <Body project={project} onClose={onClose} />
    </Modal>
  )
}

function Body({ project, onClose }: Omit<StartDialogProps, 'opened'>) {
  const modes = (['docker', 'manual'] as const).filter((mode) => runScript(project, mode))
  const [mode, setMode] = useState<StartMode>(modes[0])
  const [values, setValues] = useState<Record<string, string>>({})
  const start = useStart(project.id)
  const args = argsOf(runScript(project, mode))

  const run = (ownTerminal: boolean) => {
    // The other mode's script has other args.
    const own = Object.fromEntries(Object.entries(values).filter(([name]) => args.some((arg) => arg.name === name)))
    start.mutate({ mode, args: own, ownTerminal }, { onSuccess: onClose })
  }

  return (
    <Stack gap="sm">
      <SegmentedControl
        size="xs"
        value={mode}
        onChange={(value) => setMode(value as StartMode)}
        data={modes.map((value) => ({ value, label: value === 'docker' ? 'In Docker' : 'From source' }))}
      />
      <ArgFields args={args} values={values} onChange={setValues} />
      <Text c="dimmed" fz="xs">
        "In my terminal" opens the windows the script opens when you run it yourself. Use it when you need the keyboard, e.g. for
        Flutter hot reload. Those services are not jobs of this app.
      </Text>
      <ErrorNote error={start.error} />
      <Group justify="flex-end" gap="xs">
        <Button variant="default" loading={start.isPending} onClick={() => run(true)}>
          In my terminal
        </Button>
        <Button loading={start.isPending} onClick={() => run(false)}>
          Start here
        </Button>
      </Group>
    </Stack>
  )
}
