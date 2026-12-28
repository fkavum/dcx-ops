import { Anchor, Badge, Button, Group, Stack, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import type { AppConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { StateBadge } from '../../components/StateBadge'
import { TerminalPane } from '../../components/TerminalPane'
import { isRunning, useSetUp, type RepoInfo } from './api'

interface RepoListProps {
  config: AppConfig
  repos: RepoInfo[]
  /** Leaves out the column with the project they belong to. */
  hideProject?: boolean
  /** More buttons at the end of a line. */
  actions?: (repo: RepoInfo) => ReactNode
}

/** Repositories with their state and "Set up", and the output of the one that was opened. */
export function RepoList({ config, repos, hideProject, actions }: RepoListProps) {
  const setUp = useSetUp()
  const [opened, setOpened] = useState<{ folder: string; jobId: string }>()
  const [follow, setFollow] = useState(true)
  // Until one is chosen, the output is that of the one being set up now.
  const running = follow ? repos.find(isRunning) : undefined
  const shown = opened ?? (running && { folder: running.folder, jobId: running.jobId! })
  const nameOf = (id: string | null) => config.projects.find((project) => project.id === id)?.name ?? 'General'

  const start = (folder: string) =>
    setUp.mutate([folder], { onSuccess: ({ jobs }) => jobs[0] && setOpened({ folder, jobId: jobs[0].id }) })

  const columns: Column<RepoInfo>[] = [
    ...(hideProject
      ? []
      : [
          {
            key: 'project',
            title: 'Project',
            width: 110,
            render: (repo: RepoInfo) => (
              <span title={repo.usedBy.length > 0 ? `Also needed by ${repo.usedBy.map(nameOf).join(', ')}` : undefined}>{nameOf(repo.project)}</span>
            ),
          },
        ]),
    {
      key: 'folder',
      title: 'Folder',
      render: (repo) => (
        <>
          <Text fz="sm">{repo.folder}</Text>
          <Text c="dimmed" fz="xs" ff="monospace" style={{ overflowWrap: 'anywhere' }}>
            {repo.url}
          </Text>
        </>
      ),
    },
    {
      key: 'branch',
      title: 'Branch',
      width: 150,
      render: (repo) => (
        <>
          {repo.branch ?? 'default'}
          {repo.submodules && ' + submodules'}
          {repo.currentBranch && repo.branch && repo.currentBranch !== repo.branch && (
            <Text c="dimmed" fz="xs">
              now on {repo.currentBranch}
            </Text>
          )}
        </>
      ),
    },
    { key: 'state', title: 'On this PC', width: 210, render: (repo) => <State repo={repo} /> },
    {
      key: 'action',
      width: actions ? 260 : 150,
      align: 'right',
      render: (repo) => (
        <Group gap="xs" justify="flex-end" wrap="nowrap">
          {repo.jobId && (
            <Anchor component="button" type="button" fz="xs" onClick={() => setOpened({ folder: repo.folder, jobId: repo.jobId! })}>
              Output
            </Anchor>
          )}
          {repo.state === 'missing' && !isRunning(repo) && (
            <Button size="compact-xs" loading={setUp.isPending && setUp.variables?.[0] === repo.folder} onClick={() => start(repo.folder)}>
              {repo.jobId ? 'Try again' : 'Set up'}
            </Button>
          )}
          {actions?.(repo)}
        </Group>
      ),
    },
  ]

  return (
    <Stack gap="xs">
      <ErrorNote error={setUp.error} />
      <DataTable columns={columns} rows={repos} rowKey={(repo) => `${repo.project}/${repo.folder}`} empty="No repositories are listed in the config yet." />
      {shown && (
        <TerminalPane
          streamId={shown.jobId}
          title={`Set up ${shown.folder}`}
          height={240}
          actions={
            <Button variant="subtle" color="gray" size="compact-xs" onClick={() => { setOpened(undefined); setFollow(false) }}>
              Close
            </Button>
          }
        />
      )}
    </Stack>
  )
}

function State({ repo }: { repo: RepoInfo }) {
  if (repo.jobState && (isRunning(repo) || repo.state === 'missing')) {
    return <StateBadge state={repo.jobState} />
  }
  if (repo.state === 'blocked') {
    return (
      <Text fz="xs" c="orange">
        Left alone: {repo.problem}
      </Text>
    )
  }
  return (
    <Badge color={repo.state === 'ready' ? 'teal' : 'red'} tt="none">
      {repo.state === 'ready' ? 'found' : 'missing'}
    </Badge>
  )
}
