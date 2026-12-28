import { ActionIcon, Anchor, Badge, Group, Popover, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useMutes, useSentNotifications } from '../../api/notifications'
import { ErrorNote } from '../../components/ErrorNote'
import { formatSoon } from '../../components/format'
import { NotifyToggle } from '../../components/NotifyToggle'
import { describeMute } from '../notifications/mute'
import { MuteControl } from '../notifications/MuteControl'
import { severities } from '../notifications/severities'
import { BellIcon, type BellState } from './BellIcon'
import { isOn, useSetStatusNotify, useStatusNotify, type StatusNotifyItem } from './notify'

interface NotifyBellProps {
  /** Of the item, as on the status pages: "host/box". */
  id: string
  title: string
  /** Of the item: a project that is muted silences what belongs to it alone. */
  projects?: string[]
  /** Only on and off, for a place that is a popover itself. */
  simple?: boolean
  /** What it is not about, where that could be mixed up. */
  note?: string
}

/** Whether something sends messages. One click switches it on; when it is on, a click shows the rest: channels, mute, what was sent. */
export function NotifyBell({ id, title, projects = [], simple, note }: NotifyBellProps) {
  const [open, setOpen] = useState(false)
  const item = useStatusNotify().data?.items.find((candidate) => candidate.id === id)
  const mutes = useMutes().data
  const set = useSetStatusNotify()
  if (!item) return null

  const on = isOn(item)
  const mute = mutes?.items[id] ?? mutes?.all ?? (projects.length > 0 && projects.every((project) => mutes?.projects[project]) ? mutes?.projects[projects[0]] : undefined)
  const state: BellState = !on ? 'off' : mute ? 'muted' : 'on'
  const label = { off: 'Off: click to be told when it goes down', on: 'You are told when it goes down', muted: mute ? `Muted ${describeMute(mute)}` : '' }[state]

  const button = (
    <ActionIcon
      aria-label={`Notifications of ${title}: ${state}`}
      title={set.error?.message ?? label}
      color={set.isError ? 'red' : undefined}
      loading={set.isPending && !open}
      onClick={(event) => {
        event.stopPropagation()
        if (!on || simple) set.mutate({ ids: [id], enabled: !on })
        if (!simple) setOpen(!open)
      }}
    >
      <BellIcon state={state} />
    </ActionIcon>
  )
  if (simple) return button

  return (
    <Popover opened={open} onChange={setOpen} width={340} position="bottom-end" shadow="md" withinPortal trapFocus>
      <Popover.Target>{button}</Popover.Target>
      <Popover.Dropdown p="sm">{open && <Details item={item} title={title} note={note} />}</Popover.Dropdown>
    </Popover>
  )
}

function Details({ item, title, note }: { item: StatusNotifyItem; title: string; note?: string }) {
  const set = useSetStatusNotify()
  const { id, notify, certificateNotify, hasCertificate, neverWorked, downSince } = item
  return (
    <Stack gap="xs">
      <Text fz="sm" fw={600}>
        {title}
      </Text>
      <NotifyToggle description="When it goes down, and when it is back" value={notify} disabled={set.isPending} onChange={(value) => set.mutate({ ids: [id], notify: value })} />
      {hasCertificate && <CertificateToggle notify={notify} value={certificateNotify} disabled={set.isPending} onChange={(value) => set.mutate({ ids: [id], notify: value, part: 'certificate' })} />}
      {note && (
        <Text fz="xs" c="dimmed">
          {note}
        </Text>
      )}
      <ErrorNote error={set.error} />
      {notify?.enabled && neverWorked && (
        <Text fz="xs" c="orange">
          It has not worked since the app knows it. The first message comes when it has worked once and then goes down.
        </Text>
      )}
      {downSince && (
        <Text fz="xs" c="red">
          Down since {formatSoon(downSince)}.
        </Text>
      )}
      <Group justify="space-between">
        <Text fz="xs" c="dimmed">
          For planned work
        </Text>
        <MuteControl item={id} size="compact-xs" />
      </Group>
      <Recent id={id} />
    </Stack>
  )
}

interface CertificateToggleProps {
  /** Of the endpoint itself, which it follows as long as nothing else is chosen. */
  notify: StatusNotifyItem['notify']
  value: StatusNotifyItem['certificateNotify']
  disabled?: boolean
  onChange: (value: StatusNotifyItem['certificateNotify']) => void
}

/** The messages before a certificate ends. Null as long as it is the same as for the endpoint. */
export function CertificateToggle({ notify, value, disabled, onChange }: CertificateToggleProps) {
  const isSame = (other: StatusNotifyItem['notify']) => !!other?.enabled === !!notify?.enabled && JSON.stringify(other?.channels ?? []) === JSON.stringify(notify?.channels ?? [])
  return (
    <NotifyToggle
      label="Notify me before its certificate ends"
      description={value ? undefined : 'As above, until you change it'}
      disabled={disabled}
      value={value ?? notify}
      onChange={(next) => onChange(isSame(next) ? null : (next ?? { enabled: false }))}
    />
  )
}

function Recent({ id }: { id: string }) {
  const sent = useSentNotifications().data?.filter(({ statusItems }) => statusItems.includes(id)) ?? []
  return (
    <div>
      <Group justify="space-between" mb={4}>
        <Text fz="xs" fw={600}>
          Last messages
        </Text>
        {sent.length > 0 && (
          <Anchor component={Link} to={`/general/notifications?${new URLSearchParams({ item: id })}`} fz="xs">
            All of them
          </Anchor>
        )}
      </Group>
      {sent.length === 0 && (
        <Text fz="xs" c="dimmed">
          None yet.
        </Text>
      )}
      <Stack gap={6}>
        {sent.slice(0, 4).map(({ id: entry, time, severity, title, muted }) => (
          <div key={entry}>
            <Group gap={6}>
              <Badge size="xs" color={severities[severity].color} tt="none">
                {severities[severity].label}
              </Badge>
              {muted && (
                <Badge size="xs" color="orange" tt="none">
                  muted
                </Badge>
              )}
              <Text fz="xs" c="dimmed">
                {formatSoon(time)}
              </Text>
            </Group>
            <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
              {title}
            </Text>
          </div>
        ))}
      </Stack>
    </div>
  )
}
