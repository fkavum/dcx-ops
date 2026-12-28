import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { AppConfig, NotifyEnd, RunState, TailInfo, ScriptConfig } from '../../api/types'
import { findEnvironment } from '../../components/environments'

// Twins of Features/RemoteSessions/SessionListParser.cs

export interface RemoteSession {
  name: string
  label: { project: string | null; script: string; title: string; commandLine: string; startedAt: string }
  state: RunState
  exitCode: number | null
  logBytes: number
  /** To open the session in the user's own terminal. */
  attachCommand: string
  /** Whether a message is sent when it ends. */
  notify: NotifyEnd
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

/** Where a script runs: on the host it names, or on that of its environment. */
export function scriptHostOf(config: AppConfig, project: string | null, script: ScriptConfig): string {
  const environment = script.environment && findEnvironment(config, script.environment, project ? [project] : [])
  return hostOf(config, environment ? environment.host : script.host)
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

export interface SessionInput {
  text?: string
  key?: 'enter' | 'ctrlC' | 'ctrlD'
  /** Press Enter after the text. */
  enter?: boolean
  /** Refused (409) while the terminal would show it. */
  hidden?: boolean
}

/** Types into the terminal of a run. Not a mutation: those remember what was sent. */
export const sendInput = (host: string, session: string, input: SessionInput) => api.post<void>('/remote-sessions/input', { host, session, ...input })

/** Waits for the list: the switch shows what the backend has. */
export function useSetRunNotify(host: string) {
  const refresh = useRefreshSessions()
  return useMutation({
    mutationFn: (request: { session: string; notify: NotifyEnd }) => api.put('/remote-sessions/notify', { host, ...request }),
    onSettled: () => refresh(host),
  })
}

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
