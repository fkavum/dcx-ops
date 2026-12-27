import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { AppConfig, RunState, TailInfo } from '../../api/types'

// Twins of Features/RemoteSessions/SessionListParser.cs

export interface RemoteSession {
  name: string
  label: { project: string | null; script: string; title: string; commandLine: string; startedAt: string }
  state: RunState
  exitCode: number | null
  logBytes: number
  /** To open the session in the user's own terminal. */
  attachCommand: string
}

export interface SessionList {
  /** Newest first. */
  sessions: RemoteSession[]
  /** Screen sessions the app did not start. */
  others: { name: string; attached: boolean; attachCommand: string }[]
  screenInstalled: boolean
}

/** This PC, in place of a host name. */
export const THIS_PC = ''

export const hostLabel = (host: string) => host || 'this PC'

/** Where one run is shown. */
export const runPath = (host: string, session: string) => `/general/remote-runs/${encodeURIComponent(host || '-')}/${session}`

/** A script's host as used here: '' for every way to say "this PC". */
export function hostOf(config: AppConfig, name: string | null): string {
  return !name || config.hosts.find((host) => host.name === name)?.kind === 'local' ? THIS_PC : name
}

/** The host is asked over ssh each time, so: often only while something runs there. */
export function useSessions(host: string, enabled = true) {
  return useQuery({
    queryKey: ['remote-sessions', host],
    queryFn: () => api.get<SessionList>(`/remote-sessions?host=${encodeURIComponent(host)}`),
    enabled,
    retry: false,
    refetchOnWindowFocus: false,
    refetchInterval: ({ state }) => (state.data?.sessions.some((session) => session.state === 'running') ? 10_000 : 60_000),
  })
}

export function useRefreshSessions() {
  const client = useQueryClient()
  return (host: string) => client.invalidateQueries({ queryKey: ['remote-sessions', host] })
}

export const followSession = (host: string, session: string, fromStart: boolean) =>
  api.post<TailInfo>('/remote-sessions/follow', { host, session, fromStart })

export function useStopSession(host: string) {
  const refresh = useRefreshSessions()
  return useMutation({
    mutationFn: (session: string) => api.post('/remote-sessions/stop', { host, session }),
    onSettled: () => refresh(host),
  })
}

export function useRemoveSessions(host: string) {
  const refresh = useRefreshSessions()
  return useMutation({
    mutationFn: (sessions: string[]) => api.post('/remote-sessions/remove', { host, sessions }),
    onSettled: () => refresh(host),
  })
}
