import { readLocalStorageValue, useLocalStorage } from '@mantine/hooks'
import type { AppConfig, LogSourceConfig, ServiceEnvironmentConfig } from '../../api/types'

/** One log source of the config. */
export interface LogRef {
  project: string
  service: string
  environment: string
  source: string
}

export const refKey = ({ project, service, environment, source }: LogRef) => JSON.stringify([project, service, environment, source])

/** What is open, per project page, and once more for the page under General. Survives a reload. */
const storageKey = (scope: string) => `dcx-ops.logs.${scope}`

export function useOpenLogs(scope: string) {
  return useLocalStorage<LogRef[]>({ key: storageKey(scope), defaultValue: [], getInitialValueInEffect: false })
}

/** The Logs page of the project with this log open, at a line when it is still there. */
export function logLink({ project, service, environment, source }: LogRef, line?: string) {
  const query = new URLSearchParams({ service, environment, source })
  // What was masked or cut out of the line is not in the log like this, so the longest part between counts.
  const part = line?.split(/\*{6,}|…/).reduce((longest, next) => (next.length > longest.length ? next : longest), '').trim().slice(0, 200)
  if (part) query.set('find', part)
  return `/projects/${project}/logs?${query}`
}

/** Makes the project's Logs page show this source too when it is opened next. */
export function addOpenLog(ref: LogRef) {
  const key = storageKey(ref.project)
  const open = readLocalStorageValue<LogRef[]>({ key, defaultValue: [] })
  if (!open.some((other) => refKey(other) === refKey(ref))) {
    localStorage.setItem(key, JSON.stringify([...open, ref]))
  }
}

/** Panes that are open stay open when something in their address gets a new name: renameOpenLogs({ project, service: 'web' }, { service: 'www' }). */
export function renameOpenLogs(which: Partial<LogRef> & Pick<LogRef, 'project'>, names: Partial<LogRef>) {
  const isMeant = (ref: LogRef) => Object.entries(which).every(([field, name]) => ref[field as keyof LogRef] === name)
  for (const scope of [which.project, '_general']) {
    const open = readLocalStorageValue<LogRef[]>({ key: storageKey(scope), defaultValue: [] })
    if (!open.some(isMeant)) continue
    const target = scope === which.project ? (names.project ?? scope) : scope
    localStorage.setItem(storageKey(target), JSON.stringify(open.map((ref) => (isMeant(ref) ? { ...ref, ...names } : ref))))
  }
}

/** The source of a reference; undefined when the config has changed since. */
export function findSource(config: AppConfig, ref: LogRef) {
  const project = config.projects.find(({ id }) => id === ref.project)
  const place = project?.services.find(({ name }) => name === ref.service)?.environments.find(({ environment }) => environment === ref.environment)
  const source = place?.logSources.find(({ name }) => name === ref.source)
  return project && place && source && { project, place, source }
}

export function describe({ type, container, path }: LogSourceConfig, place: ServiceEnvironmentConfig, host: string | null | undefined) {
  return `${type === 'docker' ? `container ${container ?? place.container}` : path} on ${host ?? 'this PC'}`
}
