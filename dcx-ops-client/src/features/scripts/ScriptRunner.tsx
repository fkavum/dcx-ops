import { Badge, Button, Code, Group, Text } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useRefreshJobs } from '../../api/hooks'
import type { AppConfig, ScriptConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { JobView } from '../jobs/JobView'
import { hostLabel, hostOf, useRefreshSessions } from '../remote-sessions/api'
import { RemoteRunView } from '../remote-sessions/RemoteRunView'
import { SessionsPanel } from '../remote-sessions/SessionsPanel'
import { ArgFields } from './ArgFields'
import { defaultValues, runScript, useScriptPreview } from './api'
import { ScriptJobs } from './ScriptJobs'

interface ScriptRunnerProps {
  config: AppConfig
  project: string | null
  script: ScriptConfig
}

/** The run form of one script, and below it the run it started. */
export function ScriptRunner({ config, project, script }: ScriptRunnerProps) {
  const host = hostOf(config, script.host)
  const inScreen = script.runner === 'screen'
  // In the URL, so a reload still shows the run.
  const [shown, setShown] = useSearchParams()
  const jobId = shown.get('job')
  const session = shown.get('run')

  const [values, setValues] = useState(() => defaultValues(script))
  const [settled] = useDebouncedValue(values, 200)
  const preview = useScriptPreview(project, script.id, settled)
  // Never run something other than the command on screen.
  const current = settled === values && preview.isSuccess && !preview.isPlaceholderData
  const problem = preview.data?.problem

  const [confirming, setConfirming] = useState(false)
  const [starting, setStarting] = useState(false)
  const [error, setError] = useState<Error>()
  const refreshJobs = useRefreshJobs()
  const refreshSessions = useRefreshSessions()

  async function run() {
    const result = await runScript(project, script.id, settled)
    void refreshJobs()
    if (inScreen) void refreshSessions(host)
    setShown(result.session ? { run: result.session } : { job: result.job.id })
  }

  async function runNow() {
    setStarting(true)
    setError(undefined)
    try {
      await run()
    } catch (e) {
      setError(e as Error)
    } finally {
      setStarting(false)
    }
  }

  const command = (
    <Code block style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
      {preview.data?.commandLine}
    </Code>
  )

  return (
    <>
      <Panel
        title={script.name}
        hint={script.description}
        actions={
          <>
            {host && <Badge color="grape" tt="none">{host}</Badge>}
            {inScreen && <Badge color="gray" tt="none">screen</Badge>}
          </>
        }
      >
        <form
          className="scripts-form"
          onSubmit={(event) => {
            event.preventDefault()
            if (!current || problem || starting) return
            if (script.confirm) setConfirming(true)
            else void runNow()
          }}
        >
          <ArgFields args={script.args} values={values} onChange={(name, value) => setValues({ ...values, [name]: value })} />
          <ErrorNote error={preview.error ?? error} />
          {problem ? (
            <Text c="red" fz="sm">
              {problem}
            </Text>
          ) : (
            <div>
              {command}
              <Text c="dimmed" fz="xs" mt={4}>
                in {preview.data?.workingDirectory} on {hostLabel(host)}
                {inScreen && ', in a screen session that goes on without this app'}
              </Text>
            </div>
          )}
          <Group gap="xs">
            <Button type="submit" disabled={!current || !!problem} loading={starting} color={script.confirm ? 'red' : undefined}>
              {script.confirm ? 'Run…' : 'Run'}
            </Button>
            {(jobId || session) && (
              <Button variant="default" onClick={() => setShown({})}>
                Show earlier runs
              </Button>
            )}
          </Group>
        </form>
      </Panel>

      {session ? (
        <div className="scripts-output">
          <RemoteRunView key={session} host={host} session={session} />
        </div>
      ) : jobId ? (
        <div className="scripts-output">
          <JobView key={jobId} jobId={jobId} />
        </div>
      ) : inScreen ? (
        <SessionsPanel config={config} host={host} filter={({ label }) => label.project === project && label.script === script.id} />
      ) : (
        <ScriptJobs project={project} script={script.id} title="Earlier runs" />
      )}

      <ConfirmDialog
        opened={confirming}
        title={`Run "${script.name}"?`}
        confirmLabel="Run"
        danger
        onConfirm={run}
        onClose={() => setConfirming(false)}
      >
        {script.description && <Text fz="sm">{script.description}</Text>}
        <Text fz="sm" mb={4}>
          On {hostLabel(host)}, in {preview.data?.workingDirectory}:
        </Text>
        {command}
      </ConfirmDialog>
    </>
  )
}
