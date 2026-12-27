import { Select } from '@mantine/core'
import { useCheckInterval } from './api'

export function IntervalSelect() {
  const [minutes, setMinutes] = useCheckInterval()
  return (
    <Select
      aria-label="Automatic checks"
      w={140}
      allowDeselect={false}
      data={[
        { value: '0', label: 'Paused' },
        { value: '1', label: 'Every minute' },
        { value: '5', label: 'Every 5 minutes' },
        { value: '15', label: 'Every 15 minutes' },
      ]}
      value={minutes}
      onChange={(value) => value && setMinutes(value)}
    />
  )
}
