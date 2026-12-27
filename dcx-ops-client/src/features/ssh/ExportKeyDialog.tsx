import { Alert, Button, Checkbox, Code, Group, Modal, Stack, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { ApiError } from '../../api/client'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { exportKey, type SshKeyInfo } from './api'

export function ExportKeyDialog({ sshKey, onClose }: { sshKey: SshKeyInfo | undefined; onClose: () => void }) {
  return (
    <Modal opened={!!sshKey} onClose={onClose} title={`Export ${sshKey?.name}`} size="lg" centered>
      {sshKey && <ExportForm sshKey={sshKey} onClose={onClose} />}
    </Modal>
  )
}

function ExportForm({ sshKey, onClose }: { sshKey: SshKeyInfo; onClose: () => void }) {
  const [folder, setFolder] = useState('')
  const [includePrivate, setIncludePrivate] = useState(true)
  const [confirmed, setConfirmed] = useState(false)
  const run = useMutation({ mutationFn: (overwrite: boolean) => exportKey(sshKey.name, { folder, includePrivate, overwrite }) })
  const alreadyThere = run.error instanceof ApiError && run.error.status === 409

  if (run.data) {
    return (
      <Stack gap="sm">
        <Text fz="sm">Written:</Text>
        <Code block>{run.data.files.join('\n')}</Code>
        <Group justify="flex-end">
          <Button onClick={onClose}>Close</Button>
        </Group>
      </Stack>
    )
  }

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        run.mutate(false)
      }}
    >
      <Stack gap="sm">
        <FolderField
          label="Copy to folder"
          description="An existing folder on this PC"
          placeholder="~/Desktop"
          value={folder}
          onChange={(path) => {
            setFolder(path)
            run.reset()
          }}
        />
        <Checkbox
          label={`Private key too (${sshKey.name}, ${sshKey.name}.pub)`}
          checked={includePrivate}
          onChange={(event) => {
            setIncludePrivate(event.currentTarget.checked)
            run.reset()
          }}
        />
        {includePrivate && (
          <Checkbox
            label="Yes, write the private key there. It has no passphrase: whoever can read the file can log in with it."
            checked={confirmed}
            onChange={(event) => setConfirmed(event.currentTarget.checked)}
          />
        )}
        {alreadyThere ? (
          <Alert color="orange" py="xs" role="alert">
            {run.error!.message}. Replace {includePrivate ? 'them' : 'it'}?
          </Alert>
        ) : (
          <ErrorNote error={run.error} />
        )}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          {alreadyThere ? (
            <Button color="red" disabled={includePrivate && !confirmed} loading={run.isPending} onClick={() => run.mutate(true)}>
              Overwrite
            </Button>
          ) : (
            <Button type="submit" disabled={!folder.trim() || (includePrivate && !confirmed)} loading={run.isPending}>
              Export
            </Button>
          )}
        </Group>
      </Stack>
    </form>
  )
}
