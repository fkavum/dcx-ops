import { Alert, Button, Code, CopyButton, Group, Modal, Stack, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { CommandLine } from './CommandLine'
import { useSshChanges, type HostScan, type ScannedKey, type SshHostStatus } from './api'

interface TrustQuestionProps {
  host: SshHostStatus
  scan: HostScan
  /** After it is stored. */
  onTrusted: () => void
  onCancel: () => void
}

/** Is this the right server? The answer the app can give itself comes first. */
export function TrustQuestion({ host, scan, onTrusted, onCancel }: TrustQuestionProps) {
  const { trust } = useSshChanges()
  const [showAll, setShowAll] = useState(false)
  const verdict = verdictOf(scan, host)
  const address = addressOf(host)
  const [main, ...others] = [...scan.keys].sort((a, b) => rank(a) - rank(b))

  return (
    <Stack gap="sm">
      <Alert color={verdict.color} title={verdict.title}>
        <Text fz="sm">{verdict.text}</Text>
      </Alert>

      <Text fz="sm">
        Every server has a key that proves which machine it is, like an identity card. The app remembers it once, and refuses to log in when another machine ever
        answers at {address}.
      </Text>
      {!scan.trusted && (
        <Text fz="sm">
          <b>Trust</b>: the app remembers this server. Nothing changes on the server. <b>Cancel</b>: nothing changes at all.
        </Text>
      )}

      {verdict.check && !host.git && (
        <CommandLine
          label="To be sure, run this on the server itself, for example in the console of your hosting panel. It must print the fingerprint below:"
          value={`ssh-keygen -lf /etc/ssh/ssh_host_${fileType(main.type)}_key.pub`}
        />
      )}
      {verdict.check && host.target?.endsWith('@github.com') && (
        <Text fz="sm">
          To be sure, compare it with{' '}
          <a href="https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/githubs-ssh-key-fingerprints" target="_blank" rel="noreferrer">
            the fingerprints GitHub publishes
          </a>
          .
        </Text>
      )}

      <div>
        <Text fz="xs" c="dimmed">
          Fingerprint, a short form of the server’s key
        </Text>
        <Fingerprint scanned={main} />
        {showAll && others.map((key) => <Fingerprint key={key.fingerprint} scanned={key} />)}
        {others.length > 0 && (
          <Button size="compact-xs" variant="subtle" aria-expanded={showAll} onClick={() => setShowAll(!showAll)}>
            {showAll ? 'Show only one' : `Show all key types (${scan.keys.length})`}
          </Button>
        )}
      </div>

      <ErrorNote error={trust.error} />
      <Group justify="flex-end" gap="xs">
        {scan.trusted ? (
          <Button data-autofocus onClick={onCancel}>
            Close
          </Button>
        ) : (
          <>
            <Button variant="default" data-autofocus={verdict.isDanger || undefined} onClick={onCancel}>
              Cancel
            </Button>
            <Button
              color={verdict.isDanger ? 'red' : undefined}
              variant={verdict.isDanger ? 'outline' : 'filled'}
              data-autofocus={!verdict.isDanger || undefined}
              loading={trust.isPending}
              onClick={() => trust.mutate(scan, { onSuccess: onTrusted })}
            >
              {verdict.isDanger ? 'Trust it anyway' : 'Trust'}
            </Button>
          </>
        )}
      </Group>
    </Stack>
  )
}

export function TrustDialog({ host, scan, onTrusted, onClose }: { host: SshHostStatus; scan: HostScan | undefined; onTrusted: () => void; onClose: () => void }) {
  return (
    <Modal opened={!!scan} onClose={onClose} title={`Is this your server “${host.name}”?`} size="lg" centered>
      {scan && <TrustQuestion host={host} scan={scan} onTrusted={onTrusted} onCancel={onClose} />}
    </Modal>
  )
}

function Fingerprint({ scanned: { type, fingerprint, knownByPc } }: { scanned: ScannedKey }) {
  return (
    <Group gap="xs" py={2}>
      <Text fz="xs" w={70}>
        {fileType(type).toUpperCase()}
      </Text>
      <Code style={{ userSelect: 'all', overflowWrap: 'anywhere' }}>{fingerprint}</Code>
      <CopyButton value={fingerprint}>
        {({ copied, copy }) => (
          <Button size="compact-xs" variant="default" onClick={copy}>
            {copied ? 'Copied' : 'Copy'}
          </Button>
        )}
      </CopyButton>
      {knownByPc !== 'unknown' && (
        <Text fz="xs" c={knownByPc === 'same' ? 'teal' : 'red'}>
          {knownByPc === 'same' ? 'known to this PC' : 'this PC knows another one'}
        </Text>
      )}
    </Group>
  )
}

interface Verdict {
  color: string
  title: string
  text: ReactNode
  /** Trusting is not the obvious thing to do. */
  isDanger?: boolean
  /** Only the user can tell: say how. */
  check?: boolean
}

function verdictOf({ changed, trusted, verdict, knownAs }: HostScan, host: SshHostStatus): Verdict {
  const name = knownAs ? <b>{knownAs}</b> : 'this server under another name'
  if (changed) {
    return {
      color: 'red',
      title: 'Careful: this server used to show another key',
      text: (
        <>
          The app trusted a different key for {addressOf(host)}. That is normal after the server was reinstalled or replaced. If nobody did that, another machine may be answering: do
          not trust it before you know why.
          {verdict === 'same' && ' This PC’s own ssh already knows the new key, which fits a server that was reinstalled.'}
        </>
      ),
      isDanger: true,
      check: verdict !== 'same',
    }
  }
  if (trusted) return { color: 'teal', title: 'Nothing has changed', text: 'The server still shows the key you trusted.' }
  if (verdict === 'same') {
    return {
      color: 'teal',
      title: 'Yes: this PC already knows this server',
      text: <>It is the same server that your own ssh already trusts: ~/.ssh/known_hosts on this PC has the same key for {name}. You can trust it here too.</>,
    }
  }
  if (verdict === 'different') {
    return {
      color: 'red',
      title: 'Careful: this does not match the server this PC knows',
      text: (
        <>
          Your own ssh (~/.ssh/known_hosts on this PC) has a different key for {name}. Either the server was reinstalled, or another machine is answering at this address. Trust
          it only if you know why the key changed.
        </>
      ),
      isDanger: true,
      check: true,
    }
  }
  return {
    color: 'blue',
    title: 'This PC has not seen this server before',
    text: 'That is normal for a first connection, and says nothing bad about the server. If it is your own server and you are on a network you trust, accepting it is the usual first step.',
    check: true,
  }
}

/** Without the user: the key belongs to the machine. */
const addressOf = ({ target }: SshHostStatus) => target?.split('@').at(-1)

const types = ['ed25519', 'ecdsa', 'rsa']
/** "ecdsa-sha2-nistp256" is in ssh_host_ecdsa_key.pub. */
const fileType = (type: string) => types.find((name) => type.includes(name)) ?? type
const rank = ({ type }: ScannedKey) => types.indexOf(fileType(type)) + (types.includes(fileType(type)) ? 0 : 9)
