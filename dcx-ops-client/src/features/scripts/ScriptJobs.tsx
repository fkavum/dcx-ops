import { useJobs } from '../../api/hooks'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { JobsTable } from '../jobs/JobsTable'

/** Runs of all scripts of this tab, or of one of them. */
export function ScriptJobs({ project, script, title }: { project: string | null; script?: string; title: string }) {
  const jobs = useJobs({ project: project ?? undefined, kind: 'script' })
  const rows = (jobs.data ?? []).filter((job) => job.project === project && (!script || job.meta.script === script)).slice(0, 20)
  return (
    <Panel title={title} flush>
      <ErrorNote error={jobs.error} />
      <JobsTable jobs={rows} empty="Not run yet." />
    </Panel>
  )
}
