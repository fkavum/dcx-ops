import { Anchor, Badge, Button, Code, List, Stack, Text } from '@mantine/core'
import { Link, Route, Routes } from 'react-router-dom'
import { useConfig, useSystemInfo, useTools } from '../../api/hooks'
import type { ToolInfo } from '../../api/types'
import type { GeneralSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { ReposPanel } from '../repos/ReposPanel'
import { ImportPage } from '../transfer/ImportPage'
import { TransferPanel } from '../transfer/TransferPanel'
import { ChannelsPanel } from './ChannelsPanel'
import { ConversionPanel } from './ConversionPanel'
import { JobHistoryPanel } from './JobHistoryPanel'
import { ProjectsRootPanel } from './ProjectsRootPanel'
import { S3Panel } from './S3Panel'

const toolColumns: Column<ToolInfo>[] = [
  { key: 'name', title: 'Tool', width: 120, render: (tool) => <Code>{tool.name}</Code> },
  {
    key: 'found',
    title: 'Status',
    width: 90,
    render: (tool) => <Badge color={tool.found ? 'teal' : 'red'} tt="none">{tool.found ? 'found' : 'missing'}</Badge>,
  },
  {
    key: 'where',
    title: 'Version and path',
    render: (tool) =>
      tool.found ? (
        <>
          {tool.version}
          <Text c="dimmed" fz="xs" ff="monospace">
            {tool.path}
          </Text>
        </>
      ) : (
        tool.installHint
      ),
  },
  { key: 'purpose', title: 'Used for', render: (tool) => tool.purpose },
]

export default function SettingsPage({ config }: GeneralSectionProps) {
  return (
    <Routes>
      <Route path="import" element={<ImportPage config={config} />} />
      <Route path="*" element={<Settings config={config} />} />
    </Routes>
  )
}

function Settings({ config }: GeneralSectionProps) {
  const response = useConfig()
  const tools = useTools()
  const info = useSystemInfo()
  const warnings = response.data?.warnings ?? []

  return (
    <Page title="Settings">
      <Panel
        title="Config"
        hint={response.data?.path}
        actions={
          <Button variant="default" loading={response.isFetching} onClick={() => response.refetch()}>
            Reload
          </Button>
        }
      >
        <Stack gap="xs">
          <Text fz="sm">
            {config.hosts.length} hosts, {config.projects.length} projects, {config.mysqlTargets.length} databases,{' '}
            {config.s3 ? `S3 bucket ${config.s3.bucket}` : 'no S3 storage'}. The projects root, S3 and notifications are set below, hosts and keys on{' '}
            <Anchor component={Link} to="/general/hosts" inherit>
              Hosts / SSH
            </Anchor>
            , projects on{' '}
            <Anchor component={Link} to="/general/projects" inherit>
              Projects
            </Anchor>
            . Each project has a file of its own, in the folder "projects" next to this one or in its repository. Changes in the files are picked up
            without a restart. Before the page changes one, a copy goes to the folder "backups".
          </Text>
          {warnings.length > 0 && (
            <div>
              <Text fz="sm" fw={600} c="orange">
                {warnings.length} to look at
              </Text>
              <List fz="sm">
                {warnings.map((warning) => (
                  <List.Item key={warning}>{warning}</List.Item>
                ))}
              </List>
            </div>
          )}
        </Stack>
      </Panel>

      <ConversionPanel />
      <TransferPanel />
      <ProjectsRootPanel config={config} />
      <ReposPanel config={config} />
      <S3Panel config={config} />
      <ChannelsPanel config={config} />
      <JobHistoryPanel />

      <Panel
        flush
        title="Tools"
        hint="Programs on this PC that the app uses"
        actions={
          <Button variant="default" loading={tools.isFetching} onClick={() => tools.refetch()}>
            Check again
          </Button>
        }
      >
        <ErrorNote error={tools.error} />
        <DataTable columns={toolColumns} rows={tools.data ?? []} rowKey={(tool) => tool.name} empty="Checking…" />
      </Panel>

      <Text c="dimmed" fz="xs">
        {info.data && `${info.data.os} · data in ${info.data.dataDir}`}
      </Text>
    </Page>
  )
}
