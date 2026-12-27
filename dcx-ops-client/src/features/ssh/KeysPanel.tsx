import { Badge, Button, CopyButton, Group, Menu, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { AddKeyDialog } from './AddKeyDialog'
import { ExportKeyDialog } from './ExportKeyDialog'
import { useSshChanges, type SshKeyInfo } from './api'

export function KeysPanel({ keys, dir }: { keys: SshKeyInfo[]; dir: string }) {
  const { setDefaultKey, deleteKey, renameKey } = useSshChanges()
  const [adding, setAdding] = useState(false)
  const [open, setOpen] = useState<{ dialog: 'export' | 'rename' | 'delete'; key: SshKeyInfo }>()
  const [newName, setNewName] = useState('')
  const close = () => setOpen(undefined)

  const columns: Column<SshKeyInfo>[] = [
    {
      key: 'name',
      title: 'Key',
      width: 170,
      render: (key) => (
        <Group gap={6}>
          <Text fz="sm" fw={600}>
            {key.name}
          </Text>
          {key.isDefault && (
            <Badge tt="none" title="Used by every host that does not choose a key">
              default
            </Badge>
          )}
        </Group>
      ),
    },
    {
      key: 'public',
      title: 'Fingerprint and public key',
      render: (key) => (
        <>
          <Text fz="xs" ff="monospace">
            {key.fingerprint}
          </Text>
          <Group gap="xs" wrap="nowrap">
            <Text c="dimmed" fz="xs" ff="monospace" truncate maw={380} title={key.publicKey}>
              {key.publicKey}
            </Text>
            <CopyButton value={key.publicKey}>
              {({ copied, copy }) => (
                <Button size="compact-xs" variant="default" onClick={copy} style={{ flexShrink: 0 }}>
                  {copied ? 'Copied' : 'Copy public key'}
                </Button>
              )}
            </CopyButton>
          </Group>
        </>
      ),
    },
    {
      key: 'used',
      title: 'Used by',
      width: 180,
      render: (key) => (key.usedBy.length > 0 ? key.usedBy.join(', ') : <Text c="dimmed" fz="sm">no host</Text>),
    },
    {
      key: 'actions',
      width: 170,
      align: 'right',
      render: (key) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="default" onClick={() => setOpen({ dialog: 'export', key })}>
            Export…
          </Button>
          <Menu position="bottom-end">
            <Menu.Target>
              <Button size="compact-xs" variant="default" aria-label={`More for ${key.name}`}>
                More
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item disabled={key.isDefault} onClick={() => setDefaultKey.mutate(key.name)}>
                Make default
              </Menu.Item>
              <Menu.Item
                onClick={() => {
                  setNewName(key.name)
                  setOpen({ dialog: 'rename', key })
                }}
              >
                Rename…
              </Menu.Item>
              <Menu.Item color="red" onClick={() => setOpen({ dialog: 'delete', key })}>
                Delete…
              </Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </Group>
      ),
    },
  ]

  return (
    <Panel flush title="Keys" hint={dir} actions={<Button onClick={() => setAdding(true)}>Add key…</Button>}>
      <ErrorNote error={setDefaultKey.error} />
      <DataTable
        columns={columns}
        rows={keys}
        rowKey={(key) => key.name}
        empty="No key yet. The app logs in to servers and git with keys of its own; this PC's ~/.ssh is not changed. Create one, or add a pair you already use."
      />

      <AddKeyDialog opened={adding} onClose={() => setAdding(false)} />
      <ExportKeyDialog sshKey={open?.dialog === 'export' ? open.key : undefined} onClose={close} />
      <ConfirmDialog
        opened={open?.dialog === 'rename'}
        title={`Rename ${open?.key.name}`}
        confirmLabel="Rename"
        onConfirm={() => renameKey.mutateAsync({ name: open!.key.name, newName })}
        onClose={close}
      >
        <TextInput
          data-autofocus
          label="New name"
          description="Hosts that use the key follow. Servers know the key itself, not its name, so nothing changes there."
          value={newName}
          onChange={(event) => setNewName(event.currentTarget.value)}
          autoComplete="off"
          spellCheck={false}
        />
      </ConfirmDialog>
      <ConfirmDialog
        opened={open?.dialog === 'delete'}
        title={`Delete ${open?.key.name}`}
        confirmLabel="Delete key"
        danger
        onConfirm={() => deleteKey.mutateAsync(open!.key.name)}
        onClose={close}
      >
        {open && open.key.usedBy.length > 0
          ? `Used by ${open.key.usedBy.join(', ')}. It cannot be deleted until ${open.key.usedBy.length === 1 ? 'that host has' : 'those hosts have'} another key.`
          : 'Both files are deleted from the app\'s ssh folder for good. Export the key first if you may need it again.'}
      </ConfirmDialog>
    </Panel>
  )
}
