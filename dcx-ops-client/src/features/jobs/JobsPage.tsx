import { Anchor, Button, Select, SegmentedControl } from '@mantine/core'
import { useState } from 'react'
import { Link, Route, Routes, useNavigate, useParams } from 'react-router-dom'
import { api } from '../../api/client'
import { useJob, useJobs, useRefreshJobs, useSystemInfo } from '../../api/hooks'
import type { JobInfo } from '../../api/types'
import type { GeneralSectionProps } from '../../app/sections'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { JobLinks } from '../mysql/viewer/JobLinks'
import { JobsTable } from './JobsTable'
import { JobView } from './JobView'

export default function JobsPage({ config }: GeneralSectionProps) {
  return (
    <Routes>
      <Route index element={<JobList config={config} />} />
      <Route path=":jobId" element={<JobDetail />} />
    </Routes>
  )
}

function JobList({ config }: GeneralSectionProps) {
  const [show, setShow] = useState('all')
  const [project, setProject] = useState<string | null>(null)
  const jobs = useJobs({ project: project ?? undefined, active: show === 'all' ? undefined : show === 'active' })

  return (
    <Page
      title="Jobs"
      actions={
        <>
          <SelfTestButton />
          <Select
            aria-label="Project"
            placeholder="All projects"
            clearable
            w={150}
            data={config.projects.map(({ id, name }) => ({ value: id, label: name }))}
            value={project}
            onChange={setProject}
          />
          <SegmentedControl
            size="xs"
            value={show}
            onChange={setShow}
            data={[
              { value: 'all', label: 'All' },
              { value: 'active', label: 'Running' },
              { value: 'finished', label: 'Finished' },
            ]}
          />
        </>
      }
    >
      <ErrorNote error={jobs.error} />
      <Panel flush>
        <JobsTable jobs={jobs.data ?? []} projects={config.projects} />
      </Panel>
    </Page>
  )
}

function JobDetail() {
  const { jobId = '' } = useParams()
  const job = useJob(jobId)
  return (
    <Page
      fill
      actions={<JobLinks job={job.data} base="/general/databases" />}
      title={
        <Anchor component={Link} to="/general/jobs" inherit>
          Jobs
        </Anchor>
      }
    >
      <JobView key={jobId} jobId={jobId} />
    </Page>
  )
}

/** Only in development mode: starts a harmless job that counts seconds. */
function SelfTestButton() {
  const info = useSystemInfo()
  const refresh = useRefreshJobs()
  const navigate = useNavigate()
  const [error, setError] = useState<Error>()
  if (!info.data?.selfTest) return null

  async function start() {
    try {
      const job = await api.post<JobInfo>('/system/self-test/job', { seconds: 10 })
      void refresh()
      navigate(`/general/jobs/${job.id}`)
    } catch (e) {
      setError(e as Error)
    }
  }

  return (
    <>
      <ErrorNote error={error} />
      <Button variant="default" onClick={start}>
        Self test
      </Button>
    </>
  )
}
