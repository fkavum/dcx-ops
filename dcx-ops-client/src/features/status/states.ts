import { stateOf, type StatusEntry, type StatusState } from './api'

export const stateLabels: Record<StatusState, string> = {
  online: 'online',
  degraded: 'degraded',
  offline: 'offline',
  notConfigured: 'not configured',
  unknown: 'unknown',
}

export const stateColors: Record<StatusState, string> = {
  online: 'teal',
  degraded: 'orange',
  offline: 'red',
  notConfigured: 'gray',
  unknown: 'gray',
}

/** From what needs a look to what does not. */
export const stateOrder: StatusState[] = ['offline', 'degraded', 'unknown', 'online', 'notConfigured']

export const worstState = (entries: StatusEntry[]): StatusState => stateOrder.find((state) => entries.some((entry) => stateOf(entry) === state)) ?? 'unknown'

/** "3/4": online of those that are set up. */
export function countOnline(entries: StatusEntry[]) {
  const relevant = entries.filter((entry) => stateOf(entry) !== 'notConfigured')
  return relevant.length === 0 ? '–' : `${relevant.filter((entry) => stateOf(entry) === 'online').length}/${relevant.length}`
}

export interface EntryGroup {
  key: string
  title: string
  entries: StatusEntry[]
}

/** The parts of one project: its services here, each environment, its databases, the storage for their dumps, the hosts it uses. */
export function groupsOfProject(all: StatusEntry[], project: string): EntryGroup[] {
  const own = all.filter(({ item }) => item.projects.includes(project))
  const environments = [...new Set(own.flatMap(({ item }) => item.environment ?? []))]
  return [
    { key: 'service', title: 'This PC', entries: own.filter(({ item }) => item.group === 'service') },
    ...environments.map((name) => ({ key: `env/${name}`, title: name, entries: own.filter(({ item }) => item.environment === name) })),
    { key: 'database', title: 'Databases', entries: own.filter(({ item }) => item.group === 'database') },
    { key: 'storage', title: 'S3', entries: own.filter(({ item }) => item.group === 'storage') },
    { key: 'host', title: 'Hosts', entries: own.filter(({ item }) => item.group === 'host') },
  ].filter(({ entries }) => entries.length > 0)
}

export function formatAge(iso: string, now: number): string {
  const seconds = Math.max(0, Math.round((now - Date.parse(iso)) / 1000))
  if (seconds < 10) return 'just now'
  if (seconds < 60) return `${seconds} s ago`
  const minutes = Math.round(seconds / 60)
  return minutes < 60 ? `${minutes} min ago` : `${Math.round(minutes / 60)} h ago`
}
