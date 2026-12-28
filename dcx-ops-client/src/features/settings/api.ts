import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { NotifyConfig } from '../../api/types'

// ---- projects root: Features/Config/PathReport.cs

export interface PathEntry {
  /** Null for General. */
  project: string | null
  kind: 'root' | 'script' | 'workingDirectory' | 'log'
  name: string
  configured: string
  path: string
  state: 'found' | 'missing' | 'remote'
  problem: string | null
}

export interface PathReport {
  projectsRoot: string
  problem: string | null
  entries: PathEntry[]
}

const reportKey = ['config', 'paths']

export function usePathReport() {
  return useQuery({ queryKey: reportKey, queryFn: () => api.get<PathReport>('/config/paths') })
}

/** What would be found under another root; changes nothing. */
export const previewPaths = (path: string) => api.post<PathReport>('/config/paths/preview', { path })

export function useSetProjectsRoot() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (path: string) => api.put<PathReport>('/config/projects-root', { path }),
    // Everything: every path starts there, also those of repositories, logs and scripts.
    onSuccess: () => client.invalidateQueries(),
  })
}

// ---- S3: Features/S3/S3Settings.cs

export interface S3Form {
  endpoint: string
  region: string
  bucket: string
  /** Null keeps the stored one. */
  accessKey: string | null
  secretKey: string | null
  prefix: string
  forcePathStyle: boolean
  /** Null leaves it as it is stored. */
  notify: NotifyConfig | null
}

export interface S3TestResult {
  ok: boolean
  checks: { name: string; state: 'ok' | 'failed' | 'skipped'; message: string | null }[]
}

export const testS3 = (form: S3Form) => api.post<S3TestResult>('/s3/test', form)

export function useSaveS3() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (form: S3Form) => api.put<{ configured: boolean; problem: string | null }>('/s3', form),
    // Everything: the dump lists and other pages depend on the bucket too.
    onSuccess: () => client.invalidateQueries(),
  })
}
