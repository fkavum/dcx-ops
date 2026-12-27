import { readLocalStorageValue, useLocalStorage } from '@mantine/hooks'
import type { LogSourceConfig } from '../../api/types'

/** One log source of the config. */
export interface LogRef {
  project: string
  service: string
  source: string
}

export const refKey = ({ project, service, source }: LogRef) => JSON.stringify([project, service, source])

/** What is open, per project page, and once more for the page under General. Survives a reload. */
const storageKey = (scope: string) => `dcx-ops.logs.${scope}`

export function useOpenLogs(scope: string) {
  return useLocalStorage<LogRef[]>({ key: storageKey(scope), defaultValue: [], getInitialValueInEffect: false })
}

/** Makes the project's Logs page show this source too when it is opened next. */
export function addOpenLog(ref: LogRef) {
  const key = storageKey(ref.project)
  const open = readLocalStorageValue<LogRef[]>({ key, defaultValue: [] })
  if (!open.some((other) => refKey(other) === refKey(ref))) {
    localStorage.setItem(key, JSON.stringify([...open, ref]))
  }
}

export function describe({ type, container, path, host }: LogSourceConfig) {
  return `${type === 'docker' ? `container ${container}` : path} on ${host ?? 'this PC'}`
}
