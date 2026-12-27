import { Code, Stack, Text } from '@mantine/core'
import { Panel } from '../../components/Panel'
import { CommandLine } from './CommandLine'
import type { DcxInfo } from './api'

/** How to get the dcx command into a terminal. */
export function DcxPanel({ dcx, exampleHost }: { dcx: DcxInfo; exampleHost: string }) {
  const folder = dcx.path.replace(/[\\/][^\\/]*$/, '')
  const install = dcx.windows
    ? `[Environment]::SetEnvironmentVariable('Path', [Environment]::GetEnvironmentVariable('Path', 'User') + ';${folder}', 'User')`
    : `sudo mkdir -p /usr/local/bin && sudo ln -sf '${dcx.path}' /usr/local/bin/dcx`

  return (
    <Panel title="In your terminal" hint="Works when DCX Ops is not running">
      <Stack gap="sm">
        <CommandLine label={dcx.windows ? 'Install once, in PowerShell, then open a new terminal:' : 'Install once:'} value={install} />
        {dcx.customDir && (
          <CommandLine
            label="The ssh folder is not the default one, so the command has to be told. Put this into your shell profile:"
            value={dcx.windows ? `setx DCX_SSH_DIR "${dcx.customDir}"` : `export DCX_SSH_DIR='${dcx.customDir}'`}
          />
        )}
        <Text fz="sm">
          Then <Code>dcx ssh {exampleHost}</Code>, <Code>dcx scp {exampleHost}:file .</Code>, <Code>dcx git clone …</Code>, and{' '}
          <Code>dcx hosts</Code> for the list.
        </Text>
        <CommandLine label="To make plain git use the app's keys in one repository, run this inside it:" value={`git config core.sshCommand "${dcx.gitSshCommand}"`} />
      </Stack>
    </Panel>
  )
}
