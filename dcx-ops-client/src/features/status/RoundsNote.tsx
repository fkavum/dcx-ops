import { Alert, Button, Text } from '@mantine/core'
import { formatSoon, formatUntil } from '../../components/format'
import { useRounds, useSetRounds } from './api'
import { formatAge } from './states'
import { useNow } from './useNow'

/** That the checks go on without a page, and when the next ones are. */
export function RoundsNote() {
  const rounds = useRounds().data
  const set = useSetRounds()
  const now = useNow(1000)
  if (!rounds) return null

  if (rounds.isOff || rounds.paused) {
    return (
      <Alert color="orange" py="xs">
        {rounds.isOff ? (
          'This instance was started with DCX_OPS_BACKGROUND=off: nothing is checked by itself.'
        ) : (
          <>
            Checks in the background are paused: what is below gets old, and nobody is told when something goes down.{' '}
            <Button size="compact-xs" variant="default" ml={6} loading={set.isPending} onClick={() => set.mutate({ paused: false })}>
              Go on
            </Button>
          </>
        )}
      </Alert>
    )
  }

  return (
    <Text fz="xs" c="dimmed" role="note">
      Checked in the background {rounds.scheduleText.replace(/^./, (letter) => letter.toLowerCase())}, also when no page is open.{' '}
      {rounds.running ? 'A round is running now.' : rounds.nextRound && `Next round ${formatUntil(rounds.nextRound, now)}, at ${formatSoon(rounds.nextRound)}.`}{' '}
      {rounds.lastRound && `Last one ${formatAge(rounds.lastRound.startedAt, now)}: ${rounds.lastRound.message}.`}
    </Text>
  )
}
