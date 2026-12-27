import { Alert, Badge, Button, Code, Group, List, Stack, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import type { HostConfig } from '../../api/types'
import type { GeneralSectionProps } from '../../app/sections'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { AliasPanel } from './AliasPanel'
import { DcxPanel } from './DcxPanel'
import { HostDialog } from './HostDialog'
import { InstallDialog } from './InstallDialog'
import { KeysPanel } from './KeysPanel'
import { ResultNote } from './ResultNote'
import { scanHost, testHost, useSshChanges, useSshStatus, type HostScan, type SshHostStatus, type SshStatus } from './api'

export default function HostsPage({ config }: GeneralSectionProps) {
  const status = useSshStatus()
  const error = status.data?.error ? new Error(status.data.error) : status.error

  return (
    <Page title="Hosts / SSH">
      <ErrorNote error={error} />
      {status.data && !error && <Setup status={status.data} hosts={config.hosts} />}
    </Page>
  )
}

function Setup({ status, hosts }: { status: SshStatus; hosts: HostConfig[] }) {
  const { writeConfig, removeHost } = useSshChanges()
  const [installing, setInstalling] = useState<string>()
  const [editing, setEditing] = useState<{ host?: HostConfig }>()
  const [removing, setRemoving] = useState<string>()
  const stale = status.keys.length > 0 && !status.configUpToDate
  const exampleHost = status.hosts.find((host) => !host.git)?.alias ?? 'my-server'

  const columns: Column<SshHostStatus>[] = [
    {
      key: 'host',
      title: 'Host',
      width: 260,
      render: (host) => (
        <>
          <Text fz="sm" fw={600}>
            {host.name}
          </Text>
          <Text c="dimmed" fz="xs">
            {host.description}
          </Text>
          <Text c="dimmed" fz="xs" ff="monospace">
            {host.target && `${host.alias} = ${host.target}`}
          </Text>
        </>
      ),
    },
    {
      key: 'state',
      title: 'Host key',
      width: 110,
      render: (host) =>
        host.problem ? null : (
          <Badge
            tt="none"
            color={host.trustedKeys.length > 0 ? 'teal' : 'orange'}
            title={host.trustedKeys.map((key) => `${key.type} ${key.fingerprint}`).join('\n')}
          >
            {host.trustedKeys.length > 0 ? 'trusted' : 'not trusted'}
          </Badge>
        ),
    },
    {
      key: 'key',
      title: 'Key',
      width: 130,
      render: (host) =>
        host.key === null ? (
          <Text fz="sm" c="dimmed">
            none yet
          </Text>
        ) : (
          <Text fz="sm" c={host.hasKey ? undefined : 'red'}>
            {host.key}
            {!host.hasKey && ' (does not exist)'}
          </Text>
        ),
    },
    {
      key: 'actions',
      title: 'Setup and test',
      render: (host) =>
        host.problem ? (
          <Text fz="sm" c="orange">
            {host.problem}
          </Text>
        ) : (
          <HostActions key={`${host.key} ${host.target}`} host={host} onInstall={() => setInstalling(host.name)} />
        ),
    },
    {
      key: 'edit',
      width: 130,
      align: 'right',
      render: (host) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="default" onClick={() => setEditing({ host: hosts.find(({ name }) => name === host.name) })}>
            Edit…
          </Button>
          <Button size="compact-xs" variant="default" onClick={() => setRemoving(host.name)}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <>
      <KeysPanel keys={status.keys} dir={status.dir} />

      {(stale || status.exposed.length > 0) && (
        <Alert color="orange" py="xs">
          <Group justify="space-between">
            <Text fz="sm">
              {stale && 'The hosts in the app config have changed; the ssh config is not up to date. '}
              {status.exposed.length > 0 && `Others on this PC can access: ${status.exposed.join(', ')}`}
            </Text>
            <Button loading={writeConfig.isPending} onClick={() => writeConfig.mutate()}>
              {stale ? 'Update ssh config' : 'Correct access rights'}
            </Button>
          </Group>
          <ErrorNote error={writeConfig.error} />
        </Alert>
      )}

      <Panel
        flush
        title="Hosts"
        hint="For each: trust the host key, install the public key, test."
        actions={<Button onClick={() => setEditing({})}>Add host…</Button>}
      >
        <DataTable columns={columns} rows={status.hosts} rowKey={(host) => host.name} empty="No servers yet." />
      </Panel>

      <AliasPanel exampleHost={exampleHost} />
      <DcxPanel dcx={status.dcx} exampleHost={exampleHost} />

      <InstallDialog
        host={status.hosts.find((host) => host.name === installing)}
        publicKey={status.keys.find((key) => key.name === status.hosts.find((host) => host.name === installing)?.key)?.publicKey ?? ''}
        onClose={() => setInstalling(undefined)}
      />
      <HostDialog opened={!!editing} host={editing?.host} keys={status.keys} onClose={() => setEditing(undefined)} />
      <ConfirmDialog
        opened={!!removing}
        title={`Remove ${removing}`}
        confirmLabel="Remove"
        danger
        onConfirm={() => removeHost.mutateAsync(removing!)}
        onClose={() => setRemoving(undefined)}
      >
        The host is taken out of the app config and the ssh config. Nothing changes on the host itself; the key stays installed there.
      </ConfirmDialog>
    </>
  )
}

function HostActions({ host, onInstall }: { host: SshHostStatus; onInstall: () => void }) {
  const { trust } = useSshChanges()
  const scan = useMutation({ mutationFn: () => scanHost(host.name) })
  const test = useMutation({ mutationFn: () => testHost(host.name) })
  const trusted = host.trustedKeys.length > 0

  return (
    <Stack gap="xs">
      <Group gap="xs">
        <Button variant={trusted ? 'default' : 'light'} loading={scan.isPending} onClick={() => scan.mutate()}>
          {trusted ? 'Check host key' : 'Trust host key'}
        </Button>
        <Button variant="default" disabled={!host.hasKey} onClick={onInstall}>
          Install key
        </Button>
        <Button variant="default" disabled={!host.hasKey} loading={test.isPending} onClick={() => test.mutate()}>
          Test
        </Button>
      </Group>
      <ErrorNote error={scan.error ?? test.error} />
      {test.data && !test.isPending && <ResultNote result={test.data} />}

      <ConfirmDialog
        opened={!!scan.data}
        title={`Host key of ${host.name}`}
        confirmLabel="Trust"
        danger={scan.data?.changed || scan.data?.keys.some((key) => key.knownByPc === 'different')}
        onConfirm={() => trust.mutateAsync(scan.data!)}
        onClose={() => scan.reset()}
      >
        {scan.data && <ScannedKeys scan={scan.data} target={host.target} />}
      </ConfirmDialog>
    </Stack>
  )
}

function ScannedKeys({ scan, target }: { scan: HostScan; target: string | null }) {
  return (
    <Stack gap="xs">
      {scan.changed && (
        <Alert color="red" py="xs">
          The host used to answer with another key. Trust the new one only if you know why it changed, e.g. a reinstalled server.
        </Alert>
      )}
      <Text fz="sm">{target} answers with these keys. Compare a fingerprint with one you have from the server itself:</Text>
      <List fz="sm" spacing={6}>
        {scan.keys.map((key) => (
          <List.Item key={key.fingerprint}>
            {key.type}
            <br />
            <Code>{key.fingerprint}</Code>
            {key.knownByPc === 'same' && (
              <Text fz="xs" c="teal">
                the same as in this PC's own known_hosts
              </Text>
            )}
            {key.knownByPc === 'different' && (
              <Text fz="xs" c="red">
                not the key in this PC's own known_hosts
              </Text>
            )}
          </List.Item>
        ))}
      </List>
      {target?.endsWith('@github.com') && (
        <a href="https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/githubs-ssh-key-fingerprints" target="_blank" rel="noreferrer">
          GitHub's published fingerprints
        </a>
      )}
    </Stack>
  )
}
