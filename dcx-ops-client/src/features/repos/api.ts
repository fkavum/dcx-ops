import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef } from 'react'
import { api } from '../../api/client'
import { isFinished, type JobInfo, type RunState } from '../../api/types'

// Twins of Features/Repos/RepoContracts.cs; the fields are explained there.

export interface RepoInfo {
  /** Null for General. */
  project: string | null
  /** Other projects that need it. */
  usedBy: string[]
  folder: string
  path: string
  url: string
  branch: string | null
  submodules: boolean
  state: 'missing' | 'ready' | 'blocked'
  currentBranch: string | null
  problem: string | null
  /** The last set up, while it runs or when it did not succeed. */
  jobId: string | null
  jobState: RunState | null
}

export interface RepoReport {
  projectsRoot: string
  problem: string | null
  repos: RepoInfo[]
}

export interface FoundRepo {
  folder: string
  url: string | null
  branch: string | null
  submodules: boolean
  /** Project id, '' for General, null: not known. */
  project: string | null
  state: 'new' | 'changed' | 'same' | 'unusable'
  configuredUrl: string | null
  problem: string | null
}

const reposKey = ['repos']

export const isRunning = (repo: RepoInfo) => repo.jobState !== null && !isFinished(repo.jobState)

/** What a project needs, its own and shared ones; '' for General. */
export const reposOf = (repos: RepoInfo[], project: string) =>
  repos.filter((repo) => (repo.project ?? '') === project || repo.usedBy.includes(project))

/** What "Set up" would clone now. */
export const toSetUp = (repos: RepoInfo[]) => repos.filter((repo) => repo.state === 'missing' && !isRunning(repo))

export function useRepos() {
  const client = useQueryClient()
  const query = useQuery({
    queryKey: reposKey,
    queryFn: () => api.get<RepoReport>('/repos'),
    refetchInterval: ({ state }) => (state.data?.repos.some(isRunning) ? 1500 : false),
  })

  // When one has arrived, the project's scripts, logs and paths are there too.
  const ready = query.data?.repos.filter((repo) => repo.state === 'ready').length
  const before = useRef(ready)
  useEffect(() => {
    if (before.current !== undefined && ready !== undefined && ready !== before.current) {
      void client.invalidateQueries({ predicate: ({ queryKey }) => queryKey[0] !== reposKey[0] })
    }
    before.current = ready
  }, [ready, client])
  return query
}

export function useSetUp() {
  const client = useQueryClient()
  return useMutation({
    /** Without folders: everything that is missing. */
    mutationFn: (folders?: string[]) => api.post<{ jobs: JobInfo[] }>('/repos/set-up', { folders: folders ?? null }),
    onSettled: () => Promise.all([client.invalidateQueries({ queryKey: reposKey }), client.invalidateQueries({ queryKey: ['jobs'] })]),
  })
}

export const findRepos = () => api.get<{ repos: FoundRepo[]; shared: Record<string, string[]> }>('/repos/found')

export function useSaveRepos() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (repos: { folder: string; project: string }[]) => api.post<RepoReport>('/repos/found', { repos }),
    onSuccess: () => Promise.all([client.invalidateQueries({ queryKey: reposKey }), client.invalidateQueries({ queryKey: ['config'] })]),
  })
}
