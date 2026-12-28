import { Select } from '@mantine/core'
import { useRounds, useSetRounds } from './api'

const choices = [
  { value: '1', label: 'Every minute' },
  { value: '5', label: 'Every 5 minutes' },
  { value: '15', label: 'Every 15 minutes' },
]

/** How often the app checks everything by itself. One setting for the whole app. */
export function IntervalSelect() {
  const rounds = useRounds().data
  const set = useSetRounds()
  if (!rounds) return null

  const { schedule } = rounds
  const minutes = schedule.kind === 'interval' && !schedule.hours ? String(schedule.minutes) : ''
  // One that was written into the config by hand.
  const own = choices.some(({ value }) => value === minutes) ? [] : [{ value: 'own', label: rounds.scheduleText }]
  return (
    <Select
      aria-label="Checks in the background"
      w={160}
      allowDeselect={false}
      disabled={set.isPending}
      error={set.error?.message}
      data={[{ value: 'paused', label: 'Paused' }, ...choices, ...own]}
      value={rounds.paused ? 'paused' : own.length > 0 ? 'own' : minutes}
      onChange={(value) => {
        if (value === 'paused') set.mutate({ paused: true })
        else if (value) set.mutate({ paused: false, schedule: value === 'own' ? undefined : { kind: 'interval', minutes: Number(value) } })
      }}
    />
  )
}
