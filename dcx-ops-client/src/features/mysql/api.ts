import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useRefreshJobs } from '../../api/hooks'
import type { EnvironmentKind, JobInfo } from '../../api/types'

// Twins of Features/Mysql/MysqlContracts.cs and S3Status.

export interface TargetInfo {
  name: string
  mode: 'direct' | 'container'
  where: string
  remote: boolean
  database: string
  protected: boolean
  projects: string[]
  problem: string | null
  /** The group it is shown in. */
  environment: string
  environmentKind: EnvironmentKind
  /** First folder of its dumps. */
  server: string
  /** The same as problem, for the viewer. */
  browseProblem: string | null
}

export interface DatabaseInfo {
  name: string
  /** Views included. */
  tables: number
  routines: number
  bytes: number
}

export interface ServerInfo {
  version: string
  databases: DatabaseInfo[]
}

export interface TableInfo {
  name: string
  isView: boolean
  rows: number
  bytes: number
}

export interface DumpDetails {
  target: string
  database: string
  serverVersion: string
  takenAt: string
  seconds: number
  size: number
  sqlSize: number
  sha256: string
  schemaOnly: boolean
  partial: boolean
  beforeRestore: boolean
  /** Made by the schedule of the target. */
  scheduled: boolean
  tables: string[]
  views: string[]
}

/** Where a dump came from; the target is the one of the present config that stands for that place. */
export interface DumpOrigin {
  target: string | null
  server: string | null
  environment: string | null
}

interface LocalDump {
  file: string
  database: string
  size: number
  takenAt: string
  details: DumpDetails | null
  origin: DumpOrigin
}

interface BucketDump {
  file: string
  database: string
  size: number
  uploadedAt: string
  origin: DumpOrigin
}

export interface S3Status {
  configured: boolean
  problem: string | null
  endpoint: string | null
  bucket: string | null
  prefix: string | null
}

/** One dump, on this PC, in the bucket, or both. */
export interface Dump {
  file: string
  origin: DumpOrigin
  database: string
  size: number
  takenAt: string
  local: boolean
  bucket: boolean
  /** Same name but another size: not the same content. */
  differs: boolean
  details: DumpDetails | null
}

export interface DumpRequest {
  target: string
  database: string
  tables: string[]
  schemaOnly: boolean
  upload: boolean
}

export interface RestoreRequest {
  source: 'local' | 's3'
  file: string
  target: string
  database: string
  confirm: string
  dumpFirst: boolean
  clean: boolean
}

const seg = encodeURIComponent

export const useTargets = () =>
  useQuery({ queryKey: ['mysql', 'targets'], queryFn: () => api.get<TargetInfo[]>('/mysql/targets') })

/** Connects to the server, so only ask when the user has chosen this target. */
export const useDatabases = (target: string | null) =>
  useQuery({
    queryKey: ['mysql', 'databases', target],
    queryFn: () => api.get<ServerInfo>(`/mysql/targets/${seg(target!)}/databases`),
    enabled: !!target,
    refetchOnWindowFocus: false,
  })

export const useTables = (target: string | null, database: string | null) =>
  useQuery({
    queryKey: ['mysql', 'tables', target, database],
    queryFn: () => api.get<TableInfo[]>(`/mysql/targets/${seg(target!)}/databases/${seg(database!)}/tables`),
    enabled: !!target && !!database,
    refetchOnWindowFocus: false,
  })

export const useBucket = () =>
  useQuery({ queryKey: ['mysql', 'bucket'], queryFn: () => api.get<S3Status>('/mysql/bucket') })

