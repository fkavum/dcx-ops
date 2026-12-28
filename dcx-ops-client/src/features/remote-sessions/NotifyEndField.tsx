import { Anchor, Checkbox, Group, Switch, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useBackgroundTasks } from '../../api/background'
import type { NotifyEnd } from '../../api/types'
import { useHasChannel } from '../status/notify'

interface NotifyEndFieldProps {
  value: NotifyEnd
  onChange: (value: NotifyEnd) => void
  label?: string
  description?: string
  disabled?: boolean
}

/** A message at the end of a run in screen: off, on, or only when it fails. Says when nothing would arrive. */
export function NotifyEndField({ value, onChange, label = 'Notify me when it ends', description, disabled }: NotifyEndFieldProps) {
  const isOn = value !== 'off'
  return (
    <div>
      <Group gap="sm" align="flex-start">
        <Switch
          label={label}
          title="Also when no page is open, and when DCX Ops was off at that time: then at its next start"
          description={description}
          disabled={disabled}
          checked={isOn}
          onChange={(event) => onChange(event.currentTarget.checked ? 'on' : 'off')}
        />
        {isOn && <Checkbox label="only when it fails" disabled={disabled} checked={value === 'onFailure'} onChange={(event) => onChange(event.currentTarget.checked ? 'onFailure' : 'on')} />}
      </Group>
      {isOn && <WhyNot />}
    </div>
  )
}

function WhyNot() {
  const hasChannel = useHasChannel()
  const background = useBackgroundTasks().data
  if (!hasChannel) {
    return (
      <Text fz="xs" c="orange">
        No notification channel is on, so nothing is sent.{' '}
        <Anchor component={Link} to="/general/settings#notifications" inherit>
          Set up Telegram or Discord
        </Anchor>
      </Text>
    )
  }
  const watch = background?.tasks.find(({ id }) => id === 'run-watch')
  return background?.isOff || watch?.enabled === false ? (
    <Text fz="xs" c="orange">
      {background?.isOff ? 'Nothing runs by itself in this instance of DCX Ops, so nothing is sent.' : 'Watching runs is switched off on '}
      {!background?.isOff && (
        <Anchor component={Link} to="/general/background" inherit>
          Background tasks
        </Anchor>
      )}
    </Text>
  ) : null
}
