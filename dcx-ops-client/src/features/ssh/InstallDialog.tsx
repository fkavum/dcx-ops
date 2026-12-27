import { Anchor, Button, Group, Modal, Stack, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { ErrorNote } from '../../components/ErrorNote'
import { useCheckHost } from '../status/api'
import { CommandLine } from './CommandLine'
import { ResultNote } from './ResultNote'
import { installKey, type SshHostStatus } from './api'

interface InstallDialogProps {
  host: SshHostStatus | undefined
  publicKey: string
  onClose: () => void
}

/** Gets the public key onto a server, or shows where it goes on a git server. */
export function InstallDialog({ host, publicKey, onClose }: InstallDialogProps) {
  return (
    <Modal opened={!!host} onClose={onClose} title={`Install the public key: ${host?.name}`} size="lg" centered>
      {host && (
        <Stack gap="md">
          {host.git ? <GitSteps host={host} publicKey={publicKey} /> : <ServerSteps host={host} />}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>
              Close
            </Button>
          </Group>
        </Stack>
      )}
    </Modal>
  )
}

export function GitSteps({ host, publicKey }: { host: SshHostStatus; publicKey: string }) {
  const github = host.target?.endsWith('@github.com')
  return (
    <>
      <CommandLine label="Add this as an authentication key to your account:" value={publicKey} />
      {github ? (
        <Anchor fz="sm" href="https://github.com/settings/ssh/new" target="_blank" rel="noreferrer">
          github.com, Settings, SSH and GPG keys, New SSH key
        </Anchor>
      ) : (
        <Text fz="sm">It belongs in the ssh key settings of your account on the git server.</Text>
      )}
      <Text fz="sm">Repositories use the alias as their server: git@{host.alias}:owner/repo.git</Text>
    </>
  )
}

function ServerSteps({ host }: { host: SshHostStatus }) {
  const checkHost = useCheckHost()
  const install = useMutation({ mutationFn: () => installKey(host.name), onSuccess: ({ ok }) => ok && checkHost(host.name) })
  return (
    <>
      <Text fz="sm">
        The server lets the app in when it has the app's public key. Nothing secret is sent. If this PC can already log in to {host.target} without a password, the app uses that login once to add the key to
        ~/.ssh/authorized_keys there.
      </Text>
      <Group>
        <Button loading={install.isPending} onClick={() => install.mutate()}>
          Install with this PC's login
        </Button>
      </Group>
      <ErrorNote error={install.error} />
      {install.data && <ResultNote result={install.data} />}
      <ManualSteps host={host} />
    </>
  )
}

/** For a server that this PC cannot log in to without a password. */
export function ManualSteps({ host }: { host: SshHostStatus }) {
  return (
    <>
      {host.installFromThisPc && (
        <CommandLine label="In a terminal on this PC; it asks for the server's password:" value={host.installFromThisPc} />
      )}
      {host.installOnServer && <CommandLine label={`Or on the server itself, logged in as the user of ${host.target}:`} value={host.installOnServer} />}
    </>
  )
}
