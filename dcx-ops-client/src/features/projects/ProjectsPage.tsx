import { Alert, Anchor, Badge, Button, Group, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, Route, Routes, useLocation } from 'react-router-dom'
import { useProjects, type ProjectListEntry } from '../../api/projects'
import type { GeneralSectionProps } from '../../app/sections'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { MoveButtons } from '../../components/MoveButtons'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { AdoptProject } from './AdoptProject'
import { useCatalogChanges } from './api'
import { GettingStarted } from './GettingStarted'
import { NewProject } from './NewProject'
import { RemoveProjectDialog } from './RemoveProjectDialog'

export default function ProjectsPage({ config }: GeneralSectionProps) {
  return (
    <Routes>
      <Route path="new" element={<NewProject config={config} />} />
      <Route path="adopt" element={<AdoptProject config={config} />} />
      <Route path="*" element={<ProjectList config={config} />} />
    </Routes>
  )
}

const states = { ok: undefined, copy: 'uses the copy here', missing: 'file is missing', invalid: 'cannot be read' }

function ProjectList({ config }: GeneralSectionProps) {
  const projects = useProjects()
  const { sort } = useCatalogChanges()
  const [removing, setRemoving] = useState<ProjectListEntry>()
  const { state } = useLocation()
  const removed = (state as { removed?: string } | null)?.removed
  const rows = projects.data ?? []
  const keys = rows.map(({ id }) => id)

  const columns: Column<ProjectListEntry>[] = [
    { key: 'move', width: 60, render: ({ id }) => <MoveButtons keys={keys} item={id} disabled={sort.isPending} onSort={(order) => sort.mutate(order)} /> },
    {
      key: 'name',
      title: 'Project',
      render: ({ id, name, description, counts }) => (
        <>
          {counts ? (
            <Anchor component={Link} to={`/projects/${id}/services`} fz="sm" fw={500}>
              {name}
            </Anchor>
          ) : (
            <Text fz="sm" fw={500}>
              {name}
            </Text>
          )}
          <Text c="dimmed" fz="xs">
            {description ?? id}
          </Text>
        </>
      ),
    },
    {
      key: 'counts',
      title: 'What it has',
      render: ({ counts, file }) =>
        counts ? (
          <Text fz="xs">
            {counts.services} services, {counts.environments} environments, {counts.logSources} logs, {counts.scripts} scripts
          </Text>
        ) : (
          <Text fz="xs" c="red" style={{ overflowWrap: 'anywhere' }}>
            {file.error ?? `There is no file ${file.path}`}. Correct the file by hand, or remove the project here.
          </Text>
        ),
    },
    {
      key: 'file',
      title: 'Settings kept in',
      render: ({ file }) => (
        <span title={file.path}>
          {file.location === 'config' ? 'config folder' : file.file}{' '}
          {states[file.state] && (
            <Badge color={file.state === 'copy' ? 'yellow' : 'red'} tt="none">
              {states[file.state]}
            </Badge>
          )}
        </span>
      ),
    },
    {
      key: 'actions',
      align: 'right',
      width: 220,
      render: (entry) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          {entry.problems > 0 && (
            <Badge color="orange" tt="none" title="Listed on General / Settings">
              {entry.problems} to look at
            </Badge>
          )}
          {entry.counts && (
            <Button component={Link} to={`/projects/${entry.id}/settings`} size="compact-xs" variant="subtle" aria-label={`Settings of ${entry.name}`}>
              Settings
            </Button>
          )}
          <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${entry.name}`} onClick={() => setRemoving(entry)}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <Page
      title="Projects"
      actions={
        <>
          <Button component={Link} to="/general/projects/adopt" variant="default">
            Adopt an existing definition file…
          </Button>
          <Button component={Link} to="/general/projects/new">
            Add project
          </Button>
        </>
      }
    >
      {removed && (
        <Alert color="teal" py="xs" role="status">
          {removed} was removed from DCX Ops. Its folders, repositories and data are where they were.
        </Alert>
      )}
      <GettingStarted config={config} />
      <ErrorNote error={projects.error ?? sort.error} />
      {(rows.length > 0 || projects.isLoading) && (
        <Panel flush title="All projects" hint="In the order of the tabs">
          <DataTable columns={columns} rows={rows} rowKey={({ id }) => id} empty="Loading…" />
        </Panel>
      )}
      {removing && <RemoveProjectDialog id={removing.id} name={removing.name} file={removing.file} onClose={() => setRemoving(undefined)} />}
    </Page>
  )
}
