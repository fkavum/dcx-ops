import { Button, Group, Menu, TextInput } from '@mantine/core'
import { useState } from 'react'
import { useMutes, useSetMute } from '../../api/notifications'
import { describeMute } from './mute'

const choices = [
  { label: 'For 1 hour', minutes: 60 },
  { label: 'For 8 hours', minutes: 8 * 60 },
  { label: 'Until I unmute', minutes: undefined },
]

interface MuteControlProps {
  project?: string
  /** Id of one item of the status pages, instead of a project. */
  item?: string
  size?: string
}

/** Mutes the messages of one project or item, or everything without one; muted, it says until when and ends it. */
export function MuteControl({ project, item, size }: MuteControlProps) {
  const mutes = useMutes().data
  const set = useSetMute()
  const [open, setOpen] = useState(false)
  const [until, setUntil] = useState('')
  if (!mutes) return null

  const mute = item ? mutes.items[item] : project ? mutes.projects[project] : mutes.all
  if (mute) {
    return (
      <Button size={size} color="orange" variant="light" loading={set.isPending} title="Send messages again" onClick={() => set.mutate({ project, item, muted: false })}>
        Muted {describeMute(mute)} · Unmute
      </Button>
    )
  }

  const start = (minutes?: number) => {
    set.mutate({ project, item, muted: true, minutes })
    setOpen(false)
  }
  const minutesUntil = () => (until ? Math.ceil((new Date(until).getTime() - Date.now()) / 60_000) : 0)
  return (
    // Not in a portal for an item: it is inside a popover, which a click outside of it closes.
    <Menu opened={open} onChange={setOpen} position="bottom-end" withinPortal={!item}>
      <Menu.Target>
        <Button size={size} variant="default" loading={set.isPending} color={set.isError ? 'red' : undefined} title={set.error?.message}>
          {item ? 'Mute until…' : project ? 'Mute notifications' : 'Mute all'}
        </Button>
      </Menu.Target>
      <Menu.Dropdown>
        {choices.map(({ label, minutes }) => (
          <Menu.Item key={label} fz="sm" onClick={() => start(minutes)}>
            {label}
          </Menu.Item>
        ))}
        <Menu.Divider />
        <Group gap={6} px="xs" py={4} wrap="nowrap" align="flex-end">
          <TextInput
            type="datetime-local"
            label="Until"
            size="xs"
            value={until}
            onChange={(event) => setUntil(event.currentTarget.value)}
            onKeyDown={(event) => event.stopPropagation()} // the menu takes letters and arrows for itself
          />
          <Button
            size="xs"
            disabled={!until}
            onClick={() => {
              if (minutesUntil() > 0) start(minutesUntil())
              else setUntil('')
            }}
          >
            Mute
          </Button>
        </Group>
      </Menu.Dropdown>
    </Menu>
  )
}
