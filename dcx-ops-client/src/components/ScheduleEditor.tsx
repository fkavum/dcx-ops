import { Chip, Group, NumberInput, Select, Stack, Text, TextInput } from '@mantine/core'
import { useSchedulePreview } from '../api/background'
import type { ScheduleConfig, Weekday } from '../api/types'
import { formatSoon } from './format'

const days: { value: Weekday; label: string }[] = [
  { value: 'monday', label: 'Mon' },
  { value: 'tuesday', label: 'Tue' },
  { value: 'wednesday', label: 'Wed' },
  { value: 'thursday', label: 'Thu' },
  { value: 'friday', label: 'Fri' },
  { value: 'saturday', label: 'Sat' },
  { value: 'sunday', label: 'Sun' },
]

const kinds: { value: ScheduleConfig['kind']; label: string }[] = [
  { value: 'interval', label: 'Every few hours or minutes' },
  { value: 'daily', label: 'Every day' },
  { value: 'weekly', label: 'On days of the week' },
]

interface ScheduleEditorProps {
  label?: string
  value: ScheduleConfig
  /** Gets only the fields that the chosen kind uses, as they go into the config. */
  onChange: (value: ScheduleConfig) => void
  error?: string
  disabled?: boolean
}

/** When something is done by itself, with what that means in words and the next times. */
export function ScheduleEditor({ label = 'When', value, onChange, error, disabled }: ScheduleEditorProps) {
  const { data: preview, error: previewError } = useSchedulePreview(value)
  const problem = error ?? previewError?.message ?? preview?.problem
  // Minutes in the config stay minutes, also 90 of them.
  const inMinutes = value.minutes !== undefined
  const every = inMinutes ? (value.minutes ?? 0) + (value.hours ?? 0) * 60 : value.hours
  const time = value.time ?? '03:00'

  const setKind = (kind: ScheduleConfig['kind']) =>
    onChange(kind === 'interval' ? { kind, hours: 6 } : kind === 'daily' ? { kind, time } : { kind, time, days: value.days ?? ['monday'] })
  const setEvery = (number: number | string, unit: string) => {
    const count = number === '' ? 0 : Math.trunc(Number(number))
    onChange(unit === 'minutes' ? { kind: 'interval', minutes: count } : { kind: 'interval', hours: count })
  }

  return (
    <Stack gap={6}>
      <Group gap="xs" align="flex-end">
        <Select label={label} w={210} allowDeselect={false} disabled={disabled} data={kinds} value={value.kind} onChange={(kind) => kind && setKind(kind as ScheduleConfig['kind'])} />
        {value.kind === 'interval' ? (
          <>
            <NumberInput aria-label="How many" w={80} min={1} allowDecimal={false} allowNegative={false} disabled={disabled} value={every || ''} onChange={(number) => setEvery(number, inMinutes ? 'minutes' : 'hours')} />
            <Select aria-label="Unit" w={100} allowDeselect={false} disabled={disabled} data={['hours', 'minutes']} value={inMinutes ? 'minutes' : 'hours'} onChange={(unit) => unit && setEvery(every ?? 1, unit)} />
          </>
        ) : (
          <TextInput aria-label="Time" type="time" w={110} disabled={disabled} value={time} onChange={(event) => onChange({ ...value, time: event.currentTarget.value })} />
        )}
      </Group>
      {value.kind === 'weekly' && (
        <Chip.Group multiple value={value.days ?? []} onChange={(chosen) => onChange({ ...value, days: days.map((day) => day.value).filter((day) => chosen.includes(day)) })}>
          <Group gap={4}>
            {days.map((day) => (
              <Chip key={day.value} value={day.value} size="xs" radius="sm" disabled={disabled}>
                {day.label}
              </Chip>
            ))}
          </Group>
        </Chip.Group>
      )}
      <Text fz="xs" c={problem ? 'red' : 'dimmed'} role="status">
        {problem ?? (preview ? `${preview.text}. Next: ${preview.next.map(formatSoon).join(' · ')}` : ' ')}
      </Text>
    </Stack>
  )
}
