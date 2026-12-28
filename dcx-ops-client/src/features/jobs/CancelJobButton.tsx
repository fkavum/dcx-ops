import { Button, Text } from '@mantine/core'
import { useState } from 'react'
import { useCancelJob } from '../../api/hooks'
import type { JobInfo } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'

/** What is lost by cancelling. Nothing worth a question for other jobs: they can be started again. */
function warning({ kind, meta }: JobInfo): string | undefined {
  if (kind === 'mysql-restore') return `If the load has begun, ${meta.database} on ${meta.target} is left partly restored.`
  if (kind === 'service' && meta.runsIn === 'Process') return 'The service runs in this job and stops with it.'
  return undefined
}

/** Asks first when cancelling does damage. `compact` for table rows. */
export function CancelJobButton({ job, compact }: { job: JobInfo; compact?: boolean }) {
  const cancel = useCancelJob()
  const [asking, setAsking] = useState(false)
  const text = warning(job)

  return (
    // In a clickable row; events of the dialog bubble through React too.
    <span onClick={(event) => event.stopPropagation()}>
      <Button
        color="red"
        variant="light"
        size={compact ? 'compact-xs' : undefined}
        loading={cancel.isPending && !asking}
        onClick={() => (text ? setAsking(true) : cancel.mutate(job.id))}
      >
        {compact ? 'Cancel' : 'Cancel job'}
      </Button>
      {!asking && cancel.error && (
        <Text c="red" fz="xs">
          {cancel.error.message}
        </Text>
      )}
      <ConfirmDialog
        opened={asking}
        title={`Cancel "${job.title}"?`}
        confirmLabel="Stop job"
        danger
        onConfirm={() => cancel.mutateAsync(job.id)}
        onClose={() => setAsking(false)}
      >
        {text}
      </ConfirmDialog>
    </span>
  )
}
