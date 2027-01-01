import { Badge, Button, Code, Group, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import type { AppConfig, NotifyEnd, ScriptConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { hostLabel, scriptHostOf } from '../remote-sessions/api'
import { NotifyEndField } from '../remote-sessions/NotifyEndField'
import { ArgFields } from './ArgFields'
import { withLists, type ArgValues, type ScriptPreview } from './api'

interface ScriptFormProps {
  config: AppConfig
  project: string | null
  script: ScriptConfig
  values: ArgValues
  onChange: (name: string, value: string) => void
  preview: { data?: ScriptPreview; error: Error | null }
  /** The preview is about these values: never run something other than the command on screen. */
  isCurrent: boolean
  onRun: () => Promise<void>
  /** Whether to tell when the run ends. Only asked for a run in screen; a job has a switch while it runs. */
  notify: NotifyEnd
  onNotify: (value: NotifyEnd) => void
  /** "Run" when it is not given. */
  runLabel?: string
  /** Why it cannot be run, when that is not in the preview. */
  blocked?: string
  panelActions?: ReactNode
  children?: ReactNode
}

/** The form a script is run with: its arguments, the exact command, and a question first where the script wants one. */
export function ScriptForm({ config, project, script, values, onChange, preview, isCurrent, onRun, notify, onNotify, runLabel = 'Run', blocked, panelActions, children }: ScriptFormProps) {
  const host = scriptHostOf(config, project, script)
  const inScreen = script.runner === 'screen'
  const problem = preview.data?.problem ?? blocked
  // Of the definition that is being edited, not of the values: its own input says what is wrong with it.
  const badFields = preview.data?.fields ?? []
  const [confirming, setConfirming] = useState(false)
  const [starting, setStarting] = useState(false)
  const [error, setError] = useState<Error>()

  async function runNow() {
    setStarting(true)
    setError(undefined)
    try {
      await onRun()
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
        hint={script.description && <span style={{ whiteSpace: 'pre-line' }}>{script.description}</span>}
        actions={
          <>
            {host && <Badge color="grape" tt="none">{host}</Badge>}
            {inScreen && <Badge color="gray" tt="none">screen</Badge>}
            {panelActions}
          </>
        }
      >
        <form
          className="scripts-form"
          onSubmit={(event) => {
            event.preventDefault()
            if (!isCurrent || problem || starting) return
            if (script.confirm) setConfirming(true)
            else void runNow()
          }}
        >
          <ArgFields args={withLists(script.args, config.projects.find(({ id }) => id === project)?.lists)} values={values} onChange={onChange} />
          <ErrorNote error={preview.error ?? error} />
          {problem && (
            <Text c={badFields.length > 0 ? 'dimmed' : 'red'} fz="sm" style={{ overflowWrap: 'anywhere' }}>
              {badFields.some(({ field }) => field?.includes('[')) ? 'The command is shown again when the fields on the left are right.' : problem}
            </Text>
          )}
          {preview.data?.commandLine && (
            <div>
              {command}
              <Text c="dimmed" fz="xs" mt={4}>
                in {preview.data.workingDirectory} on {hostLabel(host)}
                {inScreen && ', in a screen session that goes on without this app'}
              </Text>
            </div>
          )}
          {inScreen && <NotifyEndField value={notify} onChange={onNotify} />}
          <Group gap="xs">
            <Button type="submit" disabled={!isCurrent || !!problem} loading={starting} color={script.confirm ? 'red' : undefined}>
              {script.confirm ? `${runLabel}…` : runLabel}
            </Button>
            {children}
          </Group>
        </form>
      </Panel>

      <ConfirmDialog opened={confirming} title={`Run "${script.name}"?`} confirmLabel="Run" danger onConfirm={onRun} onClose={() => setConfirming(false)}>
        {script.description && (
          <Text fz="sm" style={{ whiteSpace: 'pre-line' }}>
            {script.description}
          </Text>
        )}
        <Text fz="sm" mb={4}>
          On {hostLabel(host)}, in {preview.data?.workingDirectory}:
        </Text>
        {command}
      </ConfirmDialog>
    </>
  )
}
