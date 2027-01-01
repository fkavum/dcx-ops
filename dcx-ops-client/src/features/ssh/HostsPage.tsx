import { Alert, Badge, Button, Group, Stack, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import type { HostConfig } from '../../api/types'
import type { GeneralSectionProps } from '../../app/sections'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { useAutoCheck, useCheckHost, useStatus } from '../status/api'
import { NotifyBell } from '../status/NotifyBell'
import { StatusReason } from '../status/StatusReason'
import { AliasPanel } from './AliasPanel'
import { DcxPanel } from './DcxPanel'
import { HostDialog } from './HostDialog'
import { InstallDialog } from './InstallDialog'
import { KeysPanel } from './KeysPanel'
import { HostLabel, LocalHost } from './LocalHost'
import { ResultNote } from './ResultNote'
import { SetupDialog } from './SetupDialog'
import { TrustDialog } from './TrustQuestion'
import { scanHost, testHost, useSshChanges, useSshStatus, type SshHostStatus, type SshStatus } from './api'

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
  const [settingUp, setSettingUp] = useState<string>()
  const [editing, setEditing] = useState<{ host?: HostConfig }>()
  useAutoCheck({ ids: status.hosts.map(({ name }) => `host/${name}`) })

  const entries = useStatus().data ?? []
  const hasChanged = (host: SshHostStatus) => entries.some(({ item, result }) => item.id === `host/${host.name}` && result?.problem === 'hostKeyChanged')

  // Messages on other pages link to ?setup=<host> and ?edit=<host>.
  const [params, setParams] = useSearchParams()
  const linked = hosts.find(({ name }) => name === params.get('edit'))
  const leaveLink = () => params.size > 0 && setParams({}, { replace: true })
  const hostToSetUp = status.hosts.find(({ name }) => name === (params.get('setup') ?? settingUp))
  const publicKeyOf = (host: SshHostStatus | undefined) => status.keys.find((key) => key.name === host?.key)?.publicKey ?? ''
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
          <Group gap={6}>
            <Text fz="sm" fw={600}>
              {host.name}
            </Text>
            <HostLabel label={host.label} />
          </Group>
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
      title: 'Server',
      width: 120,
      render: (host) =>
        host.problem ? null : hasChanged(host) ? (
          <Badge tt="none" color="red" title="It answers with another key than the one you trusted">
            has changed
          </Badge>
        ) : (
          <Badge
            tt="none"
            color={host.trustedKeys.length > 0 ? 'teal' : 'orange'}
            title={
              host.trustedKeys.length > 0
                ? `You confirmed that this is the right server.\n${host.trustedKeys.map((key) => `${key.type} ${key.fingerprint}`).join('\n')}`
                : 'The app does not log in before you have confirmed once that it is the right server.'
            }
          >
            {host.trustedKeys.length > 0 ? 'trusted' : 'not trusted yet'}
          </Badge>
        ),
    },
    {
      key: 'key',
      title: 'App’s key',
      width: 120,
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
          <HostActions key={`${host.key} ${host.target}`} host={host} onInstall={() => setInstalling(host.name)} onSetUp={() => setSettingUp(host.name)} />
        ),
    },
    {
      key: 'edit',
      width: 165,
      align: 'right',
      render: (host) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <NotifyBell id={`host/${host.name}`} title={host.name} />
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
        hint="“Set up…” does all of it in order: trust the server, install the app’s key there, test"
        actions={<Button onClick={() => setEditing({})}>Add host…</Button>}
      >
        <DataTable columns={columns} rows={status.hosts} rowKey={(host) => host.name} empty="No servers yet." />
        {hosts.filter(({ kind }) => kind === 'local').map((host) => (
          <LocalHost key={host.name} host={host} />
        ))}
      </Panel>

      <AliasPanel exampleHost={exampleHost} />
      <DcxPanel dcx={status.dcx} exampleHost={exampleHost} />

      <InstallDialog
        host={status.hosts.find((host) => host.name === installing)}
        publicKey={publicKeyOf(status.hosts.find((host) => host.name === installing))}
        onClose={() => setInstalling(undefined)}
      />
      <SetupDialog
        host={hostToSetUp}
        publicKey={publicKeyOf(hostToSetUp)}
        onClose={() => {
          setSettingUp(undefined)
          leaveLink()
        }}
      />
      <HostDialog
        opened={!!editing || !!linked}
        host={linked ?? editing?.host}
        keys={status.keys}
        onClose={() => {
          setEditing(undefined)
          leaveLink()
        }}
      />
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

function HostActions({ host, onInstall, onSetUp }: { host: SshHostStatus; onInstall: () => void; onSetUp: () => void }) {
  const checkHost = useCheckHost()
  const scan = useMutation({ mutationFn: () => scanHost(host.name) })
  const test = useMutation({ mutationFn: () => testHost(host.name), onSuccess: () => checkHost(host.name) })
  const entry = useStatus().data?.find(({ item }) => item.id === `host/${host.name}`)
  const isTrusted = host.trustedKeys.length > 0
  const isReady = entry?.result?.state === 'online'

  return (
    <Stack gap="xs">
      <Group gap="xs">
        <Button variant={isReady ? 'default' : 'filled'} aria-label={`Set up ${host.name}`} onClick={onSetUp}>
          Set up…
        </Button>
        <Button variant="default" loading={scan.isPending} title="Shows the key the server answers with, and whether it is the one you know" onClick={() => scan.mutate()}>
          {isTrusted ? 'Check host key' : 'Trust host key'}
        </Button>
        <Button variant="default" disabled={!host.hasKey} title="Puts the app’s public key on the server, so that it lets the app in" onClick={onInstall}>
          Install key
        </Button>
        <Button variant="default" disabled={!host.hasKey} loading={test.isPending} title="Logs in with the app’s key" onClick={() => test.mutate()}>
          Test
        </Button>
      </Group>
      <ErrorNote error={scan.error ?? test.error} />
      {test.data && !test.isPending ? (
        <ResultNote result={test.data} />
      ) : (
        entry?.result && (
          <StatusReason
            message={entry.result.message}
            problem={entry.result.problem}
            item={entry.item}
            color={isReady ? 'teal' : 'orange'}
            size="xs"
          />
        )
      )}
      <TrustDialog
        host={host}
        scan={scan.data}
        onTrusted={() => {
          scan.reset()
          void checkHost(host.name)
        }}
        onClose={() => scan.reset()}
      />
    </Stack>
  )
}
