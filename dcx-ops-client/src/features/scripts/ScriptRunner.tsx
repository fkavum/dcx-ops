import { Button } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useRefreshJobs } from '../../api/hooks'
import type { AppConfig, NotifyEnd, ScriptConfig } from '../../api/types'
import { JobView } from '../jobs/JobView'
import { scriptHostOf, useRefreshSessions } from '../remote-sessions/api'
import { RemoteRunView } from '../remote-sessions/RemoteRunView'
import { SessionsPanel } from '../remote-sessions/SessionsPanel'
import { clearSecrets, defaultValues, maskSecrets, runScript, useScriptPreview } from './api'
import { ScriptForm } from './ScriptForm'
import { ScriptJobs } from './ScriptJobs'

interface ScriptRunnerProps {
  config: AppConfig
  project: string | null
  script: ScriptConfig
  editUrl: string
}

/** The run form of one script, and below it the run it started. */
export function ScriptRunner({ config, project, script, editUrl }: ScriptRunnerProps) {
  const host = scriptHostOf(config, project, script)
  const inScreen = script.runner === 'screen'
  // In the URL, so a reload still shows the run.
  const [shown, setShown] = useSearchParams()
  const jobId = shown.get('job')
  const session = shown.get('run')

  const [values, setValues] = useState(() => defaultValues(script))
  const [settled] = useDebouncedValue(values, 200)
  const preview = useScriptPreview({ project, script: script.id, args: maskSecrets(script.args, settled) })
  /** Until it is changed here, as the script says. */
  const [chosen, setChosen] = useState<NotifyEnd>()
  const notify = chosen ?? script.notifyEnd
  const refreshJobs = useRefreshJobs()
  const refreshSessions = useRefreshSessions()

  async function run() {
    const result = await runScript({ project, script: script.id, args: settled, notify })
    void refreshJobs()
    if (inScreen) void refreshSessions(host)
    setValues((current) => clearSecrets(script.args, current))
    setShown(result.session ? { run: result.session } : { job: result.job.id })
  }

  return (
    <>
      <ScriptForm
        config={config}
        project={project}
        script={script}
        values={values}
        onChange={(name, value) => setValues({ ...values, [name]: value })}
        preview={preview}
        isCurrent={settled === values && preview.isSuccess && !preview.isPlaceholderData}
        onRun={run}
        notify={notify}
        onNotify={setChosen}
        panelActions={
          <Button component={Link} to={editUrl} variant="subtle" color="gray">
            Edit
          </Button>
        }
      >
        {(jobId || session) && (
          <Button variant="default" onClick={() => setShown({})}>
            Show earlier runs
          </Button>
        )}
      </ScriptForm>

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
    </>
  )
}
