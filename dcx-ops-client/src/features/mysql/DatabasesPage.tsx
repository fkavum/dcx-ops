import { Anchor, Button, Text } from '@mantine/core'
import { useEffect, useState } from 'react'
import { Link, Route, Routes, useNavigate, useParams } from 'react-router-dom'
import { useJob, useJobs } from '../../api/hooks'
import { isFinished, type AppConfig, type JobInfo, type ProjectConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { JobsTable } from '../jobs/JobsTable'
import { JobView } from '../jobs/JobView'
import { useDumps, useRefreshMysql, useTargets, type Dump, type TargetInfo } from './api'
import { DumpDialog } from './DumpDialog'
import { DumpsPanel } from './DumpsPanel'
import { RestoreDialog } from './RestoreDialog'
import { TargetsPanel } from './TargetsPanel'
import { ComparePage } from './viewer/ComparePage'
import { JobLinks } from './viewer/JobLinks'
import { ViewerPage } from './viewer/ViewerPage'

interface DatabasesPageProps {
  config: AppConfig
  /** Missing in the general tab, which shows everything. */
  project?: ProjectConfig
}

export default function DatabasesPage(props: DatabasesPageProps) {
  const base = props.project ? `/projects/${props.project.id}/databases` : '/general/databases'
  return (
    <Routes>
      <Route index element={<Overview {...props} base={base} />} />
      <Route path="jobs/:jobId" element={<JobPage base={base} />} />
      <Route path="browse/:target" element={<ViewerPage base={base} />} />
      <Route path="compare" element={<ComparePage base={base} projectId={props.project?.id} />} />
    </Routes>
  )
}

const jobKinds = ['mysql-dump', 'mysql-restore', 'mysql-restore-test', 'mysql-cleanup', 's3-upload', 's3-download']

function Overview({ config, project, base }: DatabasesPageProps & { base: string }) {
  const navigate = useNavigate()
  const targets = useTargets()
  const all = useDumps()
  const refresh = useRefreshMysql()
  const jobs = useJobs({ project: project?.id })
  const [dumping, setDumping] = useState<TargetInfo>()
  const [restoring, setRestoring] = useState<{ dump?: Dump; target?: TargetInfo; tryAnyway?: boolean }>()

  const shown = (targets.data ?? []).filter((target) => !project || target.projects.includes(project.id))
  const showJob = (job: JobInfo) => navigate(`${base}/jobs/${job.id}`)

  return (
    <Page
      title="Databases"
      actions={
        <Button variant="default" loading={all.isFetching || targets.isFetching} onClick={refresh}>
          Refresh
        </Button>
      }
    >
      <ErrorNote error={targets.error} />
      <TargetsPanel
        config={config}
        project={project}
        base={base}
        targets={shown}
        onDump={setDumping}
        onRestore={(target, tryAnyway) => setRestoring({ target, tryAnyway })}
      />
      <DumpsPanel
        all={all}
        base={base}
        targets={targets.data ?? []}
        shown={project && shown}
        onRestore={(dump) => setRestoring({ dump })}
        onStarted={showJob}
        onDeleted={refresh}
      />
      <Panel flush title="Recent work" actions={<Anchor component={Link} to="/general/jobs" fz="xs">All jobs</Anchor>}>
        <JobsTable
          jobs={(jobs.data ?? []).filter((job) => jobKinds.includes(job.kind)).slice(0, 8)}
          projects={project ? undefined : config.projects}
          empty="No dump or restore yet."
        />
      </Panel>

      {dumping && <DumpDialog target={dumping} base={base} bucket={all.bucket} onStarted={showJob} onClose={() => setDumping(undefined)} />}
      {restoring && (
        <RestoreDialog
          dump={restoring.dump}
          target={restoring.target}
          dumps={all.dumps}
          targets={targets.data ?? []}
          projectId={project?.id}
          base={base}
          tryAnyway={restoring.tryAnyway}
          onStarted={showJob}
          onClose={() => setRestoring(undefined)}
        />
      )}
    </Page>
  )
}

function JobPage({ base }: { base: string }) {
  const { jobId = '' } = useParams()
  const job = useJob(jobId)
  const refresh = useRefreshMysql()
  const finished = !!job.data && isFinished(job.data.state)
  useEffect(() => {
    if (finished) void refresh()
    // eslint-disable-next-line react-hooks/exhaustive-deps -- refresh is a new function on every render
  }, [finished])

  return (
    <Page
      fill
      title={
        <Anchor component={Link} to={base} inherit>
          Databases
        </Anchor>
      }
      actions={
        finished && (
          <>
            <Button variant="default" component={Link} to={base}>
              Back
            </Button>
            <JobLinks job={job.data} base={base} />
          </>
        )
      }
    >
      {job.data?.error && (
        <Text c="red" fz="sm" role="alert">
          {job.data.error}
        </Text>
      )}
      <JobView key={jobId} jobId={jobId} />
    </Page>
  )
}
