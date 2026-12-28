import { Button, FileButton, Group, Modal, SegmentedControl, Stack, Text, Textarea, TextInput } from '@mantine/core'
import { useState } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { useSshChanges, type KeyFiles } from './api'

export function AddKeyDialog({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  return (
    <Modal opened={opened} onClose={onClose} title="Add a key" size="lg" centered>
      {/* Mounted per opening, so no key text is left. */}
      <AddKeyForm onClose={onClose} />
    </Modal>
  )
}

const noFiles: KeyFiles = { privateKey: '', privatePath: '', publicKey: '', publicPath: '' }

function AddKeyForm({ onClose }: { onClose: () => void }) {
  const { generateKey, importKey } = useSshChanges()
  const [mode, setMode] = useState<'have' | 'new'>('have')
  const [name, setName] = useState('')
  const [files, setFiles] = useState(noFiles)
  const change = (part: Partial<KeyFiles>) => setFiles((current) => ({ ...current, ...part }))
  const hasPrivate = !!(files.privateKey.trim() || files.privatePath.trim())

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        if (mode === 'new') generateKey.mutate(name, { onSuccess: onClose })
        else importKey.mutate({ name, ...files }, { onSuccess: onClose })
      }}
    >
      <Stack gap="sm">
        <SegmentedControl
          size="xs"
          value={mode}
          onChange={(value) => setMode(value as typeof mode)}
          data={[
            { value: 'have', label: 'Use a key I have' },
            { value: 'new', label: 'Create a new pair' },
          ]}
        />
        <TextInput
          data-autofocus
          label="Name"
          description="Also the name of its files: letters, digits, _ and -"
          placeholder="my-laptop"
          value={name}
          onChange={(event) => setName(event.currentTarget.value)}
          autoComplete="off"
          spellCheck={false}
        />
        {mode === 'have' && (
          <>
            <KeySource
              label="Private key"
              placeholder="-----BEGIN OPENSSH PRIVATE KEY-----"
              text={files.privateKey}
              path={files.privatePath}
              onText={(privateKey) => change({ privateKey })}
              onPath={(privatePath) => change({ privatePath })}
              onFileName={(file) => setName((current) => current || file.replace(/\.(pem|key|txt)$/i, '').replace(/[^A-Za-z0-9_-]+/g, '-'))}
            />
            <KeySource
              label="Public key (optional)"
              placeholder="ssh-ed25519 AAAA… name"
              text={files.publicKey}
              path={files.publicPath}
              onText={(publicKey) => change({ publicKey })}
              onPath={(publicPath) => change({ publicPath })}
            />
            <Text c="dimmed" fz="xs">
              Left out, the public key is worked out from the private one; given, the two are checked to belong together. The originals are
              only read. A key with a passphrase cannot be used, because nobody can type it when the app runs ssh.
            </Text>
          </>
        )}
        {mode === 'new' && (
          <Text c="dimmed" fz="xs">
            An ed25519 pair without a passphrase. Install its public key on the servers afterwards.
          </Text>
        )}
        <ErrorNote error={mode === 'new' ? generateKey.error : importKey.error} />
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={!name.trim() || (mode === 'have' && !hasPrivate)} loading={generateKey.isPending || importKey.isPending}>
            {mode === 'new' ? 'Create key' : 'Add key'}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}

interface KeySourceProps {
  label: string
  placeholder: string
  text: string
  path: string
  onText: (text: string) => void
  onPath: (path: string) => void
  onFileName?: (name: string) => void
}

/** One half of a pair: pasted, read from a chosen file, or a path the backend reads. */
function KeySource({ label, placeholder, text, path, onText, onPath, onFileName }: KeySourceProps) {
  async function read(file: File | null) {
    // A key is a few KB; anything big is the wrong file, and the backend says so.
    if (file) {
      onText(await file.slice(0, 100_000).text())
      onFileName?.(file.name)
    }
  }

  return (
    <Stack gap={4}>
      <Group justify="space-between" align="flex-end">
        <Text fz="xs" fw={500}>
          {label}
        </Text>
        <FileButton onChange={read}>
          {(props) => (
            <Button {...props} size="compact-xs" variant="default" aria-label={`Choose the file of: ${label}`}>
              Choose file…
            </Button>
          )}
        </FileButton>
      </Group>
      <Textarea
        aria-label={`${label}, text`}
        placeholder={placeholder}
        minRows={3}
        maxRows={6}
        autosize
        styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
        value={text}
        onChange={(event) => onText(event.currentTarget.value)}
        autoComplete="off"
        spellCheck={false}
      />
      <TextInput
        aria-label={`${label}, path`}
        placeholder="or a path on this PC, e.g. ~/keys/id_ed25519"
        disabled={!!text.trim()}
        value={path}
        onChange={(event) => onPath(event.currentTarget.value)}
        autoComplete="off"
        spellCheck={false}
      />
    </Stack>
  )
}
