import { Alert, Anchor, Badge, Button, Divider, Group, Stack, Switch, Text } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { channelTypes, useChannelChanges, type ChannelRequest } from '../../api/notifications'
import type { AppConfig, NotificationChannelConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { useScrollToHash } from '../../components/useScrollToHash'
import { MuteControl } from '../notifications/MuteControl'
import { usePathReport } from './api'
import { ChannelDialog } from './ChannelDialog'
import { StatusRules } from './StatusRules'

/** Null for the secrets: the stored ones stay. */
const requestOf = (channel: NotificationChannelConfig, enabled = channel.enabled): ChannelRequest => ({
  original: channel.name,
  form: { name: channel.name, type: channel.type, enabled, botToken: null, chatId: channel.chatId, webhookUrl: null },
})

/** Where messages go to. Other pages link here with #notifications. */
export function ChannelsPanel({ config }: { config: AppConfig }) {
  const panel = useScrollToHash('notifications', usePathReport().isFetched)
  const channels = config.notifications?.channels ?? []
  const { save, remove, test } = useChannelChanges()
  const [editing, setEditing] = useState<{ channel?: NotificationChannelConfig }>()
  const [removing, setRemoving] = useState<string>()

  const columns: Column<NotificationChannelConfig>[] = [
    {
      key: 'on',
      title: 'On',
      width: 60,
      render: (channel) => (
        <Switch aria-label={`${channel.name} on or off`} checked={channel.enabled} disabled={save.isPending} onChange={(event) => save.mutate(requestOf(channel, event.currentTarget.checked))} />
      ),
    },
    { key: 'name', title: 'Name', render: ({ name }) => <Text fz="sm" fw={500}>{name}</Text> },
    { key: 'type', title: 'To', render: ({ type, chatId }) => <><Badge color="gray" tt="none">{channelTypes[type]}</Badge> {type === 'telegram' && `chat ${chatId}`}</> },
    {
      key: 'actions',
      align: 'right',
      render: (channel) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="default" loading={test.isPending && test.variables?.original === channel.name} onClick={() => test.mutate(requestOf(channel))}>
            Send test message
          </Button>
          <Button size="compact-xs" variant="default" onClick={() => setEditing({ channel })}>
            Edit
          </Button>
          <Button size="compact-xs" variant="default" c="red" onClick={() => setRemoving(channel.name)}>
            Remove
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <div ref={panel}>
      <Panel
        flush
        title="Notifications"
        hint="Messages to your phone or chat when something happens"
        actions={
          <>
            <MuteControl />
            <Button onClick={() => setEditing({})}>Add a channel</Button>
          </>
        }
      >
        <DataTable columns={columns} rows={channels} rowKey={({ name }) => name} empty="No channel yet. Add Telegram or Discord; both take a minute." />
        <Stack gap="xs" p="sm" pt="xs">
          <ErrorNote error={save.error ?? test.error} />
          {test.data && !test.isPending && (
            <Alert color={test.data.ok ? 'teal' : 'red'} py="xs" role="status">
              {test.variables?.original}: {test.data.message}
            </Alert>
          )}
          <Text c="dimmed" fz="xs">
            What was sent is on{' '}
            <Anchor component={Link} to="/general/notifications" inherit>
              Notifications
            </Anchor>
            .
          </Text>
          <Divider />
          <StatusRules stored={config.notifications?.status} />
        </Stack>
      </Panel>
      {editing && <ChannelDialog channel={editing.channel} onClose={() => setEditing(undefined)} />}
      <ConfirmDialog opened={!!removing} title="Remove a channel" confirmLabel="Remove" danger onConfirm={() => remove.mutateAsync(removing!)} onClose={() => setRemoving(undefined)}>
        "{removing}" and its token go out of the config. A copy of the config is kept in the folder "backups".
      </ConfirmDialog>
    </div>
  )
}
