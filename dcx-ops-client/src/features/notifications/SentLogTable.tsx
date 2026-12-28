import { Anchor, Badge, Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { channelTypes, useSendAgain, useSentNotifications, type NotificationDelivery, type NotificationEntry } from '../../api/notifications'
import type { AppConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { formatTime } from '../../components/format'
import { linkToStatusItem, nameOfStatusItem } from '../status/notify'
import { severities } from './severities'

const deliveryColors: Record<NotificationDelivery['state'], string> = { queued: 'blue', sent: 'teal', failed: 'red' }

interface SentLogTableProps {
  config: AppConfig
  /** Only some of them, e.g. those of one project or item. */
  filter?: (entry: NotificationEntry) => boolean
  empty?: string
}

/** What was sent, to whom, and whether it arrived. */
export function SentLogTable({ config, filter, empty = 'Nothing was sent yet.' }: SentLogTableProps) {
  const sent = useSentNotifications()
  const again = useSendAgain()
  const [opened, setOpened] = useState<string>()
  const projectName = (id: string) => config.projects.find((project) => project.id === id)?.name ?? id

  const columns: Column<NotificationEntry>[] = [
    {
      key: 'time',
      title: 'Time',
      width: 165,
      render: ({ time }) => (
        <Text fz="xs" c="dimmed">
          {formatTime(time)}
        </Text>
      ),
    },
    {
      key: 'severity',
      title: 'Kind',
      width: 100,
      render: ({ severity }) => (
        <Badge color={severities[severity].color} tt="none">
          {severities[severity].label}
        </Badge>
      ),
    },
    {
      key: 'title',
      title: 'Message',
      render: (entry) => {
        const about = [entry.project && projectName(entry.project), entry.environment, entry.item].filter(Boolean).join(' · ')
        return (
          <>
            <Text fz="sm" fw={500} style={{ overflowWrap: 'anywhere' }}>
              {entry.title}
            </Text>
            <Group gap="xs">
              {about && (
                <Text fz="xs" c="dimmed">
                  {about}
                </Text>
              )}
              {entry.lines.length > 0 && (
                <Anchor component="button" type="button" fz="xs" aria-expanded={opened === entry.id} onClick={() => setOpened(opened === entry.id ? undefined : entry.id)}>
                  {opened === entry.id ? 'Hide text' : 'Show text'}
                </Anchor>
              )}
              {entry.statusItems.slice(0, 4).map((id) => (
                <Anchor key={id} component={Link} to={linkToStatusItem(id)} fz="xs" title="Show it on the Status page">
                  {nameOfStatusItem(id)}
                </Anchor>
              ))}
              {entry.page && entry.statusItems.length === 0 && (
                <Anchor component={Link} to={entry.page} fz="xs">
                  Open
                </Anchor>
              )}
              {entry.repeats > 0 && (
                <Text fz="xs" c="dimmed" title="The same again shortly after is not sent">
                  came {entry.repeats} more {entry.repeats === 1 ? 'time' : 'times'}
                </Text>
              )}
            </Group>
            {opened === entry.id && (
              <Text fz="xs" mt={4} style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
                {entry.lines.join('\n')}
              </Text>
            )}
          </>
        )
      },
    },
    {
      key: 'delivery',
      title: 'Sent to',
      width: '34%',
      render: ({ muted, note, deliveries }) =>
        muted ? (
          <Badge color="orange" tt="none">
            {{ all: 'muted', project: 'project muted', item: 'item muted' }[muted]}
          </Badge>
        ) : deliveries.length === 0 ? (
          <Text fz="xs" c="orange">
            {note}
          </Text>
        ) : (
          deliveries.map(({ channel, type, state, error, attempts }) => (
            <div key={channel}>
              <Badge color={deliveryColors[state]} tt="none" title={channelTypes[type]}>
                {channel}: {state === 'queued' ? 'on its way' : state}
              </Badge>
              {error && (
                <Text fz="xs" c={state === 'failed' ? 'red' : 'dimmed'} style={{ overflowWrap: 'anywhere' }}>
                  {error}
                  {state === 'queued' && ` Tried ${attempts} ${attempts === 1 ? 'time' : 'times'}, goes on.`}
                </Text>
              )}
            </div>
          ))
        ),
    },
    {
      key: 'again',
      width: 100,
      align: 'right',
      render: ({ id, deliveries }) =>
        (deliveries.length === 0 || deliveries.some(({ state }) => state === 'failed')) && (
          <Button size="compact-xs" variant="default" loading={again.isPending && again.variables === id} onClick={() => again.mutate(id)}>
            {deliveries.length === 0 ? 'Send' : 'Send again'}
          </Button>
        ),
    },
  ]

  return (
    <>
      <ErrorNote error={sent.error ?? again.error} />
      <DataTable columns={columns} rows={(sent.data ?? []).filter((entry) => filter?.(entry) ?? true)} rowKey={({ id }) => id} empty={sent.isPending ? 'Loading…' : empty} />
    </>
  )
}
