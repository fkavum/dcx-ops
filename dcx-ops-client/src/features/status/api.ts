import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useLocalStorage } from '@mantine/hooks'
import { useEffect } from 'react'
import { api, type Problem } from '../../api/client'
import type { EndpointConfig } from '../../api/types'

export type { Problem }

// Twin of Features/Status/StatusContracts.cs

export type StatusState = 'unknown' | 'online' | 'degraded' | 'offline' | 'notConfigured'
export type StatusGroup = 'endpoint' | 'host' | 'database' | 'storage' | 'service' | 'tool'

export interface StatusEntry {
  item: {
    id: string
    group: StatusGroup
    title: string
    /** What is checked. */
    target: string
    /** Project ids. */
    projects: string[]
    environment: string | null
    /** Of a host, and of a database on one: the name of the host. */
    host: string | null
    /** The project whose Services page can start the container of this database. */
    serviceProject: string | null
  }
  checking: boolean
  /** Null until the first check has finished. */
  result: {
    state: StatusState
    message: string
    latencyMs: number | null
    certificateDays: number | null
    /** Null when it works, or the reason is not a known one. */
    problem: Problem | null
    checkedAt: string
  } | null
}

export const stateOf = (entry: StatusEntry): StatusState => entry.result?.state ?? 'unknown'

const statusKey = ['status']

/** This PC is asked every few seconds and answers at once: showing that would only flicker. */
const hideLocalChecks = (entries: StatusEntry[]) =>
  entries.map((entry) => (entry.result && ['service', 'tool'].includes(entry.item.group) ? { ...entry, checking: false } : entry))

/** The last answers; reading them checks nothing. */
export function useStatus() {
  return useQuery({
    queryKey: statusKey,
    queryFn: () => api.get<StatusEntry[]>('/status'),
    select: hideLocalChecks,
    refetchInterval: ({ state }) => (state.data?.some(({ checking }) => checking) ? 500 : 15_000),
  })
}

/** Checks one endpoint, which need not be saved. */
export const testEndpoint = (endpoint: EndpointConfig) => api.post<NonNullable<StatusEntry['result']>>('/status/test-endpoint', endpoint)

export interface CheckRequest {
  ids?: string[]
  project?: string
  maxAgeSeconds?: number
}

export function useCheck() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: async (request: CheckRequest) => {
      const entries = await api.post<StatusEntry[]>('/status/check', request)
      await client.cancelQueries({ queryKey: statusKey }) // an answer from before the check
      client.setQueryData(statusKey, entries)
    },
  })
}

/** After a change on a host: the host and the databases on it. */
export function useCheckHost() {
  const client = useQueryClient()
  const { mutate } = useCheck()
  return async (host: string) => {
    const entries = await client.fetchQuery({ queryKey: statusKey, queryFn: () => api.get<StatusEntry[]>('/status') })
    mutate({ ids: entries.filter(({ item }) => item.host === host).map(({ item }) => item.id) })
  }
}

/** Minutes between automatic checks, '0' = paused. The same in every tab of the browser. */
export const useCheckInterval = () =>
  useLocalStorage({ key: 'dcx-ops.status.minutes', defaultValue: '5', getInitialValueInEffect: false })

const TICK_MS = 15_000

/** Keeps the answers fresh while the page is visible. The backend skips what is recent, so more tabs do not mean more checks. */
export function useAutoCheck(request: Pick<CheckRequest, 'ids' | 'project'> = {}) {
  const [minutes] = useCheckInterval()
  const { mutate } = useCheck()
  const wanted = JSON.stringify(request) // a new object on every render, but rarely another request
  useEffect(() => {
    const maxAgeSeconds = Number(minutes) * 60
    if (!maxAgeSeconds) return
    const check = () => {
      if (!document.hidden) mutate({ ...(JSON.parse(wanted) as CheckRequest), maxAgeSeconds })
    }
    check()
    const timer = window.setInterval(check, TICK_MS)
    document.addEventListener('visibilitychange', check)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', check)
    }
  }, [wanted, minutes, mutate])
}
