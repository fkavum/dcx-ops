import { Anchor } from '@mantine/core'
import { Link, useNavigate } from 'react-router-dom'
import { isFinished, type JobInfo, type ProjectConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { formatDuration, formatTime } from '../../components/format'
import { StateBadge } from '../../components/StateBadge'
import { CancelJobButton } from './CancelJobButton'

interface JobsTableProps {
  jobs: JobInfo[]
  /** Given: adds a project column with the names from here. */
  projects?: ProjectConfig[]
  empty?: string
}

/** Job list with cancel; a row opens the job under General / Jobs. Feed it with useJobs({ project, kind }). */
export function JobsTable({ jobs, projects, empty = 'No jobs yet.' }: JobsTableProps) {
  const navigate = useNavigate()

  const columns: (Column<JobInfo> | false)[] = [
    { key: 'state', title: 'State', width: 120, render: (job) => <StateBadge state={job.state} exitCode={job.exitCode} /> },
    {
      key: 'title',
      title: 'Job',
      render: (job) => (
        <Anchor component={Link} to={`/general/jobs/${job.id}`} fz="sm" onClick={(event) => event.stopPropagation()}>
          {job.title}
        </Anchor>
      ),
    },
    { key: 'kind', title: 'Kind', width: 130, render: (job) => job.kind },
    projects !== undefined && {
      key: 'project',
      title: 'Project',
      width: 120,
      render: (job) => projects.find(({ id }) => id === job.project)?.name ?? job.project ?? '',
    },
    { key: 'created', title: 'Started', width: 190, render: (job) => formatTime(job.startedAt ?? job.createdAt) },
    { key: 'duration', title: 'Took', width: 90, align: 'right', render: (job) => formatDuration(job.startedAt, job.endedAt) },
    {
      key: 'actions',
      width: 90,
      align: 'right',
      render: (job) => !isFinished(job.state) && <CancelJobButton job={job} compact />,
    },
  ]

  return (
    <DataTable
      columns={columns.filter((column) => column !== false)}
      rows={jobs}
      rowKey={(job) => job.id}
      onRowClick={(job) => navigate(`/general/jobs/${job.id}`)}
      empty={empty}
    />
  )
}
