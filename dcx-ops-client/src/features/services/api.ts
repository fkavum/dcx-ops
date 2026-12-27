import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { JobInfo } from '../../api/types'

// Twins of the backend's Features/Services/ServiceContracts.cs.

export type StartMode = 'docker' | 'manual'

export interface ServiceStatus {
  name: string
  state: 'stopped' | 'starting' | 'running'
  origin: 'docker' | 'source' | 'outside' | null
  detail: string | null
  container: string | null
  ports: { port: number; listening: boolean }[]
  jobId: string | null
  sharedWith: string[]
}

export interface ProjectStatus {
  dockerError: string | null
  services: ServiceStatus[]
}

export interface StartRequest {
  mode: StartMode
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
    onSettled: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: ['services', project] }),
        client.invalidateQueries({ queryKey: ['jobs'] }),
      ]),
  })
}

export const useStart = (project: string) => useAction<StartRequest>(project, 'start')
export const useStop = (project: string) => useAction<StopRequest>(project, 'stop')
