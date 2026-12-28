import { Alert, Anchor, Button, Group, Text } from '@mantine/core'
import { Link, useSearchParams } from 'react-router-dom'
import { useMutes } from '../../api/notifications'
import type { GeneralSectionProps } from '../../app/sections'
import { DataTable } from '../../components/DataTable'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { linkToStatusItem, nameOfStatusItem } from '../status/notify'
import { describeMute } from './mute'
import { MuteControl } from './MuteControl'
import { SentLogTable } from './SentLogTable'

/** Who is muted, and what was sent. The channels are on General / Settings. */
export default function NotificationsPage({ config }: GeneralSectionProps) {
  const mutes = useMutes().data
  const [params, setParams] = useSearchParams()
  const item = params.get('item') // from the bell of something on the Status pages
  const mutedItems = Object.entries(mutes?.items ?? {})
  const channels = config.notifications?.channels ?? []
  const on = channels.filter(({ enabled }) => enabled)

  return (
    <Page title="Notifications" actions={<MuteControl />}>
      {mutes?.all && (
        <Alert color="orange" py="xs" title={`Everything is muted ${describeMute(mutes.all)}`}>
          No message is sent. What would have been is in the list below, as muted.
        </Alert>
      )}
      <Text fz="sm">
        {channels.length === 0 ? 'No channel is set up yet, so nothing can be sent. ' : `Sent to ${on.length === 0 ? 'nobody: every channel is off' : on.map(({ name }) => name).join(', ')}. `}
        <Anchor component={Link} to="/general/settings#notifications" inherit>
          {channels.length === 0 ? 'Set up Telegram or Discord' : 'Channels'}
        </Anchor>
      </Text>
      {config.projects.length > 0 && (
        <Panel flush title="Projects" hint="A muted project sends nothing; the others do">
          <DataTable
            columns={[
              { key: 'name', render: ({ id, name }) => <Anchor component={Link} to={`/projects/${id}/status`} fz="sm">{name}</Anchor> },
              { key: 'mute', align: 'right', render: ({ id }) => <MuteControl project={id} /> },
            ]}
            rows={config.projects}
            rowKey={({ id }) => id}
          />
        </Panel>
      )}
      {mutedItems.length > 0 && (
        <Panel flush title="Muted items" hint="Of the Status pages, muted on their own">
          <DataTable
            columns={[
              { key: 'name', render: ([id]) => <Anchor component={Link} to={linkToStatusItem(id)} fz="sm">{nameOfStatusItem(id)}</Anchor> },
              { key: 'mute', align: 'right', render: ([id]) => <MuteControl item={id} /> },
            ]}
            rows={mutedItems}
            rowKey={([id]) => id}
          />
        </Panel>
      )}
      <Panel flush title="Sent messages" hint="The newest 200. Passwords, keys and tokens of the config are masked in them">
        {item && (
          <Group px="sm" py={6} gap="xs">
            <Text fz="sm">Only about {nameOfStatusItem(item)}</Text>
            <Button size="compact-xs" variant="default" onClick={() => setParams({}, { replace: true })}>
              Show all
            </Button>
          </Group>
        )}
        <SentLogTable config={config} filter={item ? ({ statusItems }) => statusItems.includes(item) : undefined} empty={item ? 'Nothing was sent about it yet.' : undefined} />
      </Panel>
    </Page>
  )
}
