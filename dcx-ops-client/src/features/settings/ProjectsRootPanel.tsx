import { Anchor, Button, Code, Group, List, Stack, Text } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Link, useLocation } from 'react-router-dom'
import type { AppConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { Panel } from '../../components/Panel'
import { isRunning, reposOf, toSetUp, useRepos, useSetUp, type RepoInfo } from '../repos/api'
import { previewPaths, usePathReport, useSetProjectsRoot, type PathEntry, type PathReport } from './api'

/** The one path that differs between PCs, and what is found under it. Other pages link here with #projects-root. */
export function ProjectsRootPanel({ config }: { config: AppConfig }) {
  const current = usePathReport()
  const [root, setRoot] = useState(config.projectsRoot)
  const preview = useMutation({ mutationFn: previewPaths })
  const save = useSetProjectsRoot()
  const changed = root.trim() !== config.projectsRoot
  const report = preview.data ?? current.data
  const panel = useRef<HTMLDivElement>(null)
  const { hash } = useLocation()
  useEffect(() => {
    if (hash === '#projects-root') panel.current?.scrollIntoView()
  }, [hash])

  return (
    <div ref={panel}>
      <Panel title="Projects root" hint="The only path to change when the projects folder moves, or on another PC">
        <Stack gap="sm">
          <form
            onSubmit={(event) => {
              event.preventDefault()
              save.mutate(root, { onSuccess: () => preview.reset() })
            }}
          >
            <Stack gap="xs">
              <FolderField
                label="Folder that holds all projects"
                description="The paths of projects, scripts and logs in the config are relative to it"
                value={root}
                onChange={(path) => {
                  setRoot(path)
                  preview.reset()
                  save.reset()
                }}
              />
              <Group gap="xs">
                <Button type="submit" disabled={!changed} loading={save.isPending}>
                  Save
                </Button>
                <Button variant="default" disabled={!root.trim()} loading={preview.isPending} onClick={() => preview.mutate(root)}>
                  {changed ? 'Check without saving' : 'Check again'}
                </Button>
                {save.isSuccess && !changed && (
                  <Text fz="sm" c="teal" role="status">
                    Saved.{' '}
                    {config.projects.length === 0 && (
                      <Anchor component={Link} to="/general/projects/new" inherit>
                        Next: add a project
                      </Anchor>
                    )}
                  </Text>
                )}
              </Group>
            </Stack>
          </form>
          <ErrorNote error={save.error ?? preview.error ?? current.error} />
          {/* Another root that is only looked at has no repositories to set up yet. */}
          {report && <Report report={report} config={config} canSetUp={!changed} />}
        </Stack>
      </Panel>
    </div>
  )
}

interface Row {
  id: string
  name: string
  root?: PathEntry
  scripts: PathEntry[]
  logs: PathEntry[]
  repos: RepoInfo[]
}

function Report({ report, config, canSetUp }: { report: PathReport; config: AppConfig; canSetUp: boolean }) {
  const repos = useRepos().data?.repos ?? []
  const setUp = useSetUp()
  if (report.problem && report.entries.length === 0) {
    return (
      <Text fz="sm" c="red" role="alert">
        {report.problem}
      </Text>
    )
  }

  const count = (state: PathEntry['state']) => report.entries.filter((entry) => entry.state === state).length
  const missing = report.entries.filter((entry) => entry.state === 'missing')
  // Of a project whose folder is missing, that is all there is to say.
  const gone = new Set(missing.filter((entry) => entry.kind === 'root').map((entry) => entry.project))
  const listed = missing.filter((entry) => entry.kind === 'root' || !gone.has(entry.project))
  const rows: Row[] = [{ id: '', name: 'General' }, ...config.projects].map(({ id, name }) => {
    const own = report.entries.filter((entry) => (entry.project ?? '') === id)
    return {
      id,
      name,
      root: own.find((entry) => entry.kind === 'root'),
      scripts: own.filter((entry) => entry.kind === 'script'),
      logs: own.filter((entry) => entry.kind === 'log'),
      repos: reposOf(repos, id),
    }
  })
  const columns: Column<Row>[] = [
    { key: 'name', title: 'Project', width: 130, render: (row) => row.name },
    {
      key: 'folder',
      title: 'Folder',
      render: (row) => (
        <Text fz="xs" ff="monospace" c={row.root?.state === 'missing' ? 'red' : undefined}>
          {row.root?.path}
          {row.root?.state === 'missing' && ' (missing)'}
        </Text>
      ),
    },
    ...(canSetUp
      ? [
          {
            key: 'repos',
            title: 'Repositories',
            width: 190,
            render: (row: Row) => (
              <Repositories repos={row.repos} isStarting={setUp.isPending} onSetUp={(folders) => setUp.mutate(folders)} />
            ),
          },
        ]
      : []),
    { key: 'scripts', title: 'Scripts', width: 140, render: (row) => <Count entries={row.scripts} /> },
    { key: 'logs', title: 'Log folders', width: 140, render: (row) => <Count entries={row.logs} /> },
  ]

  return (
    <Stack gap="xs">
      <Text fz="sm">
        Under <Code>{report.projectsRoot}</Code>: {count('found')} found,{' '}
        <Text span inherit c={missing.length > 0 ? 'red' : undefined}>
          {missing.length} missing
        </Text>
        , {count('remote')} on other hosts (not checked).
        {report.problem && ` ${report.problem}`}
      </Text>
      <DataTable columns={columns} rows={rows} rowKey={(row) => row.id} />
      <ErrorNote error={setUp.error} />
      {listed.length > 0 && (
        <List fz="sm">
          {listed.map((entry) => (
            <List.Item key={`${entry.project}/${entry.kind}/${entry.name}`}>
              {config.projects.find(({ id }) => id === entry.project)?.name ?? 'General'}, {kindNames[entry.kind]} {entry.name}:{' '}
              {entry.problem ?? <Code>{entry.path}</Code>}
              {entry.kind === 'log' && ' (often created only when the service first runs)'}
            </List.Item>
          ))}
        </List>
      )}
    </Stack>
  )
}

const kindNames: Record<PathEntry['kind'], string> = {
  root: 'folder of',
  script: 'script',
  workingDirectory: 'working directory of',
  log: 'log folder of',
}

/** Of the project itself and the shared ones it needs. */
function Repositories({ repos, isStarting, onSetUp }: { repos: RepoInfo[]; isStarting: boolean; onSetUp: (folders: string[]) => void }) {
  if (repos.length === 0) {
    return <Text c="dimmed" fz="sm">none listed</Text>
  }
  const missing = toSetUp(repos)
  const found = repos.filter((repo) => repo.state === 'ready').length
  return (
    <Group gap="xs" wrap="nowrap">
      <Text fz="sm" c={found < repos.length ? 'red' : undefined}>
        {found} of {repos.length} found
      </Text>
      {missing.length > 0 && (
        <Button size="compact-xs" loading={isStarting} title={missing.map((repo) => repo.folder).join(', ')} onClick={() => onSetUp(missing.map((repo) => repo.folder))}>
          Set up
        </Button>
      )}
      {repos.some(isRunning) && <Text fz="xs" c="dimmed">setting up…</Text>}
    </Group>
  )
}

function Count({ entries }: { entries: PathEntry[] }) {
  const checked = entries.filter((entry) => entry.state !== 'remote')
  const found = checked.filter((entry) => entry.state === 'found').length
  const remote = entries.length - checked.length
  if (entries.length === 0) {
    return <Text c="dimmed" fz="sm">none</Text>
  }
  return (
    <Text fz="sm" c={found < checked.length ? 'red' : undefined}>
      {checked.length > 0 && `${found} of ${checked.length} found`}
      {remote > 0 && `${checked.length > 0 ? ', ' : ''}${remote} remote`}
    </Text>
  )
}
