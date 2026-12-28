import { Button, Code, List, Stack, Text } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { api } from '../../api/client'
import { DataTable, type Column } from '../../components/DataTable'
import { formatTime } from '../../components/format'
import { Panel } from '../../components/Panel'

// Twin of ConversionReport in Core/Config/ConfigConversion.cs.

interface ConvertedProject {
  id: string
  environments: number
  environmentsAdded: string[]
  services: number
  logSources: number
  endpoints: number
  scripts: number
  arguments: number
  repos: number
  databases: number
  notes: string[]
}

interface ConversionReport {
  at: string
  /** Folder with the files as they were. */
  backup: string | null
  projects: ConvertedProject[]
  notes: string[]
}

const count = (key: 'services' | 'logSources' | 'endpoints' | 'scripts' | 'arguments' | 'repos' | 'databases', title: string): Column<ConvertedProject> => ({ key, title, align: 'right', render: (project) => project[key] })

const columns: Column<ConvertedProject>[] = [
  { key: 'id', title: 'Project', render: ({ id }) => id },
  {
    key: 'environments',
    title: 'Environments',
    render: ({ environments, environmentsAdded }) => `${environments}${environmentsAdded.length > 0 ? ` (new: ${environmentsAdded.join(', ')})` : ''}`,
  },
  count('services', 'Services'),
  count('logSources', 'Logs'),
  count('endpoints', 'Endpoints'),
  count('scripts', 'Scripts'),
  count('arguments', 'Arguments'),
  count('repos', 'Repositories'),
  count('databases', 'Databases'),
]

/** What was made of a config of an earlier version. Nothing when that never happened. */
export function ConversionPanel() {
  const [open, setOpen] = useState(false)
  // An empty answer when there was none, which a query may not return.
  const { data: report } = useQuery({ queryKey: ['config', 'conversion'], queryFn: async () => (await api.get<ConversionReport | undefined>('/config/conversion')) ?? null })
  if (!report) return null

  const notes = [...report.notes, ...report.projects.flatMap(({ id, notes }) => notes.map((note) => `${id}: ${note}`))]
  return (
    <Panel
      title="Converted from an earlier version"
      hint={`${formatTime(report.at)} · ${report.projects.length} projects`}
      actions={
        <Button variant="default" aria-expanded={open} onClick={() => setOpen(!open)}>
          {open ? 'Hide the report' : 'Show the report'}
        </Button>
      }
    >
      <Stack gap="xs">
        <Text fz="sm">
          Each project got a file of its own, with environments and ways to start.
          {report.backup && (
            <>
              {' '}
              The files as they were are kept in <Code style={{ overflowWrap: 'anywhere' }}>{report.backup}</Code>.
            </>
          )}
        </Text>
        {open && (
          <>
            <DataTable columns={columns} rows={report.projects} rowKey={({ id }) => id} />
            {notes.length > 0 && (
              <List fz="sm">
                {notes.map((note) => (
                  <List.Item key={note}>{note}</List.Item>
                ))}
              </List>
            )}
          </>
        )}
      </Stack>
    </Panel>
  )
}
