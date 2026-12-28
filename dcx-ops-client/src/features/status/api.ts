import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { api, type Problem } from '../../api/client'
import type { TaskRun } from '../../api/background'
import type { EndpointConfig, ScheduleConfig } from '../../api/types'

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
    /** Also of a database and a service, which are not listed under an environment. */
    runsIn: string | null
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
export const testEndpoint = (endpoint: Omit<EndpointConfig, 'notify' | 'certificateNotify'>) => api.post<NonNullable<StatusEntry['result']>>('/status/test-endpoint', endpoint)

export interface CheckRequest {
  ids?: string[]
  project?: string
  maxAgeSeconds?: number
  /** Not asked for by the user: only this PC, and what nothing is known about yet. */
  fromPage?: boolean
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

/** The checks that the app makes by itself, with or without an open page. */
export interface StatusRounds {
  schedule: ScheduleConfig
  scheduleText: string
  paused: boolean
  /** This instance does nothing by itself. */
  isOff: boolean
  running: boolean
  nextRound: string | null
  lastRound: TaskRun | null
}

const roundsKey = ['status-rounds']

export function useRounds() {
  return useQuery({
    queryKey: roundsKey,
    queryFn: () => api.get<StatusRounds>('/status/rounds'),
    refetchInterval: ({ state }) => (state.data?.running ? 1000 : 10_000),
  })
}

export function useSetRounds() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (request: { schedule?: ScheduleConfig; paused?: boolean }) => api.put<StatusRounds>('/status/rounds', request),
    onSuccess: (rounds) => {
      client.setQueryData(roundsKey, rounds)
      void client.invalidateQueries({ queryKey: ['background'] })
      void client.invalidateQueries({ queryKey: ['config'] })
    },
  })
}

const TICK_MS = 15_000

/**
 * While the page is visible, between the rounds in the background: what concerns this PC every few seconds, and at once what was never checked.
 * Nothing while the rounds are paused.
 */
export function useAutoCheck(request: Pick<CheckRequest, 'ids' | 'project'> = {}) {
  const rounds = useRounds().data
  const isOn = !!rounds && !rounds.paused && !rounds.isOff
  const { mutate } = useCheck()
  const wanted = JSON.stringify(request) // a new object on every render, but rarely another request
  useEffect(() => {
    if (!isOn) return
    const check = () => {
      if (!document.hidden) mutate({ ...(JSON.parse(wanted) as CheckRequest), maxAgeSeconds: TICK_MS / 1000, fromPage: true })
    }
    check()
    const timer = window.setInterval(check, TICK_MS)
    document.addEventListener('visibilitychange', check)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', check)
    }
  }, [wanted, isOn, mutate])
}
