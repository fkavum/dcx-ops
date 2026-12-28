import { useMutation } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useRefreshConfig, type CreateProjectRequest, type ProjectAnswer, type ProjectListEntry } from '../../api/projects'
import { usePathReport } from '../settings/api'

// The list of projects and where their definitions are: Features/Projects/ProjectCatalog.cs. What is inside a project: api/projects.ts.

export interface MoveRequest {
  /** Null: the config folder. */
  file: string | null
  /** Use the definition that is there instead of ours. */
  useExisting?: boolean
  keepOld?: boolean
}

export interface RemoveRequest {
  /** Of a definition in a repository. Default: it stays there. */
  keepFile?: boolean
  /** Although others need its repositories. */
  force?: boolean
}

const query = (values: object) => new URLSearchParams(Object.entries(values).flatMap(([name, value]) => (value === undefined ? [] : [[name, String(value)]])))
const urlOf = (id: string) => `/projects/${encodeURIComponent(id)}`

export const createProject = (request: CreateProjectRequest, validateOnly = false) => api.post<ProjectAnswer>(`/projects?${query({ validateOnly })}`, request)
export const moveProject = (id: string, request: MoveRequest, validateOnly = false) => api.put<ProjectAnswer>(`${urlOf(id)}/file?${query({ validateOnly })}`, request)
export const removeProject = (id: string, request: RemoveRequest, validateOnly = false) => api.delete<ProjectListEntry[]>(`${urlOf(id)}?${query({ ...request, validateOnly })}`)

/** Changes of the list itself. */
export function useCatalogChanges() {
  const onSuccess = useRefreshConfig()
  return {
    create: useMutation({ mutationFn: (request: CreateProjectRequest) => createProject(request), onSuccess }),
    move: useMutation({ mutationFn: ({ id, request }: { id: string; request: MoveRequest }) => moveProject(id, request), onSuccess }),
    sort: useMutation({ mutationFn: (order: string[]) => api.put<ProjectListEntry[]>('/projects', { order }), onSuccess }),
  }
}

export const listFolder = (path: string) => api.get<{ path: string; files: string[] }>(`/system/folders?${query({ path, files: true })}`)
export const createFolder = (path: string) => api.post<{ path: string }>('/system/folders', { path })

/** Absolute folders on this PC, for FolderField: of the project (without an id: the projects root), and the root of all. */
export function useProjectFolder(project?: string) {
  const report = usePathReport().data
  if (!report) return undefined
  const base = report.entries.find((entry) => entry.kind === 'root' && entry.project === project)?.path
  return { base: base ?? report.projectsRoot, root: report.projectsRoot }
}

const accents = /[\u0300-\u036f]/g

/** "My Shop 2" becomes "my-shop-2". */
export const toId = (name: string) =>
  name.normalize('NFD').replace(accents, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '')