/** Local files and bucket objects as one list, newest first. A bucket that does not answer leaves the local ones usable. */
export function useDumps() {
  const bucket = useBucket()
  const local = useQuery({ queryKey: ['mysql', 'dumps', 'local'], queryFn: () => api.get<LocalDump[]>('/mysql/dumps') })
  const remote = useQuery({
    queryKey: ['mysql', 'dumps', 'bucket'],
    queryFn: () => api.get<BucketDump[]>('/mysql/bucket/dumps'),
    enabled: bucket.data?.configured === true,
  })

  const dumps = new Map<string, Dump>()
  for (const { file, database, size, takenAt, details, origin } of local.data ?? []) {
    dumps.set(file, { file, origin, database, size, takenAt, local: true, bucket: false, differs: false, details })
  }
  for (const { file, database, size, uploadedAt, origin } of remote.data ?? []) {
    const known = dumps.get(file)
    dumps.set(
      file,
      known
        ? { ...known, bucket: true, differs: known.size !== size }
        : { file, origin, database, size, takenAt: timeInName(file) ?? uploadedAt, local: false, bucket: true, differs: false, details: null },
    )
  }

  return {
    dumps: [...dumps.values()].sort((a, b) => b.takenAt.localeCompare(a.takenAt)),
    bucket: bucket.data,
    localError: local.error,
    bucketError: bucket.error ?? remote.error,
    isLoading: local.isLoading || remote.isLoading,
    isFetching: local.isFetching || remote.isFetching,
  }
}

/** "…_20261231_225900Z.sql.gz" */
function timeInName(file: string): string | undefined {
  const match = /_(\d{4})(\d\d)(\d\d)_(\d\d)(\d\d)(\d\d)Z(_\d+)?\.sql/.exec(file)
  if (!match) return undefined
  const [year, month, day, hour, minute, second] = match.slice(1, 7).map(Number)
  const time = new Date(Date.UTC(year, month - 1, day, hour, minute, second))
  return Number.isNaN(time.getTime()) ? undefined : time.toISOString()
}

/** Only what is where this version puts dumps can go to the bucket. */
export const canUpload = (file: string) => /^mysql\/[^/]+\/[^/]+\/[^/]+$/.test(file)

/** What an empty "Server" means. Same rule as MysqlNames.ServerNameOf. */
export function serverNameOf({ mode, container, address, host }: Pick<TargetForm, 'mode' | 'container' | 'address' | 'host'>) {
  const isHere = ['', 'localhost', '127.0.0.1', '::1'].includes(address.trim().toLowerCase())
  const name =
    mode === 'container' ? container.trim().replace(/(?<=.)-container$/i, '').replace(/(?<=.)-mysql$/i, '') : isHere ? host || 'localhost' : address.trim()
  return name.replace(/[^A-Za-z0-9._-]/g, '_').replace(/^[._-]+/, '') || 'mysql'
}

/** Twin of TargetForm. Without a password the stored one stays. */
export interface TargetForm {
  name: string
  projects: string[]
  environment: string
  server: string
  mode: 'direct' | 'container'
  host: string
  container: string
  address: string
  port: number
  database: string
  user: string
  password: string | null
  protected: boolean
}

export interface TargetCheck {
  name: string
  ok: boolean
  message: string
}

export const testTarget = (request: { original?: string; form: TargetForm }) => api.post<TargetCheck[]>('/mysql/targets/test', request)

export function useTargetChanges() {
  const client = useQueryClient()
  const onSuccess = (targets: TargetInfo[]) => {
    client.setQueryData(['mysql', 'targets'], targets)
    return Promise.all([['mysql'], ['config'], ['status']].map((queryKey) => client.invalidateQueries({ queryKey })))
  }
  return {
    save: useMutation({
      mutationFn: ({ original, form }: { original?: string; form: TargetForm }) =>
        original === undefined ? api.post<TargetInfo[]>('/mysql/targets', form) : api.put<TargetInfo[]>(`/mysql/targets/${seg(original)}`, form),
      onSuccess,
    }),
    remove: useMutation({ mutationFn: (name: string) => api.delete<TargetInfo[]>(`/mysql/targets/${seg(name)}`), onSuccess }),
  }
}

export function useRefreshMysql() {
  const client = useQueryClient()
  return () => client.invalidateQueries({ queryKey: ['mysql'] })
}

/** Starts one of the jobs; the page then shows its output. */
export function useStartJob<T>(path: string, onStarted: (job: JobInfo) => void) {
  const refresh = useRefreshJobs()
  return useMutation({
    mutationFn: (request: T) => api.post<JobInfo>(`/mysql/${path}`, request),
    onSuccess: (job) => {
      void refresh()
      onStarted(job)
    },
  })
}

export const deleteDump = (file: string, where: 'local' | 'bucket') =>
  api.delete(`/mysql/${where === 'local' ? 'dumps' : 'bucket/dumps'}?file=${seg(file)}`)
