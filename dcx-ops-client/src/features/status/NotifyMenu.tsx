import { Button, Menu } from '@mantine/core'
import type { StatusEntry } from './api'
import { BellIcon } from './BellIcon'
import { isOn, useSetStatusNotify, useStatusNotify } from './notify'

interface NotifyMenuProps {
  entries: StatusEntry[]
  /** What they are: "prod", "Shop". */
  what: string
  size?: 'compact-xs' | 'xs'
}

/** Messages for many items at once. Of one that is on, the chosen channels stay. */
export function NotifyMenu({ entries, what, size = 'compact-xs' }: NotifyMenuProps) {
  const items = useStatusNotify().data?.items ?? []
  const set = useSetStatusNotify()
  const all = items.filter(({ id }) => entries.some(({ item }) => item.id === id))
  if (all.length === 0) return null

  const on = all.filter(isOn).length
  // Services on this PC are started and stopped all day.
  const elsewhere = all.filter(({ id }) => !id.startsWith('service/'))
  const change = (chosen: typeof all, enabled: boolean) => set.mutate({ ids: chosen.map(({ id }) => id), enabled })
  return (
    <Menu position="bottom-end" withinPortal>
      <Menu.Target>
        <Button
          variant="default"
          size={size}
          loading={set.isPending}
          c={set.isError ? 'red' : undefined}
          title={set.error?.message ?? `You are told about ${on} of ${all.length} in ${what}`}
          aria-label={`Notifications for ${what}: ${on} of ${all.length} on`}
          leftSection={<BellIcon state={on > 0 ? 'on' : 'off'} />}
        >
          {on}/{all.length}
        </Button>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>Tell me when something in {what} goes down</Menu.Label>
        {elsewhere.length > 0 && elsewhere.length < all.length && (
          <Menu.Item fz="sm" onClick={() => change(elsewhere, true)}>
            On for all but the services on this PC ({elsewhere.length})
          </Menu.Item>
        )}
        <Menu.Item fz="sm" disabled={on === all.length} onClick={() => change(all, true)}>
          On for all ({all.length})
        </Menu.Item>
        <Menu.Item fz="sm" disabled={on === 0} onClick={() => change(all, false)}>
          Off for all
        </Menu.Item>
      </Menu.Dropdown>
    </Menu>
  )
}
