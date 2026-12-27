import { Button } from '@mantine/core'
import { Link } from 'react-router-dom'
import { isFinished, type JobInfo } from '../../../api/types'
import { useDumps, useTargets } from '../api'
import { browseUrl, compareUrl } from './links'

/** After a dump or restore: look at the database, and after a restore next to the one the dump came from. */
export function JobLinks({ job, base }: { job: JobInfo | undefined; base: string }) {
  return job && isFinished(job.state) && ['mysql-dump', 'mysql-restore'].includes(job.kind) ? <Links job={job} base={base} /> : null
}

function Links({ job, base }: { job: JobInfo; base: string }) {
  const { target, database, file } = job.meta
  const targets = useTargets().data ?? []
  const source = useDumps().dumps.find((dump) => dump.file === file)?.details
  const exists = (name: string | undefined) => targets.some((item) => item.name === name)
  if (!exists(target)) return null

  const isCopy = job.kind === 'mysql-restore' && source && exists(source.target) && (source.target !== target || source.database !== database)
  return (
    <>
      {isCopy && (
        <Button variant="default" component={Link} to={compareUrl(base, { target: source.target, database: source.database }, { target, database })}>
          Compare with {source.database} on {source.target}
        </Button>
      )}
      <Button component={Link} to={browseUrl(base, target, database)}>
        Browse this database
      </Button>
    </>
  )
}
