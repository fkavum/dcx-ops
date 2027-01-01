import { Badge, Button, Group, Modal, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { HostConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { useSshChanges } from './api'
import { LabelField } from './LabelField'

/** This PC as an entry of the hosts: there is nothing to log in to, so only its label can be changed. */
export function LocalHost({ host }: { host: HostConfig }) {
  const [editing, setEditing] = useState(false)
  return (
    <Group gap="xs" px="sm" py="xs">
      <Text fz="sm" fw={600}>
        {host.name}
      </Text>
      <HostLabel label={host.label} />
      <Text fz="xs" c="dimmed">
        This PC: nothing to set up. Scripts can offer it as a machine.
      </Text>
      <Button ml="auto" size="compact-xs" variant="default" aria-label={`Label of ${host.name}`} onClick={() => setEditing(true)}>
        Label…
      </Button>
      <Modal opened={editing} onClose={() => setEditing(false)} title={`Label of ${host.name}`} centered>
        <Form host={host} onClose={() => setEditing(false)} />
      </Modal>
    </Group>
  )
}

export const HostLabel = ({ label }: { label: string | null }) =>
  label && (
    <Badge tt="none" color="gray" title="The label of this machine">
      {label}
    </Badge>
  )

function Form({ host, onClose }: { host: HostConfig; onClose: () => void }) {
  const { setHostLabel } = useSshChanges()
  const [label, setLabel] = useState(host.label ?? '')
  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        setHostLabel.mutate({ name: host.name, label }, { onSuccess: onClose })
      }}
    >
      <Stack gap="sm">
        <LabelField value={label} onChange={setLabel} />
        <ErrorNote error={setHostLabel.error} />
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={setHostLabel.isPending}>
            Save
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
