import { Anchor, Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, Route, Routes, useParams } from 'react-router-dom'
import type { AppConfig } from '../../api/types'
import type { GeneralSectionProps } from '../../app/sections'
import { Page } from '../../components/Page'
import { nameWithLabel } from '../ssh/names'
import { scriptHostOf } from './api'
import { RemoteRunView } from './RemoteRunView'
import { SessionsPanel } from './SessionsPanel'

export default function RemoteRunsPage({ config }: GeneralSectionProps) {
  return (
    <Routes>
      <Route index element={<HostList config={config} />} />
      <Route path=":host/:session" element={<RunDetail />} />
    </Routes>
  )
}

function HostList({ config }: GeneralSectionProps) {
  // Only hosts that scripts are set up for are asked without being told to.
  const [added, setAdded] = useState<string[]>([])
  const shown = [...new Set([...screenHosts(config), ...added])]
  const more = config.hosts.filter(({ kind, name }) => kind === 'remote' && !shown.includes(name))

  return (
    <Page title="Remote runs">
      {shown.length === 0 && (
        <Text c="dimmed" fz="sm">
          No script in the config uses the runner "screen".
        </Text>
      )}
      {shown.map((host) => (
        <SessionsPanel key={host} config={config} host={host} />
      ))}
      {more.length > 0 && (
        <Group gap="xs">
          <Text c="dimmed" fz="sm">
            Also look on
          </Text>
          {more.map((host) => (
            <Button key={host.name} variant="default" onClick={() => setAdded([...added, host.name])}>
              {nameWithLabel(host)}
            </Button>
          ))}
        </Group>
      )}
    </Page>
  )
}

function screenHosts(config: AppConfig): string[] {
  return [{ id: null, scripts: config.general.scripts }, ...config.projects].flatMap(({ id, scripts }) =>
    scripts.filter(({ runner }) => runner === 'screen').map((script) => scriptHostOf(config, id, script)),
  )
}

function RunDetail() {
  const { host = '-', session = '' } = useParams()
  return (
    <Page
      fill
      title={
        <Anchor component={Link} to="/general/remote-runs" inherit>
          Remote runs
        </Anchor>
      }
    >
      <RemoteRunView key={`${host}/${session}`} host={host === '-' ? '' : host} session={session} />
    </Page>
  )
}
