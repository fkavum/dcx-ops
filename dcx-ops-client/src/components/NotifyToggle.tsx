import { Anchor, MultiSelect, Stack, Switch, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useConfig } from '../api/hooks'
import { channelTypes } from '../api/notifications'
import type { NotifyConfig } from '../api/types'

interface NotifyToggleProps {
  label?: string
  /** What leads to a message. */
  description?: string
  value: NotifyConfig | null
  /** Null when it is off and nothing is chosen: then the field can leave the config. */
  onChange: (value: NotifyConfig | null) => void
  disabled?: boolean
}

/** The "notify" of anything in the config: on or off, and to which channels. None chosen means all, also those added later. */
export function NotifyToggle({ label = 'Notify me', description, value, onChange, disabled }: NotifyToggleProps) {
  const channels = useConfig().data?.config.notifications?.channels ?? []
  const chosen = value?.channels ?? []
  const change = (enabled: boolean, names: string[]) => onChange(names.length > 0 ? { enabled, channels: names } : enabled ? { enabled } : null)
  const names = [...new Set([...channels.map(({ name }) => name), ...chosen])] // one that is gone still shows, so that it can be taken out
  const labelOf = (name: string) => {
    const channel = channels.find((candidate) => candidate.name === name)
    return channel ? `${name} · ${channelTypes[channel.type]}${channel.enabled ? '' : ' (off)'}` : `${name} (does not exist)`
  }

  return (
    <Stack gap={6}>
      <Switch label={label} description={description} disabled={disabled} checked={value?.enabled ?? false} onChange={(event) => change(event.currentTarget.checked, chosen)} />
      {value?.enabled &&
        (names.length === 0 ? (
          <Text fz="xs" c="orange">
            There is no channel yet, so nothing is sent.{' '}
            <Anchor component={Link} to="/general/settings#notifications" inherit>
              Set up Telegram or Discord
            </Anchor>
          </Text>
        ) : (
          <MultiSelect
            aria-label={`${label}: channels`}
            placeholder={chosen.length === 0 ? 'All channels' : undefined}
            disabled={disabled}
            clearable
            data={names.map((name) => ({ value: name, label: labelOf(name) }))}
            value={chosen}
            onChange={(next) => change(true, next)}
          />
        ))}
    </Stack>
  )
}
