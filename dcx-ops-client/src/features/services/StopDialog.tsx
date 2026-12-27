import { List, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { ProjectConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { useStop, type ServiceStatus } from './api'
import { ArgFields } from './ArgFields'
import { argsOf, stopScript } from './scripts'

interface StopDialogProps {
  project: ProjectConfig
  services: ServiceStatus[]
  /** null = closed, 'all' = the project, otherwise one service. */
  target: string | null
  onClose: () => void
}

export function StopDialog({ project, services, target, onClose }: StopDialogProps) {
  const [values, setValues] = useState<Record<string, string>>({})
  const stop = useStop(project.id)
  const one = target === 'all' ? undefined : services.find(({ name }) => name === target)
  const active = services.filter(({ state }) => state !== 'stopped')
  const own = active.filter(({ sharedWith }) => sharedWith.length === 0)
  const shared = active.filter(({ sharedWith }) => sharedWith.length > 0)

  // An option of the shared launcher's stop script.
  const keepsInfra = argsOf(stopScript(project)).some(({ format }) => format === '--stop-infra')

  function close() {
    setValues({})
    onClose()
  }

  return (
    <ConfirmDialog
      opened={target !== null}
      title={one ? `Stop ${project.name} ${one.name}?` : `Stop ${project.name}?`}
      confirmLabel="Stop"
      danger
      onConfirm={() => stop.mutateAsync(one ? { service: one.name } : { args: values })}
      onClose={close}
    >
      {one ? (
        <Stack gap="xs">
          <Text fz="sm">{one.origin === 'docker' ? `Stops the container ${one.container}.` : 'Stops the process started from the app.'}</Text>
          {one.sharedWith.length > 0 && (
            <Text fz="sm" c="red">
              It is shared with {one.sharedWith.join(', ')}: they lose it too.
            </Text>
          )}
        </Stack>
      ) : (
        <Stack gap="sm">
          <div>
            {own.length > 0 ? (stopScript(project) ? 'Running now:' : 'Takes down:') : 'None of its own services is running. The stop script still cleans up containers and ports.'}
            <List fz="sm">
              {own.map(({ name, detail, origin }) => (
                <List.Item key={name}>
                  {name} <Text span c="dimmed" fz="xs">{origin === 'source' ? 'from source' : detail}</Text>
                </List.Item>
              ))}
            </List>
          </div>
          {keepsInfra && (
            <Text fz="sm">The stop script leaves the infrastructure (database, cache) running, unless you choose otherwise below.</Text>
          )}
          {shared.length > 0 && (
            <Text fz="sm">
              Also used by other projects: {shared.map(({ name, sharedWith }) => `${name} (${sharedWith.join(', ')})`).join(', ')}.
            </Text>
          )}
          <ArgFields args={argsOf(stopScript(project))} values={values} onChange={setValues} />
        </Stack>
      )}
    </ConfirmDialog>
  )
}
