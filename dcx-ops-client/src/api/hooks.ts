import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './client'
import { isFinished, type ConfigResponse, type JobInfo, type SystemInfo, type ToolInfo } from './types'

export function useConfig() {
  // The backend re-reads the file when it changes; coming back from the editor refreshes this too (window focus).
  return useQuery({ queryKey: ['config'], queryFn: () => api.get<ConfigResponse>('/config') })
}

export function useSystemInfo() {
  return useQuery({ queryKey: ['system', 'info'], queryFn: () => api.get<SystemInfo>('/system/info') })
}

export function useTools() {
  return useQuery({ queryKey: ['system', 'tools'], queryFn: () => api.get<ToolInfo[]>('/system/tools') })
}

export interface JobFilter {
  project?: string
  kind?: string
  active?: boolean
  limit?: number
}

export function useJobs(filter: JobFilter = {}) {
  const query = new URLSearchParams()
  for (const [key, value] of Object.entries(filter)) {
    if (value !== undefined) query.set(key, String(value))
  }
  return useQuery({
    queryKey: ['jobs', 'list', filter],
    queryFn: () => api.get<JobInfo[]>(`/jobs?${query}`),
    refetchInterval: 2000,
  })
}

export function useJob(id: string) {
  return useQuery({
    queryKey: ['jobs', 'one', id],
    queryFn: () => api.get<JobInfo>(`/jobs/${id}`),
    refetchInterval: ({ state }) => (state.data && isFinished(state.data.state) ? false : 1000),
  })
}

/** Refreshes every job list and job on screen; call it after starting a job. */
export function useRefreshJobs() {
  const client = useQueryClient()
  return () => client.invalidateQueries({ queryKey: ['jobs'] })
}

export function useCancelJob() {
  const refresh = useRefreshJobs()
  return useMutation({ mutationFn: (id: string) => api.post<JobInfo>(`/jobs/${id}/cancel`), onSettled: refresh })
}
