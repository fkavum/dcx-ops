import { Code, Radio, Select, Stack, Text } from '@mantine/core'
import type { AppConfig, ScriptConfig } from '../../api/types'
import { hostLabel, hostOf, scriptHostOf } from '../remote-sessions/api'
import { nameWithLabel } from '../ssh/names'

interface WhereItRunsProps {
  config: AppConfig
  project: string | null
  script: ScriptConfig
  onChange: (part: Partial<Pick<ScriptConfig, 'host' | 'environment' | 'runner'>>) => void
  error?: string
}

/** On which machine, and whether it goes on without the app; with what follows from it. */
export function WhereItRuns({ config, project, script, onChange, error }: WhereItRunsProps) {
  const host = scriptHostOf(config, project, script)
  const environments = config.projects.find(({ id }) => id === project)?.environments ?? []
  const hosts = config.hosts.filter(({ kind }) => kind === 'remote')
  const value = script.environment ? `environment ${script.environment}` : hostOf(config, script.host) ? `host ${script.host}` : ''
  const options = [
    { value: '', label: 'This PC' },
    ...hosts.map((host) => ({ value: `host ${host.name}`, label: nameWithLabel(host) })),
    ...environments.map(({ name, host: on, kind }) => ({
      value: `environment ${name}`,
      label: `the host of ${name} (${kind === 'local' ? 'this PC' : on ? hostLabel(hostOf(config, on)) : 'not known yet'})`,
    })),
  ]
  const inScreen = script.runner === 'screen'
  const alias = config.hosts.find(({ name }) => name === host)?.alias ?? host
  const session = `${`${project ?? 'general'}-${script.id || 'script'}`.toLowerCase().replace(/[^a-z0-9]+/g, '-')}-<date>-<time>`

  return (
    <Stack gap="sm">
      <Select
        label="Runs on"
        description={project === null ? undefined : 'A host by its name, or that of an environment: then it follows when the environment moves'}
        allowDeselect={false}
        data={options.some((option) => option.value === value) ? options : [...options, { value, label: `${value.slice(value.indexOf(' ') + 1)} (not in the config)` }]}
        value={value}
        error={error}
        onChange={(next) => {
          const [kind, name] = [next!.slice(0, next!.indexOf(' ')), next!.slice(next!.indexOf(' ') + 1)]
          onChange({ host: kind === 'host' ? name : null, environment: kind === 'environment' ? name : null })
        }}
      />
      <Radio.Group label="How" size="xs" value={script.runner} onChange={(runner) => onChange({ runner: runner as ScriptConfig['runner'] })}>
        <Stack gap={6} mt={4}>
          <Radio
            size="xs"
            value="process"
            label={host ? 'Over ssh' : 'As a job of this app'}
            description={host ? 'The output is shown here. The script ends when the connection does, or this app.' : 'The output is shown here. The script ends when this app does.'}
          />
          <Radio
            size="xs"
            value="screen"
            label="Inside screen"
            description="Goes on when this app is closed or the connection breaks. Its log is followed here, and you can attach to it."
          />
        </Stack>
      </Radio.Group>
      {inScreen ? (
        <Text fz="xs" c="dimmed" component="div" style={{ overflowWrap: 'anywhere' }}>
          The log and the exit code of a run are on {hostLabel(host)}, in <Code>~/.dcx-ops/runs/{session}/</Code>. To attach in a terminal:{' '}
          <Code>{host ? `dcx ssh ${alias} -t screen -r …` : 'screen -r …'}</Code>; every run has a button that copies this. Needs the program <Code>screen</Code> there
          {host ? '' : ', which Windows does not have'}. A script that asks a question waits: answer it with “Send input” below its output, or attach.
        </Text>
      ) : (
        <Text fz="xs" c="dimmed">
          There is no terminal: a script that asks a question gets no answer (end of file) and normally stops. If it has an option like <Code>--yes</Code>, add it as an argument of the type
          “Always passed”. To answer while it runs, choose “Inside screen”.
        </Text>
      )}
    </Stack>
  )
}
