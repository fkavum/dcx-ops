import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { EnvironmentKind } from '../../api/types'

// Twins of the backend's Features/Logs/LogGroups.cs.

export interface LogGroup {
  /** Of the environment. */
  name: string
  kind: EnvironmentKind
  color: string | null
  deployed: boolean
  /** Null for this PC, and for an environment without a host. */
  host: string | null
  isThisPc: boolean
  /** Why none of its logs can be opened with the present setup. */
  problem: string | null
  sources: { service: string; source: string }[]
}

/** The groups of every project: panes of several projects can be next to each other. */
export function useLogGroups() {
  return useQuery({
    queryKey: ['logs', 'groups'],
    queryFn: () => api.get<{ project: string; groups: LogGroup[] }[]>('/logs/groups'),
    refetchInterval: 15_000, // the config or the ssh setup may change
  })
}
