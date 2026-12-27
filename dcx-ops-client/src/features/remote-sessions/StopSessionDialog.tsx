import { Code } from '@mantine/core'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { hostLabel, useStopSession } from './api'

interface StopSessionDialogProps {
  host: string
  /** Open while set. */
  session: string | undefined
  onClose: () => void
}

export function StopSessionDialog({ host, session, onClose }: StopSessionDialogProps) {
  const stop = useStopSession(host)
  return (
    <ConfirmDialog
      opened={session !== undefined}
      title="Stop this run"
      confirmLabel="Stop"
      danger
      onConfirm={() => stop.mutateAsync(session!)}
      onClose={onClose}
    >
      Closes the screen session <Code>{session}</Code> on {hostLabel(host)} and ends everything the script has started there. Its log
      stays.
    </ConfirmDialog>
  )
}
