import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { JobInfo } from '../../api/types'

// Twins of the backend's Features/Services/ServiceContracts.cs.

export interface ServiceStatus {
  name: string
  state: 'stopped' | 'starting' | 'running'
  origin: 'docker' | 'process' | 'outside' | null
  detail: string | null
  container: string | null
  ports: { port: number; listening: boolean }[]
  jobId: string | null
  sharedWith: string[]
  /** Ids of the modes it can be started in by itself. */
  modes: string[]
  /** It can be stopped by itself although it was started outside the app. */
  canStopOutside: boolean
}

export interface ProjectStatus {
  dockerError: string | null
  services: ServiceStatus[]
}

export interface StartRequest {
  /** Id of a mode of the project. */
  mode: string
  service?: string
  args?: Record<string, string>
  ownTerminal?: boolean
}

export interface StopRequest {
  service?: string
  args?: Record<string, string>
}

export function useServices(project: string) {
  return useQuery({
    queryKey: ['services', project],
    queryFn: () => api.get<ProjectStatus>(`/services/${project}`),
    refetchInterval: 2000,
  })
}

function useAction<T>(project: string, action: 'start' | 'stop') {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (request: T) => api.post<JobInfo>(`/services/${project}/${action}`, request),
    gcTime: 0, // the request may hold secrets
    onSettled: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: ['services', project] }),
        client.invalidateQueries({ queryKey: ['jobs'] }),
      ]),
  })
}

export const useStart = (project: string) => useAction<StartRequest>(project, 'start')
export const useStop = (project: string) => useAction<StopRequest>(project, 'stop')
