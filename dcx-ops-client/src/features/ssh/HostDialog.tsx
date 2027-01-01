import { Button, Group, Modal, Select, SimpleGrid, Stack, TextInput } from '@mantine/core'
import { useState, type ChangeEvent } from 'react'
import type { HostConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { NotifyToggle } from '../../components/NotifyToggle'
import { LabelField } from './LabelField'
import { useSshChanges, type HostForm, type SshKeyInfo } from './api'

interface HostDialogProps {
  opened: boolean
  /** Missing: a new one. */
  host?: HostConfig
  keys: SshKeyInfo[]
  /** For a form that wants to go on with it. */
  onSaved?: (name: string) => void
  onClose: () => void
}

export function HostDialog({ opened, host, keys, onSaved, onClose }: HostDialogProps) {
  return (
    <Modal opened={opened} onClose={onClose} title={host ? `Edit ${host.name}` : 'Add a host'} size="lg" centered>
      <Form host={host} keys={keys} onSaved={onSaved} onClose={onClose} />
    </Modal>
  )
}

function Form({ host, keys, onSaved, onClose }: Omit<HostDialogProps, 'opened'>) {
  const { saveHost } = useSshChanges()
  const [port, setPort] = useState(String(host?.port ?? 22))
  const [form, setForm] = useState<Omit<HostForm, 'port'>>({
    name: host?.name ?? '',
    kind: host?.kind ?? 'remote',
    sshAlias: host?.sshAlias ?? '',
    address: host?.address ?? '',
    user: host?.user ?? '',
    key: host?.key ?? '',
    projectsRoot: host?.projectsRoot ?? '',
    description: host?.description ?? '',
    label: host?.label ?? '',
    notify: host?.notify ?? null,
  })
  const change = (part: Partial<HostForm>) => setForm((current) => ({ ...current, ...part }))
  const text = (field: 'name' | 'sshAlias' | 'address' | 'user' | 'projectsRoot' | 'description') => ({
    value: form[field],
    onChange: (event: ChangeEvent<HTMLInputElement>) => change({ [field]: event.currentTarget.value }),
    autoComplete: 'off',
    spellCheck: false,
  })
  const defaultKey = keys.find((key) => key.isDefault)?.name
  // A key that is gone still shows, so that saving does not change it unnoticed.
  const names = [...new Set([...keys.map((key) => key.name), ...(form.key ? [form.key] : [])])]

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        event.stopPropagation() // it may have been opened from another form
        saveHost.mutate(
          { original: host?.name, form: { ...form, port: Number(port) || -1, notify: form.notify ?? { enabled: false } } },
          {
            onSuccess: () => {
              onSaved?.(form.name.trim())
              onClose()
            },
          },
        )
      }}
    >
      <Stack gap="sm">
        <SimpleGrid cols={2} spacing="sm">
          <TextInput data-autofocus label="Name" withAsterisk description="Scripts, logs and databases refer to it" {...text('name')} />
          <Select
            label="Kind"
            description="What it is used for"
            allowDeselect={false}
            data={[
              { value: 'remote', label: 'Server' },
              { value: 'git', label: 'Git server, e.g. GitHub' },
            ]}
            value={form.kind}
            onChange={(kind) =>
              change(kind === 'git' ? { kind, address: form.address || 'github.com', user: form.user || 'git' } : { kind: 'remote' })
            }
          />
          <TextInput label="Address" withAsterisk placeholder="server.example.com" {...text('address')} />
          <TextInput label="Port" inputMode="numeric" value={port} onChange={(event) => setPort(event.currentTarget.value)} autoComplete="off" />
          <TextInput label="User" withAsterisk {...text('user')} />
          <Select
            label="Key"
            allowDeselect={false}
            data={[
              { value: '', label: defaultKey ? `Default (${defaultKey})` : 'Default (none yet)' },
              ...names.map((name) => ({ value: name, label: name })),
            ]}
            value={form.key}
            onChange={(key) => change({ key: key ?? '' })}
          />
          <TextInput label="ssh alias" description="For dcx ssh and git remotes; empty: the name" placeholder={form.name} {...text('sshAlias')} />
          {form.kind === 'remote' && (
            <TextInput
              label="Projects root on that host"
              description="Its script and log paths start here"
              placeholder="~/projects"
              {...text('projectsRoot')}
            />
          )}
        </SimpleGrid>
        <LabelField value={form.label} onChange={(label) => change({ label })} />
        <TextInput label="Description" {...text('description')} />
        <NotifyToggle label="Notify me when it goes down" value={form.notify} onChange={(notify) => change({ notify })} />
        <ErrorNote error={saveHost.error} />
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={saveHost.isPending}>
            Save
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
