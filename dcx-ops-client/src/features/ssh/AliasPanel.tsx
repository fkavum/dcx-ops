import { Alert, Badge, Button, Code, Group, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { AliasDialog } from './AliasDialog'
import { CommandLine } from './CommandLine'
import { useAliasChanges, useAliasStatus, type AliasShellStatus, type AliasStatus } from './alias'

const badges = {
  notSet: { color: 'gray', label: 'not set' },
  set: { color: 'teal', label: 'set' },
  outdated: { color: 'orange', label: 'not up to date' },
  broken: { color: 'red', label: 'damaged' },
}

/** "sshf": ssh with the app's config, as a command in the user's own terminals. */
export function AliasPanel({ exampleHost }: { exampleHost: string }) {
  const status = useAliasStatus()
  const { setAlias } = useAliasChanges()
  const [open, setOpen] = useState<'set' | 'remove'>()
  const [changed, setChanged] = useState<'set' | 'remove'>()

  const alias = status.data
  const present = alias?.shells.filter((shell) => shell.state !== 'notSet') ?? []

  return (
    <Panel
      title="Terminal alias"
      hint="Works when DCX Ops is not running"
      actions={
        <>
          <Button disabled={!alias} onClick={() => setOpen('set')}>
            Set alias
          </Button>
          <Button variant="default" disabled={present.length === 0} onClick={() => setOpen('remove')}>
            Remove alias
          </Button>
        </>
      }
    >
      <ErrorNote error={status.error} />
      {!alias && !status.error && (
        <Text fz="sm" c="dimmed">
          Looking at the shells of this PC…
        </Text>
      )}
      {alias && (
        <Stack gap="sm">
          <Summary alias={alias} present={present} exampleHost={exampleHost} />

          {present.some((shell) => shell.state === 'outdated') && (
            <Alert color="orange" py="xs">
              <Group justify="space-between" align="flex-start" wrap="nowrap">
                <Stack gap={4} style={{ minWidth: 0 }}>
                  <Text fz="sm">
                    Not up to date in {titles(present.filter((shell) => shell.state === 'outdated'))}. The ssh config is <Code>{alias.configFile}</Code>;
                    your terminal has:
                  </Text>
                  <Code block>{[...new Set(present.flatMap((shell) => shell.lines))].join('\n')}</Code>
                </Stack>
                <Button
                  loading={setAlias.isPending}
                  onClick={() =>
                    setAlias.mutate(
                      { name: alias.name, withCopy: alias.withCopy, shells: present.map((shell) => shell.id) },
                      { onSuccess: () => setChanged('set') },
                    )
                  }
                >
                  Update
                </Button>
              </Group>
              <ErrorNote error={setAlias.error} />
            </Alert>
          )}

          <Stack gap={6}>
            {alias.shells.map((shell) => (
              <ShellRow key={shell.id} shell={shell} />
            ))}
          </Stack>

          {changed && <AfterChange kind={changed} present={present} name={alias.name} />}
        </Stack>
      )}

      {alias && <AliasDialog kind={open} status={alias} onDone={setChanged} onClose={() => setOpen(undefined)} />}
    </Panel>
  )
}

function Summary({ alias, present, exampleHost }: { alias: AliasStatus; present: AliasShellStatus[]; exampleHost: string }) {
  return (
    <Text fz="sm" component="div">
      {present.length > 0 ? (
        <>
          <Code>{alias.name}</Code> is set in {titles(present)}, for example <Code>{`${alias.name} ${exampleHost}`}</Code> or{' '}
          <Code>{`${alias.name} ${exampleHost} hostname`}</Code>.
        </>
      ) : (
        <>
          Not set. It makes <Code>{alias.name}</Code> short for <Code>{`ssh -F ${alias.configFile}`}</Code> in your terminals.
        </>
      )}
      {!alias.configExists && (
        <Text fz="sm" c="orange">
          The ssh config does not exist yet; it is written with the first key or host. Until then the alias ends with an error of ssh.
        </Text>
      )}
    </Text>
  )
}

function ShellRow({ shell }: { shell: AliasShellStatus }) {
  const { color, label } = badges[shell.state]
  return (
    <Group gap="sm" wrap="nowrap" align="flex-start">
      <Text fz="sm" w={150} style={{ flexShrink: 0 }}>
        {shell.title}
      </Text>
      <Badge tt="none" color={color} variant="light" w={110} style={{ flexShrink: 0 }}>
        {label}
      </Badge>
      <div style={{ minWidth: 0 }}>
        {shell.files.map((file) => (
          <Text key={file} fz="xs" ff="monospace" c="dimmed" style={{ wordBreak: 'break-all' }}>
            {file}
          </Text>
        ))}
        {shell.note && (
          <Text fz="xs" c="orange">
            {shell.note}
          </Text>
        )}
      </div>
    </Group>
  )
}

function AfterChange({ kind, present, name }: { kind: 'set' | 'remove'; present: AliasShellStatus[]; name: string }) {
  const reload = present.filter((shell) => shell.reload)
  return (
    <Alert color="teal" py="xs" role="status">
      {kind === 'remove' ? (
        <Text fz="sm">Removed. Terminals that are open now keep the alias until you close them.</Text>
      ) : (
        <Stack gap="xs">
          <Text fz="sm">
            Done. <Code>{name}</Code> works in every new terminal tab. For one that is open now:
          </Text>
          {reload.map((shell) => (
            <CommandLine key={shell.id} label={shell.title} value={shell.reload!} />
          ))}
        </Stack>
      )}
    </Alert>
  )
}

const titles = (shells: AliasShellStatus[]) => shells.map((shell) => shell.title).join(', ')
