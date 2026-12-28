import { Anchor, Button, Group, NumberInput, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useCheckedRequest } from '../../api/projectForm'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { ErrorNote } from '../../components/ErrorNote'
import { formatBytes } from '../../components/format'
import { Panel } from '../../components/Panel'
import { useScrollToHash } from '../../components/useScrollToHash'
import { usePathReport } from './api'
import { previewJobHistory, useJobHistory, useJobHistoryChanges, type JobHistory, type JobHistoryLimits } from './jobHistory'

const count = (jobs: number) => `${jobs} ${jobs === 1 ? 'job' : 'jobs'}`

const amount = ({ removeJobs, removeBytes }: JobHistory) => `${count(removeJobs)}, ${formatBytes(removeBytes)},`

/** How much of the job history is kept. Other pages link here with #job-history. */
export function JobHistoryPanel() {
  const panel = useScrollToHash('job-history', usePathReport().isFetched)
  const history = useJobHistory()
  return (
    <div ref={panel}>
      <Panel title="Job history" hint={history.data && `${count(history.data.jobs)}, ${formatBytes(history.data.bytes)}`}>
        <ErrorNote error={history.error} />
        {history.data && <Form key={JSON.stringify(history.data.limits)} history={history.data} />}
      </Panel>
    </div>
  )
}

function Form({ history }: { history: JobHistory }) {
  const { save, clean } = useJobHistoryChanges()
  const [form, setForm] = useState<Record<keyof JobHistoryLimits, number | string>>(history.limits)
  const [confirming, setConfirming] = useState(false)
  const limits: JobHistoryLimits = { days: Number(form.days), maxJobs: Number(form.maxJobs), maxMegabytes: Number(form.maxMegabytes) }
  const isComplete = Object.values(form).every((value) => value !== '')
  const isChanged = JSON.stringify(limits) !== JSON.stringify(history.limits)
  const check = useCheckedRequest(isChanged && isComplete ? limits : undefined, previewJobHistory)
  const preview = isChanged ? (check.isCurrent ? check.data : undefined) : history

  const field = (name: keyof JobHistoryLimits, label: string, description: string, max: number) => (
    <NumberInput label={label} description={description} w={210} min={1} max={max} allowDecimal={false} value={form[name]} onChange={(value) => setForm({ ...form, [name]: value })} />
  )

  return (
    // The dialog is not in the form: its button would send that, too.
    <>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          clean.reset()
          save.mutate(limits)
        }}
      >
        <Stack gap="xs">
          <Text fz="sm">
            Everything the app runs is kept with its output. Once a day the oldest jobs go, when there is more than any of these limits allows. What runs, what ended less than a day ago, and
            the last job of each kind and of each scheduled backup always stay. Dumps have rules of their own.
          </Text>
          <Group gap="sm" align="flex-start">
            {field('days', 'Keep for … days', 'After a job has ended', 3650)}
            {field('maxJobs', 'At most … jobs', 'All kinds together', 100_000)}
            {field('maxMegabytes', 'At most … MB', 'Of output, all jobs together', 1_000_000)}
          </Group>
          <Text fz="sm" c={preview && preview.removeJobs > 0 ? undefined : 'dimmed'} role="status" mih={20}>
            {preview && (preview.removeJobs > 0 ? `${isChanged ? 'With these limits' : 'With the next cleanup'} ${amount(preview)} go.` : `Nothing to remove${isChanged ? ' with these limits' : ''}.`)}
            {!!preview?.kept && ` ${count(preview.kept)} over a limit always ${preview.kept === 1 ? 'stays' : 'stay'}.`}
          </Text>
          <Group gap="xs">
            <Button type="submit" variant="default" disabled={!isChanged || !isComplete || !!check.error} loading={save.isPending}>
              Save
            </Button>
            <Button
              variant="default"
              disabled={isChanged || history.removeJobs === 0}
              title={isChanged ? 'Save the limits first' : undefined}
              onClick={() => setConfirming(true)}
            >
              Clean up now…
            </Button>
            {clean.data && !isChanged && (
              <Text fz="sm" c="teal">
                Removed {count(clean.data.jobs)}, {formatBytes(clean.data.bytes)}.
              </Text>
            )}
            <Anchor component={Link} to="/general/background" fz="xs">
              When it runs
            </Anchor>
          </Group>
          <ErrorNote error={save.error ?? check.error} />
        </Stack>
      </form>
      <ConfirmDialog opened={confirming} title="Clean up the job history" confirmLabel="Remove" danger onConfirm={() => clean.mutateAsync()} onClose={() => setConfirming(false)}>
        Deletes {count(history.removeJobs)} with their output, {formatBytes(history.removeBytes)} of {formatBytes(history.bytes)}. {count(history.jobs - history.removeJobs)} stay.
      </ConfirmDialog>
    </>
  )
}
