import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ApiError } from './client'
import type { AppConfig, ProjectConfig, ProjectFile } from './types'

// Twin of Features/Projects/ProjectContracts.cs and Core/Config/ConfigIssue.cs; described in dcx-ops-manager/docs/project-model.md.

export interface ConfigIssue {
  severity: 'error' | 'reference' | 'warning'
  /** "services[0].environments[1].ports[0]" */
  path: string
  /** For people: "services/web/local". */
  where: string
  message: string
}

export interface ProjectListEntry {
  id: string
  name: string
  description: string | null
  file: ProjectFile
  /** Null when the definition cannot be read. */
  counts: { services: number; environments: number; logSources: number; endpoints: number; scripts: number; repos: number; databases: number } | null
  /** Issues of the severities error and reference. */
  problems: number
}

export interface ProjectAnswer {
  /** False when it was only validated. */
  saved: boolean
  /** Null for General. */
  project: ProjectConfig | null
  general: AppConfig['general'] | null
  file: ProjectFile | null
  issues: ConfigIssue[]
}

export interface CreateProjectRequest {
  id?: string
  name?: string
  description?: string
  rootPath?: string
  file?: string | null
  useExisting?: boolean
}

/** Null is General. */
const rootOf = (project: string | null) => (project === null ? '/general' : `/projects/${encodeURIComponent(project)}`)

/** A place in the file of a project: ['services', 'web', 'environments', 'prod', 'logSources']. */
export type ConfigPlace = string[]
const urlOf = (project: string | null, place: ConfigPlace) => [rootOf(project), ...place.map(encodeURIComponent)].join('/')

/** Every change of a project. A PUT changes the fields that are sent, null removes one. */
export type ProjectChange = { project: string | null; place: ConfigPlace; validateOnly?: boolean } & (
  | { do: 'add' | 'update' | 'duplicate'; form: object }
  /** "groups" only for scripts: new groups of some, null for none. */
  | { do: 'sort'; order: string[]; groups?: Record<string, string | null> }
  | { do: 'remove' }
)

export function sendProjectChange(change: ProjectChange): Promise<ProjectAnswer> {
  const url = urlOf(change.project, change.place)
  const query = change.validateOnly ? '?validateOnly=true' : ''
  switch (change.do) {
    case 'add':
      return api.post(url + query, change.form)
    case 'duplicate':
      return api.post(`${url}/duplicate${query}`, change.form)
    case 'update':
      return api.put(url + query, change.form)
    case 'sort':
      return api.put(url + query, { order: change.order, groups: change.groups })
    case 'remove':
      return api.delete(url + query)
  }
}

/** Everything that is made from the config is asked for again. */
export function useRefreshConfig() {
  const client = useQueryClient()
  return () => Promise.all(['config', 'projects', 'services', 'logs', 'scripts', 'mysql', 'status', 'repos'].map((key) => client.invalidateQueries({ queryKey: [key] })))
}

/** "onSaved" comes while everything is asked for again: for going to a new address before the old one is gone. */
export function useProjectChange(onSaved?: (answer: ProjectAnswer) => void) {
  const refresh = useRefreshConfig()
  return useMutation({
    mutationFn: sendProjectChange,
    onSuccess: (answer) => {
      if (!answer.saved) return
      const refreshed = refresh()
      onSaved?.(answer)
      return refreshed
    },
  })
}

/** Also the projects whose definition cannot be read, which are not in the config. */
export const useProjects = () => useQuery({ queryKey: ['projects'], queryFn: () => api.get<ProjectListEntry[]>('/projects') })

/** What is wrong with a field, for the "error" of an input. Give the path as it was sent: "args[1].default". */
export const fieldError = (error: unknown, field: string) =>
  error instanceof ApiError ? error.fields.find((item) => item.field === field)?.message : undefined

/** What no input shows: errors that are elsewhere, or about fields that are not in the form. */
export const otherErrors = (error: unknown, shown: string[]) =>
  error instanceof ApiError ? error.fields.filter(({ field }) => field === null || !shown.includes(field)) : []
