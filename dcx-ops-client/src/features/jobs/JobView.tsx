import { Anchor, Code, Group, Text } from '@mantine/core'
import { useJob, useRefreshJobs } from '../../api/hooks'
import { isFinished } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { formatDuration, formatTime } from '../../components/format'
import { TerminalPane } from '../../components/TerminalPane'
import { CancelJobButton } from './CancelJobButton'
import { JobEndSwitch } from './JobEndSwitch'

/** One job: what it runs, cancel, live output. Fills the height it is given, like TerminalPane. */
export function JobView({ jobId }: { jobId: string }) {
  const job = useJob(jobId)
  const refresh = useRefreshJobs()
  if (!job.data) {
    return <ErrorNote error={job.error} />
  }

  const { kind, title, commandLine, state, startedAt, createdAt, endedAt } = job.data
  return (
    <>
      <Group justify="space-between" wrap="nowrap" align="flex-start">
        <div style={{ minWidth: 0 }}>
          <Text fw={600}>{title}</Text>
          <Text c="dimmed" fz="xs">
            {formatTime(startedAt ?? createdAt)} · {startedAt ? formatDuration(startedAt, endedAt) : 'waiting'}
          </Text>
        </div>
        <Group gap="xs" wrap="nowrap">
          {!isFinished(state) && <JobEndSwitch jobId={jobId} />}
          <Anchor href={`/api/jobs/${jobId}/output`} fz="xs">
            Download output
          </Anchor>
          {!isFinished(state) && <CancelJobButton job={job.data} />}
        </Group>
      </Group>
      {commandLine && (
        <Code block mah={120} style={{ flexShrink: 0, overflow: 'auto', whiteSpace: 'pre-wrap' }}>
          {commandLine}
        </Code>
      )}
      <TerminalPane
        streamId={jobId}
        title="Output"
        onEnd={refresh}
        footer={
          kind === 'script' &&
          !isFinished(state) && (
            <Text c="dimmed" fz="xs" px="xs" py={4}>
              This run has no terminal, so it cannot be answered: a script that asks something gets “end of file”. One that runs “Inside screen” can be.
            </Text>
          )
        }
      />
    </>
  )
}
