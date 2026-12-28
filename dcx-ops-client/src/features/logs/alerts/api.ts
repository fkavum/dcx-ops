import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../../api/client'
import type { LogAlertConfig, ProjectConfig } from '../../../api/types'
import type { LogRef } from '../selection'

// Twins of the backend's Features/Logs/Alerts/AlertContracts.cs and AlertStore.cs.

export interface WatchedLog extends LogRef {
  /** Null: this PC. */
  host: string | null
  state: 'connecting' | 'connected' | 'waiting' | 'failed'
  reason: string | null
  since: string
  /** Null: as soon as the reason is gone. */
  nextTry: string | null
  /** Read since it began. */
  lines: number
  lastLine: string | null
  rules: string[]
  /** Rules that are too slow for these lines and not used here any more. */
  suspended: string[]
}

export interface RuleState {
  project: string
  rule: string
  /** Null: not muted. */
  muted: { until: string | null } | null
  lastMatch: string | null
  lastAlert: string | null
  matches: number
}

export interface AlertOverview {
  paused: boolean
  /** Nothing runs by itself in this instance. */
  isOff: boolean
  logs: WatchedLog[]
  rules: RuleState[]
}

export type MatchOutcome = 'alerted' | 'summary' | 'counted' | 'held' | 'muted' | 'notSent'

export interface AlertMatch {
  time: string
  service: string
  environment: string
  source: string
  file: string | null
  line: string
  outcome: MatchOutcome
  count: number
}

export interface TriedRule {
  problem: string | null
  lines: { text: string; matches: boolean; ignored: boolean; start: number; length: number }[]
  matches: number
  ignored: number
  /** Null: the lines have no times, so it cannot be told. */
  alerts: number | null
  verdict: string
}

export interface TryRuleRequest {
  project: string
  /** Fields of the form. */
  rule: object
  /** Pasted; null: the last ones of a log. */
  lines: string[] | null
  service?: string
  environment?: string
  source?: string
  last?: number
}

const key = ['logs', 'alerts']

export const useAlerts = () => useQuery({ queryKey: key, queryFn: () => api.get<AlertOverview>('/logs/alerts'), refetchInterval: 3000 })

export const useMatches = (project: string, rule: string) =>
  useQuery({ queryKey: [...key, 'matches', project, rule], queryFn: () => api.get<AlertMatch[]>(`/logs/alerts/matches?${new URLSearchParams({ project, rule })}`), refetchInterval: 5000 })

export function useAlertChanges() {
  const client = useQueryClient()
  const onSuccess = (overview: AlertOverview) => client.setQueryData(key, overview)
  return {
    pause: useMutation({ mutationFn: (paused: boolean) => api.put<AlertOverview>('/logs/alerts/paused', { paused }), onSuccess }),
    /** Without minutes: until it is ended. */
    mute: useMutation({ mutationFn: (request: { project: string; rule: string; muted: boolean; minutes?: number }) => api.put<AlertOverview>('/logs/alerts/mute', request), onSuccess }),
    retry: useMutation({ mutationFn: () => api.post<AlertOverview>('/logs/alerts/retry'), onSuccess }),
  }
}

export const tryRule = (request: TryRuleRequest) => api.post<TriedRule>('/logs/alerts/try', request)

/** The logs a rule is about. Twin of LogAlertConfig.Watches. */
export function sourcesOf(project: ProjectConfig, rule: Pick<LogAlertConfig, 'service' | 'environment' | 'source'>): LogRef[] {
  return project.services
    .filter(({ name }) => !rule.service || name === rule.service)
    .flatMap((service) =>
      service.environments
        .filter(({ environment }) => !rule.environment || environment.toLowerCase() === rule.environment.toLowerCase())
        .flatMap(({ environment, logSources }) => logSources.filter(({ name }) => !rule.source || name === rule.source).map(({ name }) => ({ project: project.id, service: service.name, environment, source: name }))),
    )
}

export const labelOf = ({ service, environment, source }: Omit<LogRef, 'project'>) => `${service} · ${source} (${environment})`

/** Where a rule looks, in words. */
export function describeScope({ service, environment, source }: Pick<LogAlertConfig, 'service' | 'environment' | 'source'>) {
  if (service && environment && source) return labelOf({ service, environment, source })
  return `${service ? `all logs of ${service}` : 'all logs'}${environment ? ` in ${environment}` : service ? '' : ' of the project'}`
}

/** What to begin with. Rough on purpose: the form shows on real lines what they find. */
export const readyMade: { title: string; rule: Partial<LogAlertConfig> }[] = [
  { title: 'Error or exception', rule: { name: 'Errors', pattern: '\\b(error|exception|failed)\\b|exception:', regex: true, ignore: '\\b0 (errors|failed)\\b' } },
  { title: 'Panic or fatal', rule: { name: 'Fatal', pattern: '\\b(panic|fatal|critical|unhandled)\\b', regex: true } },
  { title: 'Out of memory, killed', rule: { name: 'Out of memory', pattern: 'out of memory|oom.?kill|cannot allocate memory|heap limit|\\bkilled\\b', regex: true } },
  { title: 'HTTP 5xx in an access log', rule: { name: 'HTTP 5xx', pattern: '" 5\\d\\d |\\bstatus[=: ]+"?5\\d\\d\\b', regex: true, count: 5, withinMinutes: 5 } },
]
